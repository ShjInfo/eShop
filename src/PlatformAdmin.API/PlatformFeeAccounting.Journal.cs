using System.Data;
using System.Globalization;
using System.Text.Json;
using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private static readonly JsonSerializerOptions JournalStorage = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private sealed record JournalRow(Guid Id, int Revision, DateOnly PostingDate, string Summary, string? SourceReference,
        string State, Guid? ReversedVoucher, string Lines, string? AttachmentName, Guid? SettlesVoucher);
    private sealed record JournalAttachmentRow(string Name, string Mime, byte[] Content);
    private sealed record JournalEvidenceRow(Guid VoucherId, Guid Key, string Name, string Mime, Guid? ScopeKey);
    private const string JournalSelect = """
        SELECT id,revision,posting_date PostingDate,summary,source_reference SourceReference,
            state,reversed_voucher ReversedVoucher,lines::text Lines,
            (SELECT a.name FROM platform_finance.gl_attachment a WHERE a.voucher_id=gl_voucher.id) AttachmentName,
            settles_voucher SettlesVoucher
        FROM platform_finance.gl_voucher
        """;

    private static void MapPlatformJournal(RouteGroupBuilder routes)
    {
        routes.MapGet("/accounting/journal", ReadJournalAsync);
        routes.MapGet("/accounting/journal/export", ExportJournalAsync);
        routes.MapGet("/accounting/journal/trial", ReadJournalTrialAsync);
        routes.MapPost("/accounting/journal", SaveJournalAsync);
        routes.MapPost("/accounting/journal/{id:guid}/reverse", ReverseJournalAsync);
        routes.MapGet("/accounting/journal/{id:guid}/attachment", ReadJournalAttachmentAsync);
        routes.MapGet("/accounting/journal/{id:guid}/evidence/{key:guid}", ReadJournalEvidenceAsync);
        routes.MapPost("/accounting/journal/recognize", RecognizeJournalEvidenceAsync);
        routes.MapPost("/accounting/journal/guidance", HeadquartersVoucherGuidanceAsync);
    }

    internal static async Task<IResult> HeadquartersVoucherGuidanceAsync(PlatformVoucherAiQuestion input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config,
        [Microsoft.AspNetCore.Mvc.FromServices] OpeningAiGuidance guidance, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        if (input.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(input.Question) || input.Question.Length > 500 ||
            input.PostingDate == default || input.PostingDate > PlatformFeeReports.Today())
            return Results.Problem("请核对凭证日期，并描述 500 字以内的实际业务。", statusCode: 400);
        var period = new DateOnly(input.PostingDate.Year, input.PostingDate.Month, 1);
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        using var result = await db.QueryMultipleAsync(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM platform_finance.opening_record WHERE confirmed AND opening_date <= @day)
                AND NOT EXISTS(SELECT 1 FROM platform_finance.gl_period WHERE period = @period AND closed);
            SELECT code, name, requires_bank RequiresBank FROM platform_finance.gl_account
                WHERE code = ANY(@codes) AND (NOT requires_bank OR EXISTS(
                    SELECT 1 FROM platform_finance.bank_account WHERE district_id IS NULL AND active))
                ORDER BY code;
            """, new { day = input.PostingDate, period, codes = VoucherEntryAiAdvice.Accounts.Keys.ToArray() }, cancellationToken: ct));
        if (!await result.ReadSingleAsync<bool>())
            return Results.Problem("平台账套未开账、日期早于开账日或期间已关账。", statusCode: 409);
        var accounts = (await result.ReadAsync<PlatformJournalAccount>())
            .Where(account => VoucherEntryAiAdvice.Accounts[account.Code] == account.Name)
            .Select(account => new { code = account.Code, name = account.Name, requiresBank = account.RequiresBank }).ToArray();
        result.Dispose();
        await db.CloseAsync();
        var context = new OpeningAiContext(JsonSerializer.Serialize(new { scope = "headquarters", currency = "CNY", postingDate = input.PostingDate, accounts }), 0);
        try { return Results.Ok(await guidance.AskHeadquartersAsync(actor, input.RequestId, input.Question, context, ct)); }
        catch (AiGuidanceException error) { return Results.Problem(error.Message, statusCode: error.Status); }
        catch (InvalidOperationException) { return Results.Problem("AI 指导暂不可用，请按规则人工核对。", statusCode: 503); }
    }

    private static async Task<IResult> ReadJournalTrialAsync(string? month, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        using var rows = await db.QueryMultipleAsync(new CommandDefinition("""
            SELECT COALESCE(sum(debit),0) Debit,COALESCE(sum(credit),0) Credit
            FROM platform_finance.gl_opening_entry WHERE opening_date<@next;
            SELECT center_key CenterKey,sum(debit) Debit,sum(credit) Credit
            FROM platform_finance.gl_source_entry WHERE posting_date>=@period AND posting_date<@next
            GROUP BY center_key ORDER BY center_key;
            """, new { period, next = period.AddMonths(1) }, cancellationToken: ct));
        var opening = await rows.ReadSingleAsync<(decimal Debit, decimal Credit)>();
        return Results.Ok(new PlatformJournalTrial(opening.Debit, opening.Credit,
            (await rows.ReadAsync<PlatformJournalTrialRow>()).ToArray()));
    }

    private static async Task<IResult> ReadJournalAsync(string? month, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        using var result = await db.QueryMultipleAsync(new CommandDefinition("""
            SELECT opening_date FROM platform_finance.opening_record WHERE confirmed;
            SELECT COALESCE((SELECT closed FROM platform_finance.gl_period WHERE period=@period),false);
            SELECT code,name,requires_bank RequiresBank FROM platform_finance.gl_account
            WHERE code NOT IN ('1012-01','6001-01','6001-02','6001-03') ORDER BY code;
            SELECT id,label FROM platform_finance.bank_account WHERE district_id IS NULL AND active ORDER BY id;
            """ + JournalSelect + """
             WHERE center_key='hq' AND posting_date>=@period AND posting_date<@next ORDER BY posting_date DESC,changed_at DESC,id;
            SELECT e.voucher_id VoucherId,e.evidence_key Key,e.name,e.mime,e.scope_key ScopeKey FROM platform_finance.gl_evidence e
            JOIN platform_finance.gl_voucher v ON v.id=e.voucher_id WHERE v.center_key='hq' AND v.posting_date>=@period AND v.posting_date<@next;
            """, new { period, next = period.AddMonths(1) }, cancellationToken: ct));
        var opening = await result.ReadSingleOrDefaultAsync<DateOnly?>();
        var closed = await result.ReadSingleAsync<bool>();
        var accounts = (await result.ReadAsync<PlatformJournalAccount>()).ToArray();
        var banks = (await result.ReadAsync<PlatformFeeBankAccount>()).ToArray();
        var journalRows = (await result.ReadAsync<JournalRow>()).ToArray();
        var evidence = (await result.ReadAsync<JournalEvidenceRow>()).ToLookup(item => item.VoucherId);
        var vouchers = journalRows.Select(row => new PlatformJournalVoucher(row.Id,
            row.Revision, row.PostingDate, row.Summary, row.SourceReference, row.State, row.ReversedVoucher,
            JsonSerializer.Deserialize<PlatformJournalLine[]>(row.Lines, JournalStorage)!, row.AttachmentName, row.SettlesVoucher)
            { Evidence = evidence[row.Id].Select(item => new PlatformJournalEvidence(item.Key, item.Name, item.Mime, item.ScopeKey)).ToArray() }).ToArray();
        return Results.Ok(new PlatformJournalPage(period.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            opening, closed, accounts, banks, vouchers));
    }

    private static async Task<IResult> SaveJournalAsync(PlatformJournalInput input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        return await SaveJournalCoreAsync(input, actor, null, config, ct);
    }

    internal static Task<IResult> SaveDistrictPayableAsync(Guid districtId, PlatformDistrictPayableInput input,
        HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (PlatformResponsibilityCenters.RegisteredActor(http) is not { } actor || districtId == Guid.Empty)
            return Task.FromResult(Results.Forbid());
        var supplier = input.Supplier?.Trim();
        if (string.IsNullOrWhiteSpace(supplier) || string.IsNullOrWhiteSpace(input.Reference) ||
            input.OriginalVoucher.HasValue != input.BankAccountId.HasValue)
            return Task.FromResult(Results.BadRequest(new { detail = "请核对供应商、原单编号、原应付凭证和实际付款账户。" }));
        PlatformJournalLine[] lines = input.OriginalVoucher.HasValue
            ? [new("2202", supplier, null, input.Amount, 0), new("1002", null, input.BankAccountId, 0, input.Amount)]
            : [new("6602", null, null, input.Amount, 0), new("2202", supplier, null, 0, input.Amount)];
        return SaveJournalCoreAsync(new(input.Id, 0, input.PostingDate, input.Description, input.Reference,
            lines, true, SettlesVoucher: input.OriginalVoucher), actor, districtId, config, ct);
    }

    private static async Task<IResult> SaveJournalCoreAsync(PlatformJournalInput input, Guid actor, Guid? districtId,
        IConfiguration config, CancellationToken ct, PlatformFundsOperationInput? funds = null,
        PlatformPeriodAdjustmentInput? adjustment = null)
    {
        var center = districtId?.ToString("D") ?? "hq";
        var summary = input.Summary?.Trim() ?? "";
        var reference = string.IsNullOrWhiteSpace(input.SourceReference) ? null : input.SourceReference.Trim();
        if (input.Id == Guid.Empty || input.Revision < 0 || summary.Length is < 1 or > 200 ||
            reference?.Length > 180 || input.Lines is not { Length: >= 2 and <= 50 } ||
            input.Lines.Any(line => line is null || string.IsNullOrWhiteSpace(line.AccountCode) ||
                line.Auxiliary?.Length > 180 || line.PaymentNote?.Length > 200 || (line.Debit > 0) == (line.Credit > 0) ||
                !ValidJournalAmount(line.Debit) || !ValidJournalAmount(line.Credit)))
            return Results.BadRequest(new { detail = "请核对摘要、分录科目和借贷金额，每行填写一个方向。" });
        if (input.Post && input.Lines.Sum(line => line.Debit) != input.Lines.Sum(line => line.Credit))
            return Results.BadRequest(new { detail = "借贷合计不平，无法过账。" });
        if (input.Post && input.Lines.Any(line => line.BankAccountId.HasValue) && reference is null)
            return Results.BadRequest(new { detail = "银行凭证须填写银行流水编号。" });
        var attachment = input.Attachment;
        var mime = JournalAttachmentMime(attachment?.Content);
        if (attachment is not null && (mime is null || string.IsNullOrWhiteSpace(attachment.Name) ||
            attachment.Name.Length > 120 || attachment.Name.Any(char.IsControl)))
            return Results.BadRequest(new { detail = "附件限 2 MB 内的 PDF、PNG 或 JPEG。" });
        var evidence = input.Evidence ?? [];
        var removedEvidence = input.RemovedEvidence ?? [];
        var evidenceKeys = input.Lines.Where(line => line.EvidenceKey.HasValue).Select(line => line.EvidenceKey!.Value).ToArray();
        if (evidenceKeys.Contains(Guid.Empty) || evidenceKeys.Distinct().Count() != evidenceKeys.Length ||
            evidence.Length > 5 || evidenceKeys.Length > 5 || removedEvidence.Length > 5 ||
            evidence.Any(item => item is null || JournalAttachmentMime(item.Content) is null ||
                string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 120 || item.Name.Any(char.IsControl) ||
                (item.ScopeKey ?? item.Key) != Guid.Empty && !evidenceKeys.Contains(item.ScopeKey ?? item.Key)) ||
            evidence.Select(item => item.Key).Distinct().Count() != evidence.Length)
            return Results.BadRequest(new { detail = "凭据限 2 MB 内的 PDF、PNG 或 JPEG，请核对附件及所属分录。" });

        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (adjustment is null && districtId is { } district &&
            !await PlatformResponsibilityCenters.CanRecordDistrictAsync(db, tx, district, actor, ct))
            return Results.Forbid();
        var serializedLines = JsonSerializer.Serialize(input.Lines, JournalStorage);
        if (districtId.HasValue && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM platform_finance.gl_voucher WHERE id=@Id AND center_key=@center
              AND state='posted' AND actor=@actor AND posting_date=@PostingDate AND source_reference=@reference
              AND summary=@summary AND settles_voucher IS NOT DISTINCT FROM @SettlesVoucher AND lines=@serializedLines::jsonb)
            """, new { input.Id, center, actor, input.PostingDate, reference, summary, input.SettlesVoucher, serializedLines },
            tx, cancellationToken: ct)))
            return Results.NoContent();
        if (!await JournalDateAllowedAsync(db, tx, input.PostingDate, ct))
            return Results.Conflict(new { detail = "请先确认期开账，日期应在开账日至今天之间且期间未关账。" });
        var codes = input.Lines.Select(line => line.AccountCode).Distinct().ToArray();
        if (adjustment is not null || codes.Any(IsAdjustmentAsset))
            await LockPeriodAdjustmentsAsync(db, tx, center, ct);
        if (adjustment is not null && await PeriodAdjustmentErrorAsync(db, tx, adjustment, ct) is { } problem)
            return Results.Conflict(new { detail = problem });
        if (codes.Contains("4103"))
            return Results.BadRequest(new { detail = "本年利润由总账期间结转生成。" });
        if (funds is null && codes.Any(code => code is "2203" or "2241-01"))
            return Results.BadRequest(new { detail = "预收账款和商户代收请在资金往来办理。" });
        var accounts = (await db.QueryAsync<PlatformJournalAccount>(new CommandDefinition("""
            SELECT code,name,requires_bank RequiresBank FROM platform_finance.gl_account
            WHERE code=ANY(@codes) AND code NOT IN ('1012-01','6001-01','6001-02','6001-03')
            """, new { codes }, tx, cancellationToken: ct))).ToDictionary(account => account.Code);
        foreach (var line in input.Lines)
        {
            if (!accounts.TryGetValue(line.AccountCode, out var account) || account.RequiresBank != line.BankAccountId.HasValue)
                return Results.BadRequest(new { detail = "请选择有效科目，银行存款分录必须关联总部银行账户。" });
        }
        var bankIds = input.Lines.Where(line => line.BankAccountId.HasValue).Select(line => line.BankAccountId!.Value)
            .Distinct().Order().ToArray();
        var banks = await db.QueryAsync<long>(new CommandDefinition("""
            SELECT id FROM platform_finance.bank_account WHERE district_id IS NOT DISTINCT FROM @districtId AND active AND id=ANY(@bankIds)
            ORDER BY id FOR SHARE
            """, new { bankIds, districtId }, tx, cancellationToken: ct));
        if (banks.Count() != bankIds.Length)
            return Results.Conflict(new { detail = "银行账户已停用或不属于当前核算单位。" });
        if (funds is not null && !await ValidateFundsOperationAsync(db, tx, funds, ct))
            return Results.Conflict(new { detail = "请核对原单、往来单位、凭证日期及未结余额。" });
        if (input.SettlesVoucher is { } originalId)
        {
            var original = await db.QuerySingleOrDefaultAsync<JournalRow>(new CommandDefinition(
                JournalSelect + " WHERE id=@originalId AND center_key=@center AND state='posted' AND reversed_voucher IS NULL FOR UPDATE",
                new { originalId, center }, tx, cancellationToken: ct));
            var originalLines = original is null ? [] : JsonSerializer.Deserialize<PlatformJournalLine[]>(original.Lines, JournalStorage)!;
            var paying = input.Lines.Any(line => line.AccountCode == "1002" && line.Credit > 0);
            var accountCode = paying ? "2202" : "1221";
            var originalLeg = originalLines.Where(line => line.AccountCode == accountCode &&
                (paying ? line.Credit > 0 : line.Debit > 0)).ToArray();
            if (original is null || original.SettlesVoucher.HasValue || original.PostingDate > input.PostingDate ||
                originalLeg.Length != 1 || input.Lines.Length != 2 ||
                (!paying && !originalLines.Any(line => line.AccountCode is "6301" or "6117" or "6051" && line.Credit > 0)) ||
                !input.Lines.Any(line => line.AccountCode == "1002" && (paying ? line.Credit > 0 : line.Debit > 0)) ||
                !input.Lines.Any(line => line.AccountCode == accountCode && (paying ? line.Debit > 0 : line.Credit > 0)
                    && line.Auxiliary == originalLeg[0].Auxiliary))
                return Results.Conflict(new { detail = paying ? "请关联原应付账款凭证，并核对供应商和实际付款。"
                    : "请关联原非营运应收凭证并核对辅助核算和银行到账。" });
            var balance = await db.QuerySingleAsync<(bool Reversed, decimal Settled, DateOnly? LatestOffset)>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM platform_finance.gl_voucher WHERE reversed_voucher=@originalId),
                    COALESCE((SELECT sum(CASE WHEN @paying THEN leg.debit ELSE leg.credit END) FROM platform_finance.gl_posted_leg leg
                        JOIN platform_finance.gl_voucher v ON v.id=leg.id
                        LEFT JOIN platform_finance.funds_operation op ON op.voucher_id=v.id
                        WHERE (v.settles_voucher=@originalId OR op.target_id=@originalId)
                          AND leg.account_code=@accountCode AND NOT EXISTS
                          (SELECT 1 FROM platform_finance.gl_voucher r WHERE r.reversed_voucher=v.id)),0),
                    (SELECT max(COALESCE(red.posting_date,v.posting_date)) FROM platform_finance.funds_operation op
                        JOIN platform_finance.gl_voucher v ON v.id=op.voucher_id
                        LEFT JOIN platform_finance.gl_voucher red ON red.reversed_voucher=v.id
                        WHERE op.target_id=@originalId)
                """, new { originalId, paying, accountCode }, tx, cancellationToken: ct));
            var confirmed = paying ? originalLeg[0].Credit : originalLeg[0].Debit;
            if (balance.Reversed || balance.LatestOffset > input.PostingDate ||
                input.Lines.Sum(line => line.Credit) > confirmed - balance.Settled)
                return Results.Conflict(new { detail = paying ? "付款金额超过原凭证未付金额，或原凭证已红冲。"
                    : "到账金额超过原凭证未收金额，或原凭证已红冲。" });
        }
        var args = new { input.Id, input.Revision, input.PostingDate, input.SettlesVoucher, summary, reference, actor, center,
            state = input.Post ? "posted" : "draft", lines = serializedLines };
        try
        {
            var changed = await db.ExecuteAsync(new CommandDefinition(input.Revision == 0 ? """
                INSERT INTO platform_finance.gl_voucher(id,posting_date,center_key,summary,source_reference,state,actor,lines,settles_voucher)
                VALUES(@Id,@PostingDate,@center,@summary,@reference,@state,@actor,@lines::jsonb,@SettlesVoucher) ON CONFLICT(id) DO NOTHING
                """ : """
                UPDATE platform_finance.gl_voucher SET posting_date=@PostingDate,summary=@summary,source_reference=@reference,
                    state=@state,actor=@actor,lines=@lines::jsonb,settles_voucher=@SettlesVoucher,revision=revision+1,changed_at=now()
                WHERE id=@Id AND center_key=@center AND revision=@Revision AND state='draft'
                """, args, tx, cancellationToken: ct));
            if (changed != 1) return Results.Conflict(new { detail = "凭证已保存或变更，请刷新后核对。" });
            if (adjustment is not null)
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO platform_finance.period_adjustment(voucher_id,kind,center_key,period,auxiliary)
                    VALUES(@Id,@Kind,@Center,date_trunc('month',@PostingDate::timestamp)::date,@Auxiliary)
                    """, adjustment, tx, cancellationToken: ct));
            if (funds is not null)
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO platform_finance.funds_operation(voucher_id,kind,origin_id,target_id)
                    VALUES(@Id,@Kind,@Origin,@Target)
                    """, funds, tx, cancellationToken: ct));
            if (input.RemoveLegacyAttachment)
                await db.ExecuteAsync(new CommandDefinition("DELETE FROM platform_finance.gl_attachment WHERE voucher_id=@Id",
                    args, tx, cancellationToken: ct));
            if (attachment is not null)
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO platform_finance.gl_attachment(voucher_id,name,mime,content) VALUES(@Id,@Name,@mime,@Content)
                    ON CONFLICT(voucher_id) DO UPDATE SET name=excluded.name,mime=excluded.mime,content=excluded.content
                    """, new { input.Id, attachment.Name, mime, attachment.Content }, tx, cancellationToken: ct));
            await db.ExecuteAsync(new CommandDefinition("""
                DELETE FROM platform_finance.gl_evidence
                WHERE voucher_id=@Id AND (evidence_key=ANY(@removedEvidence)
                    OR (COALESCE(scope_key,evidence_key)<>@common AND NOT (COALESCE(scope_key,evidence_key)=ANY(@evidenceKeys))))
                """, new { input.Id, common = Guid.Empty, evidenceKeys, removedEvidence }, tx, cancellationToken: ct));
            foreach (var item in evidence)
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO platform_finance.gl_evidence(voucher_id,evidence_key,name,mime,content,scope_key)
                    VALUES(@Id,@Key,@Name,@Type,@Content,@ScopeKey)
                    ON CONFLICT(voucher_id,evidence_key) DO UPDATE SET name=excluded.name,mime=excluded.mime,
                        content=excluded.content,scope_key=excluded.scope_key
                    """, new { input.Id, item.Key, item.Name, Type = JournalAttachmentMime(item.Content), item.Content, item.ScopeKey }, tx, cancellationToken: ct));
            var storedScopes = (await db.QueryAsync<Guid>(new CommandDefinition("""
                SELECT COALESCE(scope_key,evidence_key) FROM platform_finance.gl_evidence WHERE voucher_id=@Id
                """, args, tx, cancellationToken: ct))).ToArray();
            if (evidenceKeys.Any(key => !storedScopes.Contains(key)) || storedScopes.Length > 5)
                return Results.BadRequest(new { detail = "凭据已变更或超过五份，请重新核对。" });
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict(new { detail = "该来源编号已过账，请核对原凭证。" });
        }
    }

    private static async Task<IResult> RecognizeJournalEvidenceAsync(PlatformJournalAttachment file, HttpContext http,
        PlatformAdminRepository repository, ChatImageReader reader, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (JournalAttachmentMime(file.Content) is not ("image/png" or "image/jpeg"))
            return Results.BadRequest(new { detail = "请选择 2 MB 以内的 PNG 或 JPEG 图片。" });
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            var text = await reader.ReadTextAsync(file.Content, Tesseract.PageSegMode.Auto, ct, retryJournalPhoto: true);
            return Results.Ok(new { text });
        }
        catch (ShopRegistrationException error) { return Results.Problem(error.Message, statusCode: error.StatusCode); }
    }

    private static async Task<IResult> ReadJournalEvidenceAsync(Guid id, Guid key, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        var file = await db.QuerySingleOrDefaultAsync<JournalAttachmentRow>(new CommandDefinition("""
            SELECT name,mime,content FROM platform_finance.gl_evidence WHERE voucher_id=@id AND evidence_key=@key
            """, new { id, key }, cancellationToken: ct));
        return file is null ? Results.NotFound() : Results.File(file.Content, file.Mime, file.Name);
    }

    private static string? JournalAttachmentMime(byte[]? bytes)
    {
        if (bytes is not { Length: > 0 and <= 2097152 }) return null;
        var span = bytes.AsSpan();
        if (span.StartsWith("%PDF-"u8)) return "application/pdf";
        if (span.StartsWith(new byte[] { 137,80,78,71,13,10,26,10 })) return "image/png";
        if (span.StartsWith(new byte[] { 255,216,255 })) return "image/jpeg";
        return null;
    }

    private static async Task<IResult> ReadJournalAttachmentAsync(Guid id, HttpContext http, PlatformAdminRepository repository,
        IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        var file = await db.QuerySingleOrDefaultAsync<JournalAttachmentRow>(new CommandDefinition("""
            SELECT name,mime,content FROM platform_finance.gl_attachment WHERE voucher_id=@id
            """, new { id }, cancellationToken: ct));
        return file is null ? Results.NotFound() : Results.File(file.Content, file.Mime, file.Name);
    }

    private static async Task<IResult> ReverseJournalAsync(Guid id, PlatformJournalReversal input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        var reason = input.Reason?.Trim() ?? "";
        if (input.Id == Guid.Empty || reason.Length is < 2 or > 180) return Results.BadRequest();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (!await JournalDateAllowedAsync(db, tx, input.PostingDate, ct))
            return Results.Conflict(new { detail = "红冲日期必须在已开账且未关账的期间。" });
        var original = await db.QuerySingleOrDefaultAsync<JournalRow>(new CommandDefinition(
            JournalSelect + """
                WHERE id=@id AND center_key='hq' AND state='posted' AND reversed_voucher IS NULL
                    AND NOT EXISTS (SELECT 1 FROM platform_finance.gl_close_voucher WHERE voucher_id=@id) FOR UPDATE
                """,
            new { id }, tx, cancellationToken: ct));
        if (original is null) return Results.NotFound();
        if (input.PostingDate < original.PostingDate)
            return Results.BadRequest(new { detail = "红冲日期不能早于原凭证日期。" });
        if (await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM platform_finance.gl_voucher v
                LEFT JOIN platform_finance.funds_operation op ON op.voucher_id=v.id
                WHERE (v.settles_voucher=@id OR op.origin_id=@id OR op.target_id=@id)
                    AND v.state='posted' AND NOT EXISTS (SELECT 1 FROM platform_finance.gl_voucher r
                        WHERE r.reversed_voucher=v.id AND r.posting_date<=@PostingDate))
            """, new { id, input.PostingDate }, tx, cancellationToken: ct)))
            return Results.Conflict(new { detail = "该凭证已有收付、抵扣或结算，请先红冲相关凭证。" });
        var lines = JsonSerializer.Deserialize<PlatformJournalLine[]>(original.Lines, JournalStorage)!
            .Select(line => line with { Debit = line.Credit, Credit = line.Debit }).ToArray();
        var count = await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform_finance.gl_voucher(id,posting_date,center_key,summary,state,actor,reversed_voucher,lines)
            VALUES(@reversal,@PostingDate,'hq',@summary,'posted',@actor,@id,@lines::jsonb)
            ON CONFLICT DO NOTHING
            """, new { reversal = input.Id, input.PostingDate, summary = "红冲 " + reason, actor, id,
                lines = JsonSerializer.Serialize(lines, JournalStorage) }, tx, cancellationToken: ct));
        if (count != 1) return Results.Conflict(new { detail = "该凭证已有红冲记录，请刷新核对。" });
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static bool ValidJournalAmount(decimal amount) =>
        amount >= 0 && amount < 100000000000000000000m && decimal.Round(amount, 2) == amount;

    private static async Task<bool> JournalDateAllowedAsync(NpgsqlConnection db, NpgsqlTransaction tx, DateOnly day, CancellationToken ct)
    {
        if (day.Year < 2000 || day > PlatformFeeReports.Today()) return false;
        var period = new DateOnly(day.Year, day.Month, 1);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform_finance.gl_period(period) VALUES(@period) ON CONFLICT DO NOTHING
            """, new { period }, tx, cancellationToken: ct));
        var closed = await db.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT closed FROM platform_finance.gl_period WHERE period=@period FOR SHARE
            """, new { period }, tx, cancellationToken: ct));
        return !closed && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM platform_finance.opening_record WHERE confirmed AND opening_date<=@day)
            """, new { day }, tx, cancellationToken: ct));
    }
}
