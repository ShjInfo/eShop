using System.Globalization;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static partial class ShopVouchers
{
    private const string Columns = """
        Id,VoucherKey,VoucherNumber,to_char(VoucherDate,'YYYY-MM-DD') VoucherDate,PeriodId,
        SourceType,SourceId,Status,TotalDebit,TotalCredit,IsReversal,ReversalOfVoucherId,PostedOnUtc,PostedBy,Memo
        """;

    internal static async Task<ShopVoucherPage> ListAsync(NpgsqlConnection db, DateOnly? from, DateOnly? to,
        int? status, string? sourceType, int pageIndex, int pageSize,
        string? keyword, string? accountCode, decimal? minAmount, decimal? maxAmount, CancellationToken ct)
    {
        if (from > to || status is < 0 or > 2 || pageIndex < 0 || pageSize is < 1 or > 100)
            throw ShopProcurement.Invalid("凭证查询条件无效。");
        keyword = Clean(keyword, 100);
        accountCode = Clean(accountCode, 20);
        const decimal amountLimit = 100_000_000_000_000m;
        if (new[] { minAmount, maxAmount }.Any(amount => amount is < 0 or > amountLimit ||
            amount.HasValue && decimal.Round(amount.Value, 4) != amount.Value))
            throw ShopProcurement.Invalid("金额应为非负数，最多四位小数，且不超过 100,000,000,000,000。");
        if (minAmount > maxAmount)
            throw ShopProcurement.Invalid("金额下限不能大于上限。");
        const string filter = """
            FROM dbo.Voucher v WHERE (CAST(@from AS date) IS NULL OR VoucherDate>=CAST(@from AS date))
                AND (CAST(@to AS date) IS NULL OR VoucherDate<=CAST(@to AS date))
                AND (@status IS NULL OR Status=@status) AND (@sourceType IS NULL OR SourceType=@sourceType)
                AND (@keyword IS NULL OR strpos(lower(coalesce(VoucherNumber,'')),lower(@keyword))>0
                    OR strpos(lower(coalesce(Memo,'')),lower(@keyword))>0)
                AND (@accountCode IS NULL OR EXISTS (SELECT 1 FROM dbo.VoucherEntry e
                    JOIN dbo.Account a ON a.Id=e.AccountId WHERE e.VoucherId=v.Id AND a.AccountCode=@accountCode))
                AND (CAST(@minAmount AS numeric) IS NULL OR TotalDebit>=@minAmount)
                AND (CAST(@maxAmount AS numeric) IS NULL OR TotalDebit<=@maxAmount)
            """;
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var args = new { from = from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to = to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            status, sourceType = Clean(sourceType, 50), keyword, accountCode, minAmount, maxAmount,
            pageSize, offset = (long)pageIndex * pageSize };
        var count = await db.ExecuteScalarAsync<long>(Cmd("SELECT count(*) " + filter, args, tx, ct));
        var items = await db.QueryAsync<ShopVoucherHeader>(Cmd("SELECT " + Columns + " " + filter
            + " ORDER BY VoucherDate DESC,Id DESC LIMIT @pageSize OFFSET @offset", args, tx, ct));
        await tx.CommitAsync(ct);
        return new(pageIndex, pageSize, count, items.ToArray());
    }

    internal static async Task<ShopVoucherDetail> DetailAsync(NpgsqlConnection db, Guid key, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var header = await HeaderAsync(db, tx, key, ct);
        var result = await ReadAsync(db, tx, header, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<byte[]> PrintAsync(NpgsqlConnection db, Guid actor, Guid key, CancellationToken ct)
    {
        var voucher = await DetailAsync(db, key, ct);
        var shopName = await db.QuerySingleAsync<string>(new CommandDefinition(
            "SELECT Name FROM dbo.ShopInstance WHERE Id=1", cancellationToken: ct));
        using var pdf = new MemoryStream();
        var generated = DateTimeOffset.UtcNow;
        PdfReportWriter.WriteVoucher(pdf, voucher, shopName, generated, ct);
        await using var audit = await db.BeginTransactionAsync(ct);
        await ShopAuditWriter.WriteAsync(db, audit, "Voucher", key, "VoucherPrint", actor, null,
            new { VoucherKey = key, voucher.Header.VoucherNumber, GeneratedAtUtc = generated }, ct);
        await audit.CommitAsync(ct);
        return pdf.ToArray();
    }

    internal static async Task<ShopVoucherDetail> DraftAsync(NpgsqlConnection db, Guid actor, ShopVoucherDraft request,
        CancellationToken ct)
    {
        if (request.VoucherKey == Guid.Empty || request.VoucherDate == default || request.Lines is not { Length: >= 2 and <= 500 })
            throw ShopProcurement.Invalid("请提供凭证键、日期和 2 至 500 行分录。");
        var lines = request.Lines.Select(Normalize).ToArray();
        Validate(lines);
        var memo = Clean(request.Memo, 500);
        var documents = request.Documents ?? [];
        if (documents.Length > 5 || documents.Any(document => document is null) ||
            documents.Select(document => document.DocumentKey).Distinct().Count() != documents.Length)
            throw ShopProcurement.Invalid("每张凭证最多附5份原单资料，附件标识不能重复。");
        foreach (var document in documents)
        {
            ValidateDocument(document);
            if (document.LineNo is int line && (line < 1 || line > lines.Length))
                throw ShopProcurement.Invalid("附件所属分录不存在。");
        }
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        var idempotency = ShopProcurement.Request<ShopVoucherDetail>.Create("VoucherDraft", request.VoucherKey.ToString("D"),
            documents.Length == 0 ? (object)new { request.VoucherDate, lines, memo } : new { request.VoucherDate, lines, memo, documents });
        if (await idempotency.ClaimAsync(db, tx, ct) is { } replay)
            return replay;
        var period = await LockPeriodAsync(db, tx, actor, request.VoucherDate, ct);
        var result = await InsertAsync(db, tx, actor, period, request.VoucherDate, "Manual", request.VoucherKey,
            request.VoucherKey, idempotency.Hash, lines, memo, null, ct);
        if (documents.Length > 0)
        {
            var attached = new List<ShopVoucherDocument>(documents.Length);
            foreach (var document in documents)
                attached.Add(await AddDocumentAsync(db, tx, actor, result.Header, document, ct));
            result = result with { Documents = attached.ToArray() };
        }
        await ShopAuditWriter.WriteAsync(db, tx, "Voucher", result.Header.VoucherKey, "Draft", actor, null, result, ct);
        await idempotency.SaveAsync(db, tx, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<ShopVoucherDetail> PostDraftAsync(NpgsqlConnection db, Guid actor, Guid key, string requestKey,
        CancellationToken ct)
    {
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        var request = ShopProcurement.Request<ShopVoucherDetail>.Create("VoucherPost", requestKey, new { key });
        if (await request.ClaimAsync(db, tx, ct) is { } replay)
            return replay;
        var initial = await HeaderAsync(db, tx, key, ct);
        var period = await LockPeriodAsync(db, tx, actor, Date(initial.VoucherDate), ct);
        var header = await HeaderAsync(db, tx, key, ct, locked: true);
        if (header.SourceType != "Manual" || header.IsReversal || header.Status != 0)
            throw new ShopOperationException("仅手工草稿可执行过账。", 409, "invalid_state");
        var before = await ReadAsync(db, tx, header, ct);
        await ResolveAccountsAsync(db, tx, before.Lines.Select(line => line.AccountCode).Distinct().ToArray(), ct);
        var result = await MarkPostedAsync(db, tx, actor, period, before, ct);
        await request.SaveAsync(db, tx, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<ShopVoucherDetail> ReverseAsync(NpgsqlConnection db, Guid actor, Guid key, string requestKey,
        ShopVoucherReversal input, CancellationToken ct)
    {
        var reason = Clean(input.Reason, 400) ?? throw ShopProcurement.Invalid("请填写红冲原因。");
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        var request = ShopProcurement.Request<ShopVoucherDetail>.Create("VoucherReverse", requestKey, new { key, reason });
        if (await request.ClaimAsync(db, tx, ct) is { } replay)
            return replay;
        var today = await TodayAsync(db, tx, ct);
        var period = await LockPeriodAsync(db, tx, actor, today, ct);
        var header = await HeaderAsync(db, tx, key, ct, locked: true);
        if (header.Status != 1 || header.IsReversal || Date(header.VoucherDate) > today)
            throw new ShopOperationException("该凭证不可红冲。", 409, "invalid_state");
        if(header.SourceType=="AccountCorrection"||await HasLiveCorrectionAsync(db,tx,header.VoucherKey,ct))
            throw CorrectionConflict("原凭证已有科目更正流程，或本凭证为更正结果；须连同更正记录统一核查，不能单独红冲。");

        if (await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.PaymentAllocation a
                LEFT JOIN dbo.FundTransaction f ON f.Id=a.FundTransactionId
                LEFT JOIN dbo.AccountsPayable p ON p.PayableKey=a.CreditPayableKey
                WHERE a.AdvanceVoucherId=@Id OR (@SourceType='Settlement' AND a.SettlementKey=@SourceId)
                   OR (f.SourceType=@SourceType AND f.TransactionKey=@SourceId)
                   OR (p.SourceType=@SourceType AND p.SourceId=@SourceId))
                OR (@SourceType='Refund' AND EXISTS(SELECT 1 FROM dbo.PaymentAllocationReversal WHERE RefundKey=@SourceId))
            """, header, tx, ct)))
            throw new ShopOperationException("凭证已参与核销，不能直接红冲。", 409, "voucher_already_allocated");

        var original = await ReadAsync(db, tx, header, ct);
        var lines = original.Lines.Select(line => new ShopVoucherLineInput(line.AccountCode, line.Credit, line.Debit,
            line.SupplierId, line.CustomerId, line.ProductId, line.WarehouseId, line.AuxiliaryKey, line.Summary)).ToArray();
        var memo = $"原期间 {header.VoucherDate[..7]}，原凭证 {header.VoucherNumber}。{reason}";
        var reversal = await InsertAsync(db, tx, actor, period, today, header.SourceType, header.SourceId,
            Guid.NewGuid(), request.Hash, lines, memo, header.Id, ct);
        var posted = await MarkPostedAsync(db, tx, actor, period, reversal, ct);
        await db.ExecuteAsync(Cmd("UPDATE dbo.Voucher SET Status=2 WHERE Id=@Id", header, tx, ct));
        await ShopAuditWriter.WriteAsync(db, tx, "Voucher", key, "Reverse", actor, original,
            new { Original = original with { Header = header with { Status = 2 } }, Reversal = posted }, ct);
        await request.SaveAsync(db, tx, posted, ct);
        await tx.CommitAsync(ct);
        return posted;
    }

    internal static async Task<ShopVoucherDetail> PostBusinessEventAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid actor, string sourceType, Guid sourceId, DateOnly date, ShopPostingRules.Leg[] legs, string? memo,
        CancellationToken ct, bool useCurrentPeriodForHistoricalReturn = false)
    {
        var request = ShopProcurement.Request<ShopVoucherDetail>.Create("VoucherBusiness",
            sourceType + ":" + sourceId.ToString("D"), new { date, legs, memo });
        if (await request.ClaimAsync(db, tx, ct) is { } replay)
            return replay;
        if (useCurrentPeriodForHistoricalReturn)
        {
            var today = await TodayAsync(db, tx, ct);
            if (date.Year != today.Year || date.Month != today.Month)
            {
                memo = $"原期间 {date:yyyy-MM}。{memo}";
                date = today;
            }
        }
        var period = await LockPeriodAsync(db, tx, actor, date, ct);
        var lines = await ShopPostingRules.ResolveAsync(db, tx, period.Id, legs, ct);
        Validate(lines);
        var inserted = await InsertAsync(db, tx, actor, period, date, sourceType, sourceId, Guid.NewGuid(), request.Hash,
            lines, memo, null, ct);
        var result = await MarkPostedAsync(db, tx, actor, period, inserted, ct);
        await request.SaveAsync(db, tx, result, ct);
        return result;
    }

    private static async Task<ShopVoucherDetail> InsertAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor,
        ShopAccountingPeriod period, DateOnly date, string sourceType, Guid sourceId, Guid key, string hash,
        ShopVoucherLineInput[] lines, string? memo, long? reversalOf, CancellationToken ct)
    {
        var accounts = await ResolveAccountsAsync(db, tx, lines.Select(line => line.AccountCode).Distinct().ToArray(), ct,
            requireActive: reversalOf is null);
        var header = await db.QuerySingleAsync<ShopVoucherHeader>(Cmd("""
            INSERT INTO dbo.Voucher(VoucherKey,VoucherDate,PeriodId,SourceType,SourceId,TotalDebit,TotalCredit,
                IsReversal,ReversalOfVoucherId,CreatedBy,RequestHash,Memo)
            VALUES(@key,CAST(@date AS date),@periodId,@sourceType,@sourceId,@debit,@credit,@isReversal,@reversalOf,@actor,@hash,@memo)
            RETURNING
            """ + " " + Columns, new { key, date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                periodId = period.Id, sourceType, sourceId, debit = lines.Sum(line => line.Debit),
                credit = lines.Sum(line => line.Credit), isReversal = reversalOf.HasValue, reversalOf, actor, hash, memo }, tx, ct));
        var entries = lines.Select((line, index) => new ShopVoucherEntry(index + 1, accounts[line.AccountCode], line.AccountCode,
            line.Debit, line.Credit, "CNY", line.SupplierId, line.CustomerId, line.ProductId, line.WarehouseId,
            line.AuxiliaryKey, line.Summary)).ToArray();
        foreach (var entry in entries)
            await db.ExecuteAsync(Cmd("""
                INSERT INTO dbo.VoucherEntry(VoucherId,LineNo,AccountId,Debit,Credit,SupplierId,CustomerId,ProductId,WarehouseId,AuxiliaryKey,Summary)
                VALUES(@Id,@LineNo,@AccountId,@Debit,@Credit,@SupplierId,@CustomerId,@ProductId,@WarehouseId,@AuxiliaryKey,@Summary)
                """, new { header.Id, entry.LineNo, entry.AccountId, entry.Debit, entry.Credit, entry.SupplierId, entry.CustomerId,
                    entry.ProductId, entry.WarehouseId, entry.AuxiliaryKey, entry.Summary }, tx, ct));
        return await ReadAsync(db,tx,header,ct);
    }

    private static async Task<ShopVoucherDetail> MarkPostedAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor,
        ShopAccountingPeriod period, ShopVoucherDetail before, CancellationToken ct)
    {
        var prefix = FormattableString.Invariant($"{period.Year:0000}{period.Month:00}");
        var sequence = await db.ExecuteScalarAsync<int>(Cmd("""
            INSERT INTO dbo.DocumentSequence AS s(DocType,Period,NextNumber) VALUES('VC',@prefix,2)
            ON CONFLICT(DocType,Period) DO UPDATE SET NextNumber=s.NextNumber+1 RETURNING NextNumber-1
            """, new { prefix }, tx, ct));
        var header = await db.QuerySingleAsync<ShopVoucherHeader>(Cmd("""
            UPDATE dbo.Voucher SET Status=1,VoucherNumber=@number,PostedOnUtc=CURRENT_TIMESTAMP,PostedBy=@actor
            WHERE Id=@Id RETURNING
            """ + " " + Columns, new { before.Header.Id, number = FormattableString.Invariant($"VC{prefix}{sequence:0000}"), actor }, tx, ct));
        var result = before with { Header = header };
        await ShopAuditWriter.WriteAsync(db, tx, "Voucher", header.VoucherKey, "Post", actor, before, result, ct);
        return result;
    }

    private static async Task<ShopVoucherHeader> HeaderAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid key,
        CancellationToken ct, bool locked = false) =>
        await db.QuerySingleOrDefaultAsync<ShopVoucherHeader>(Cmd("SELECT " + Columns + " FROM dbo.Voucher WHERE VoucherKey=@key"
            + (locked ? " FOR UPDATE" : ""), new { key }, tx, ct))
        ?? throw new ShopOperationException("凭证不存在。", 404, "voucher_not_found");

    private static async Task<ShopVoucherDetail> ReadAsync(NpgsqlConnection db, NpgsqlTransaction tx, ShopVoucherHeader header,
        CancellationToken ct)
    {
        var lines = (await db.QueryAsync<ShopVoucherEntry>(Cmd("""
            SELECT e.LineNo,e.AccountId,a.AccountCode,e.Debit,e.Credit,e.CurrencyCode::text CurrencyCode,
                e.SupplierId,e.CustomerId,e.ProductId,e.WarehouseId,e.AuxiliaryKey,e.Summary,a.Name AccountName
            FROM dbo.VoucherEntry e JOIN dbo.Account a ON a.Id=e.AccountId WHERE e.VoucherId=@Id ORDER BY e.LineNo
            """, header, tx, ct))).ToArray();
        var source = header.SourceType == "Manual" ? null : await db.QuerySingleOrDefaultAsync<ShopVoucherFundSource>(Cmd("""
            SELECT f.Id,f.FundAccountId AccountId,a.Name AccountName,f.Remark,f.OccurredOnUtc,f.CreatedOnUtc
            FROM dbo.FundTransaction f JOIN dbo.FundAccount a ON a.Id=f.FundAccountId
            WHERE f.TransactionKey=@SourceId AND f.SourceType=@SourceType
            """, header, tx, ct));
        ShopVoucherFinding? finding = null;
        if (header.Status == 1 && !header.IsReversal && header.SourceType == "ManualReceipt"
            && lines.Any(line => line.AccountCode == "1122" && line.Credit > 0))
        {
            var description = string.Join("；", new[] { header.Memo, source?.Remark }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (new[] { "本金", "投入", "投资" }.Any(description.Contains))
            {
                var amount = lines.Where(line => line.AccountCode == "1122").Sum(line => line.Credit);
                var corrected = await db.ExecuteScalarAsync<bool>(Cmd("""
                    SELECT EXISTS(SELECT 1 FROM dbo.DocumentAudit WHERE EntityType='VoucherCorrection'
                        AND AfterJson->>'State'='Posted' AND AfterJson->>'OriginalVoucherKey'=@key)
                    """, new { key = header.VoucherKey.ToString() }, tx, ct));
                finding = new(corrected ? "原凭证存在科目疑点，已有更正记录" : "本凭证待核查：收款说明与入账科目不一致",
                    $"收款说明：{description}。本凭证却贷记 1122 {lines.First(line => line.AccountCode == "1122").AccountName} {amount:N2}。",
                    "贷记应收账款表示收回客户欠款；本金投入与收回欠款是不同业务，需核实这笔收款的真实性质。备注本身不能作为定性的唯一依据。",
                    corrected ? "请查看下方已入账的更正记录，并重新扫描期初；原凭证保留，不重复收款。"
                        : "核对原单、付款人及资金性质；确认科目有误后，在下方发起科目审计更正，按本店会计／顾问配置独立复核；两者皆无时店主自主核验并确认，平台与店铺双重留痕。保留原凭证，不重复收款，不直接填零冲减资金。"
                );
            }
        }
        var documents = (await db.QueryAsync<ShopVoucherDocument>(Cmd("""
            SELECT DocumentKey,FileName,ContentType,octet_length(Data) Length,CreatedOnUtc,LineNo
            FROM dbo.VoucherDocument WHERE VoucherId=@Id ORDER BY CreatedOnUtc,DocumentKey
            """, header, tx, ct))).ToArray();
        return new(header, lines, finding, source, documents);
    }

    internal static async Task<ShopVoucherDocumentUpload> DocumentAsync(NpgsqlConnection db, Guid key, Guid document, CancellationToken ct)
        => await db.QuerySingleOrDefaultAsync<ShopVoucherDocumentUpload>(new CommandDefinition("""
            SELECT d.DocumentKey,d.FileName,d.ContentType,d.Data,d.LineNo FROM dbo.VoucherDocument d
            JOIN dbo.Voucher v ON v.Id=d.VoucherId WHERE v.VoucherKey=@key AND d.DocumentKey=@document
            """, new { key, document }, cancellationToken: ct))
            ?? throw new ShopOperationException("本凭证未附此原单资料。", 404, "voucher_document_not_found");

    internal static async Task<ShopVoucherDocument> AddDocumentAsync(NpgsqlConnection db, Guid actor, Guid key,
        ShopVoucherDocumentUpload input, CancellationToken ct)
    {
        ValidateDocument(input);
        await using var tx = await db.BeginTransactionAsync(ct);
        // Attaching evidence is allowed during opening checks, but never in full read-only mode.
        if (!await db.ExecuteScalarAsync<bool>(Cmd("SELECT IsActive AND WriteMode IN (0,1) FROM dbo.ShopInstance WHERE Id=1 FOR UPDATE", null, tx, ct)))
            throw new ShopWritePausedException();
        var header = await HeaderAsync(db, tx, key, ct, locked: true);
        if (input.LineNo is int line && !await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.VoucherEntry WHERE VoucherId=@Id AND LineNo=@line)
            """, new { header.Id, line }, tx, ct)))
            throw ShopProcurement.Invalid("附件所属分录不存在。");
        var result = await AddDocumentAsync(db, tx, actor, header, input, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static void ValidateDocument(ShopVoucherDocumentUpload input)
    {
        if (input.DocumentKey == Guid.Empty || string.IsNullOrWhiteSpace(input.FileName) || input.FileName.Length > 200
            || input.FileName.Any(char.IsControl) || input.FileName.IndexOfAny(['/', '\\']) >= 0
            || input.Data is not { Length: > 0 and <= 2097152 })
            throw ShopProcurement.Invalid("请提供有效原单文件，单个文件最多2 MB，文件名不能包含路径。");
        var data = input.Data;
        var valid = input.ContentType switch
        {
            "image/png" => data.Length >= 8 && data.AsSpan(0,8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}),
            "image/jpeg" => data.Length >= 3 && data[0] == 255 && data[1] == 216 && data[2] == 255,
            "application/pdf" => data.Length >= 5 && data.AsSpan(0,5).SequenceEqual("%PDF-"u8),
            _ => false
        };
        if (!valid) throw ShopProcurement.Invalid("原单资料仅支持实际格式为 PNG、JPEG 或 PDF 的文件。");
    }

    private static async Task<ShopVoucherDocument> AddDocumentAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor,
        ShopVoucherHeader header, ShopVoucherDocumentUpload input, CancellationToken ct)
    {
        var data = input.Data;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
        var existing = await db.QuerySingleOrDefaultAsync<VoucherDocumentStored>(Cmd(
            "SELECT VoucherId,ContentHash,FileName,ContentType,LineNo FROM dbo.VoucherDocument WHERE DocumentKey=@DocumentKey", input, tx, ct));
        if (existing is not null && (existing.VoucherId != header.Id || existing.ContentHash != hash
            || existing.FileName != input.FileName || existing.ContentType != input.ContentType || existing.LineNo != input.LineNo))
            throw new ShopOperationException("资料标识已被其他文件使用。", 409, "duplicate_request");
        if (existing is null)
        {
            if (await db.ExecuteScalarAsync<int>(Cmd("SELECT count(*)::int FROM dbo.VoucherDocument WHERE VoucherId=@Id", header, tx, ct)) >= 5)
                throw ShopProcurement.Invalid("每张凭证最多附5份原单资料。");
            await db.ExecuteAsync(Cmd("""
                INSERT INTO dbo.VoucherDocument(DocumentKey,VoucherId,FileName,ContentType,Data,ContentHash,CreatedBy,LineNo)
                VALUES(@DocumentKey,@Id,@FileName,@ContentType,@Data,@hash,@actor,@LineNo)
                """, new { input.DocumentKey, header.Id, input.FileName, input.ContentType, input.Data, hash, actor, input.LineNo }, tx, ct));
            await ShopAuditWriter.WriteAsync(db, tx, "VoucherDocument", input.DocumentKey, "Attach", actor, null,
                new { header.VoucherKey, input.FileName, input.ContentType, input.LineNo, Length = data.Length, ContentHash = hash }, ct);
        }
        return await db.QuerySingleAsync<ShopVoucherDocument>(Cmd("""
            SELECT DocumentKey,FileName,ContentType,octet_length(Data) Length,CreatedOnUtc,LineNo
            FROM dbo.VoucherDocument WHERE DocumentKey=@DocumentKey
            """, input, tx, ct));
    }

    private sealed record VoucherDocumentStored(long VoucherId, string ContentHash, string FileName, string ContentType, int? LineNo);

    private static async Task<Dictionary<string, long>> ResolveAccountsAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        string[] codes, CancellationToken ct, bool requireActive = true)
    {
        var accounts = (await db.QueryAsync<Account>(Cmd("""
            SELECT AccountCode,Id FROM dbo.Account
            WHERE AccountCode=ANY(@codes) AND (NOT @requireActive OR (IsLeaf AND IsActive))
            """, new { codes, requireActive }, tx, ct))).ToDictionary(account => account.AccountCode, account => account.Id);
        if (accounts.Count != codes.Length)
            throw ShopProcurement.Invalid("凭证科目必须为启用的叶子科目。");
        return accounts;
    }

    private static ShopVoucherLineInput Normalize(ShopVoucherLineInput? line)
    {
        if (line is null || line.SupplierId is <= 0 || line.CustomerId is <= 0 || line.ProductId is <= 0 || line.WarehouseId is <= 0)
            throw ShopProcurement.Invalid("凭证辅助核算编号无效。");
        return line with { AccountCode = Clean(line.AccountCode, 20) ?? throw ShopProcurement.Invalid("请提供会计科目。"),
            AuxiliaryKey = Clean(line.AuxiliaryKey, 200), Summary = Clean(line.Summary, 500) };
    }

    private static void Validate(ShopVoucherLineInput[] lines)
    {
        if (lines.Any(line => !Amount(line.Debit) || !Amount(line.Credit) || (line.Debit == 0) == (line.Credit == 0)))
            throw ShopProcurement.Invalid("凭证分录须借贷二选一，金额最多四位小数。");
        if (lines.Sum(line => line.Debit) != lines.Sum(line => line.Credit))
            throw new ShopOperationException("凭证借贷不平衡。", 409, "voucher_unbalanced");
    }

    private static bool Amount(decimal value) => value >= 0 && value < 100_000_000_000_000m && decimal.Round(value, 4) == value;
    private static Task<ShopAccountingPeriod> LockPeriodAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor,
        DateOnly date, CancellationToken ct) => ShopAccounting.LockOpenPeriodAsync(db, tx, actor, date.Year, date.Month, ct);
    internal static DateOnly Date(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    internal static async Task<DateOnly> TodayAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct) =>
        Date(await db.ExecuteScalarAsync<string>(Cmd("SELECT to_char(CURRENT_TIMESTAMP AT TIME ZONE 'UTC','YYYY-MM-DD')", null, tx, ct)) ?? "");
    internal static string? Clean(string? value, int limit)
    {
        value = value?.Trim();
        if (value?.Length > limit || value?.Contains('\0') == true)
            throw ShopProcurement.Invalid("凭证字段长度或内容无效。");
        return string.IsNullOrEmpty(value) ? null : value;
    }

    internal static CommandDefinition Cmd(string sql, object? args, NpgsqlTransaction tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);
    private sealed record Account(string AccountCode, long Id);
}
