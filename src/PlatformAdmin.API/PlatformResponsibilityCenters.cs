using System.Data;
using System.Globalization;
using Dapper;
using eShop.PlatformBilling;
using Microsoft.AspNetCore.Authorization;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class PlatformResponsibilityCenters
{
    private sealed record ExpenseSnapshot(Guid? DistrictId, bool Headquarters, DateOnly PostingDate, string Description, decimal Amount);
    private sealed record DistrictBankRow(Guid DistrictId, long Id, string Label);

    internal static void MapPlatformResponsibilityCenters(this WebApplication app)
    {
        var routes = app.MapGroup("/api/platform/responsibility-centers").RequireAuthorization();
        routes.MapGet("", ReadAsync);
        routes.MapPost("/expenses", RecordDistrictExpenseAsync);
        routes.MapPost("/{districtId:guid}/bank-accounts", RegisterDistrictBankAsync);
        routes.MapGet("/expenses/headquarters", ReadHeadquartersExpensesAsync).RequireAuthorization("PlatformAdmin");
        routes.MapPost("/expenses/headquarters", RecordHeadquartersExpenseAsync).RequireAuthorization("PlatformAdmin");
    }

    private static async Task<IResult> ReadAsync(string? month, HttpContext http, IAuthorizationService authorization,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        if (RegisteredActor(http) is not { } actor) return Results.Forbid();
        var admin = (await authorization.AuthorizeAsync(http.User, null, "PlatformAdmin")).Succeeded
            && await PlatformFeeReports.ActorAsync(http, repository, ct) is not null;
        // Platform finance staff read the consolidated centers but cannot record expenses.
        var readAll = admin || await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is not null;
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var args = new { actor, admin = readAll, period, next = period.AddMonths(1) };
        var centers = (await db.QueryAsync<PlatformResponsibilityCenterRow>(
            new CommandDefinition(CentersSql, args, tx, cancellationToken: ct))).ToArray();
        if (!readAll && centers.Length == 0) return Results.Forbid();
        PlatformResponsibilityReconciliation? control = null;
        PlatformFeeBankAccount[] banks = [];
        if (readAll)
        {
            using var rows = await db.QueryMultipleAsync(new CommandDefinition(ControlSql, args, tx, cancellationToken: ct));
            control = await rows.ReadSingleAsync<PlatformResponsibilityReconciliation>();
            banks = (await rows.ReadAsync<PlatformFeeBankAccount>()).ToArray();
        }
        var districts = (await db.QueryAsync<Guid>(new CommandDefinition("""
            SELECT d.id FROM community.district d
            JOIN dbo.person p ON p.personguid=@actor AND p.active AND NOT p.deleted
            WHERE (d.document->>'active')::boolean AND d.document->>'captainId'=@actor::text
            """, args, tx, cancellationToken: ct))).ToArray();
        var districtBanks = (await db.QueryAsync<DistrictBankRow>(new CommandDefinition("""
            SELECT district_id DistrictId,id,label FROM platform_finance.bank_account
            WHERE account_set_id=1 AND district_id=ANY(@districts) ORDER BY id
            """, new { districts }, tx, cancellationToken: ct))).ToLookup(b => b.DistrictId);
        var expenses = (await db.QueryAsync<PlatformExpenseRow>(new CommandDefinition(ExpenseRowsSql + """
             AND (@admin OR e.district_id=ANY(@districts))
            ORDER BY e.posting_date DESC,e.id DESC LIMIT 50;
            """, new { admin, districts, args.period, args.next }, tx, cancellationToken: ct))).ToArray();
        await tx.CommitAsync(ct);
        return Results.Ok(new PlatformResponsibilityReport(period.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            centers, control, banks, expenses)
        {
            DistrictExpenseScopes = districts.Select(id => new PlatformDistrictExpenseScope(id,
                districtBanks[id].Select(b => new PlatformFeeBankAccount(b.Id, b.Label)).ToArray())).ToArray()
        });
    }

    private static async Task<IResult> ReadHeadquartersExpensesAsync(string? month, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        using var rows = await db.QueryMultipleAsync(new CommandDefinition("""
            SELECT COALESCE(sum(amount),0) FROM platform_finance.operating_expense
            WHERE headquarters AND posting_date>=@period AND posting_date<@next;
            """ + "\n" + ExpenseRowsSql + """
             AND e.headquarters ORDER BY e.posting_date DESC,e.id DESC LIMIT 50;
            """, new { period, next = period.AddMonths(1) }, tx, cancellationToken: ct));
        var book = new PlatformExpenseBook(await rows.ReadSingleAsync<decimal>(),
            (await rows.ReadAsync<PlatformExpenseRow>()).ToArray());
        await tx.CommitAsync(ct);
        return Results.Ok(book);
    }

    private static Guid? RegisteredActor(HttpContext http) =>
        GovernanceAccess.Registered(http.User) && Guid.TryParse(http.User.FindFirst("global_person_id")?.Value, out var actor)
            ? actor : null;

    private static async Task<bool> CanRecordDistrictAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid districtId, Guid actor, CancellationToken ct) =>
        await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT d.id FROM community.district d
            JOIN dbo.person p ON p.personguid=@actor AND p.active AND NOT p.deleted
            WHERE d.id=@districtId AND (d.document->>'active')::boolean AND d.document->>'captainId'=@actor::text
            FOR SHARE OF d,p
            """, new { districtId, actor }, tx, cancellationToken: ct)) == districtId;

    private static async Task<IResult> RegisterDistrictBankAsync(Guid districtId, PlatformDistrictBankInput input,
        HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (RegisteredActor(http) is not { } actor) return Results.Forbid();
        var label = input.Label?.Trim() ?? "";
        if (label.Length is < 1 or > 80) return Results.BadRequest(new { detail = "请填写本区实际付款账户简称，最多 80 字。" });
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (!await CanRecordDistrictAsync(db, tx, districtId, actor, ct)) return Results.Forbid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform_finance.bank_account(district_id,label,registered_by)
            VALUES(@districtId,@label,@actor) ON CONFLICT (district_id,label) DO NOTHING
            """, new { districtId, label, actor }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RecordHeadquartersExpenseAsync(PlatformExpenseInput input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (input.CenterKey != "hq" || await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor)
            return Results.Forbid();
        return await RecordExpenseAsync(input, null, actor, config, ct);
    }

    private static async Task<IResult> RecordDistrictExpenseAsync(PlatformExpenseInput input, HttpContext http,
        IConfiguration config, CancellationToken ct)
    {
        if (RegisteredActor(http) is not { } actor || !Guid.TryParse(input.CenterKey, out var districtId) || districtId == Guid.Empty)
            return Results.Forbid();
        return await RecordExpenseAsync(input, districtId, actor, config, ct);
    }

    private static async Task<IResult> RecordExpenseAsync(PlatformExpenseInput input, Guid? districtId, Guid actor,
        IConfiguration config, CancellationToken ct)
    {
        var reference = input.Reference?.Trim() ?? "";
        var description = input.Description?.Trim() ?? "";
        if (reference.Length is < 1 or > 200 || description.Length is < 1 or > 300 || input.Amount <= 0
            || input.Amount >= 100000000000000000000m || decimal.Round(input.Amount, 2) != input.Amount
            || input.BankAccountId <= 0 || input.PostingDate.Year < 2000 || input.PostingDate > PlatformFeeReports.Today())
            return Results.BadRequest(new { detail = "请填写已支付支出的日期、实际账户、流水编号、用途和金额。" });
        var headquarters = districtId is null;
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (districtId is { } district && !await CanRecordDistrictAsync(db, tx, district, actor, ct)) return Results.Forbid();
        var args = new { districtId, headquarters, input.PostingDate, input.BankAccountId, reference, description, input.Amount, actor };
        CommandDefinition Cmd(string sql) => new(sql, args, tx, cancellationToken: ct);
        var expected = new ExpenseSnapshot(districtId, headquarters, input.PostingDate, description, input.Amount);
        const string replaySql = """
            SELECT district_id DistrictId,headquarters,posting_date PostingDate,description,amount
            FROM platform_finance.operating_expense WHERE bank_account_id=@BankAccountId AND reference=@reference;
            """;
        var existing = await db.QuerySingleOrDefaultAsync<ExpenseSnapshot>(Cmd(replaySql));
        if (existing is not null) return Replay(existing, expected);
        if (!await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM platform_finance.bank_account WHERE id=@BankAccountId AND account_set_id=1
                AND district_id IS NOT DISTINCT FROM @districtId AND active FOR SHARE);
            """)))
            return Results.Conflict(new { detail = "付款账户不属于当前核算单位或已不可用，请重新选择。" });
        var inserted = await db.ExecuteAsync(Cmd("""
            INSERT INTO platform_finance.operating_expense(district_id,headquarters,posting_date,bank_account_id,reference,description,amount,actor)
            VALUES(@districtId,@headquarters,@PostingDate,@BankAccountId,@reference,@description,@Amount,@actor)
            ON CONFLICT (bank_account_id,reference) DO NOTHING;
            """));
        if (inserted == 0)
            return Replay(await db.QuerySingleAsync<ExpenseSnapshot>(Cmd(replaySql)), expected);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static IResult Replay(ExpenseSnapshot existing, ExpenseSnapshot expected) => existing == expected
        ? Results.NoContent() : Results.Conflict(new { detail = "该银行付款流水已入账，请核对原支出凭证。" });

    private const string CentersSql = """
        WITH visible AS (
            SELECT d.id::text Key,d.document->>'name' Name,(d.document->>'active')::boolean Active
            FROM community.district d
            WHERE @admin OR ((d.document->>'active')::boolean AND d.document->>'captainId'=@actor::text
                AND EXISTS (SELECT 1 FROM dbo.person p WHERE p.personguid=@actor AND p.active AND NOT p.deleted))
            UNION ALL SELECT 'hq','总部',true WHERE @admin
            UNION ALL SELECT 'unassigned','未归属',true WHERE @admin
        ), bills AS (
            SELECT b.center_key,sum(b.Receivable) Receivable,sum(b.Received) Received,
                sum(greatest(b.Receivable-b.Received,0)) Outstanding,sum(greatest(b.Received-b.Receivable,0)) CustomerCredit
            FROM platform_finance.responsibility_bill_balance b JOIN visible v ON v.Key=b.center_key
            WHERE b.month_start=@period GROUP BY b.center_key
        ), operating AS (
            SELECT e.center_key,
                sum(e.Credit-e.Debit) FILTER (WHERE e.account_code IN ('6001-01','6001-02','6001-03')) Income,
                sum(e.Credit-e.Debit) FILTER (WHERE e.account_code='6001-03') GroupBuyingIncome,
                sum(e.Debit) FILTER (WHERE e.source_kind='fee' AND e.account_code IN ('1002','1012-01')) CashIn,
                sum(e.Debit-e.Credit) FILTER (WHERE e.account_code='6602') Expense
            FROM platform_finance.gl_source_entry e JOIN visible v ON v.Key=e.center_key
            WHERE e.posting_date>=@period AND e.posting_date<@next GROUP BY e.center_key
        )
        SELECT v.Key,v.Name,v.Active,COALESCE(b.Receivable,0) Receivable,COALESCE(b.Received,0) Received,
            COALESCE(b.Outstanding,0) Outstanding,COALESCE(b.CustomerCredit,0) CustomerCredit,
            COALESCE(o.Income,0) Income,COALESCE(o.GroupBuyingIncome,0) GroupBuyingIncome,
            COALESCE(o.CashIn,0) CashIn,COALESCE(o.Expense,0) Expense
        FROM visible v LEFT JOIN bills b ON b.center_key=v.Key LEFT JOIN operating o ON o.center_key=v.Key
        WHERE v.Active OR b.center_key IS NOT NULL OR o.center_key IS NOT NULL
        ORDER BY CASE v.Key WHEN 'hq' THEN 1 WHEN 'unassigned' THEN 2 ELSE 0 END,v.Name,v.Key;
        """;

    private const string ControlSql = """
        WITH balances AS (
            SELECT Receivable,Received FROM platform_finance.fee_balance WHERE month_start=@period
            UNION ALL
            SELECT Receivable,Received FROM platform_finance.groupbuy_fee_balance WHERE month_start=@period
        ), posted AS (
            SELECT e.account_code,e.Debit,e.Credit,false manual,false payable_payment FROM platform_finance.fee_entry e
            JOIN platform_finance.fee_voucher v ON v.id=e.VoucherId WHERE v.posting_date>=@period AND v.posting_date<@next
            UNION ALL
            SELECT leg.code,leg.debit,leg.credit,false,false FROM platform_finance.operating_expense e
            CROSS JOIN LATERAL (VALUES ('6602',e.amount,0::numeric),('1002',0::numeric,e.amount)) leg(code,debit,credit)
            WHERE e.posting_date>=@period AND e.posting_date<@next
            UNION ALL
            SELECT leg.account_code,leg.debit,leg.credit,true,
                payment.settles_voucher IS NOT NULL AND EXISTS (
                    SELECT 1 FROM platform_finance.gl_posted_leg linked
                    WHERE linked.id=payment.id AND linked.account_code='2202' AND linked.debit>0)
            FROM platform_finance.gl_posted_leg leg JOIN platform_finance.gl_voucher v ON v.id=leg.id
            JOIN platform_finance.gl_voucher payment ON payment.id=COALESCE(v.reversed_voucher,v.id)
            WHERE leg.posting_date>=@period AND leg.posting_date<@next
        )
        SELECT COALESCE((SELECT sum(Receivable) FROM balances),0) Receivable,
            COALESCE((SELECT sum(Received) FROM balances),0) Received,
            COALESCE((SELECT sum(greatest(Receivable-Received,0)) FROM balances),0) Outstanding,
            COALESCE((SELECT sum(greatest(Received-Receivable,0)) FROM balances),0) CustomerCredit,
            COALESCE((SELECT sum(Debit-Credit) FROM platform_finance.fee_entry
                WHERE month_start=@period AND account_code='1122'),0) ArBalance,
            COALESCE(sum(Credit-Debit) FILTER (WHERE account_code IN ('6001-01','6001-02','6001-03')),0) Income,
            COALESCE(sum(Credit-Debit) FILTER (WHERE account_code='6001-03'),0) GroupBuyingIncome,
            COALESCE(sum(Debit) FILTER (WHERE NOT manual AND account_code IN ('1002','1012-01')),0) CashIn,
            COALESCE(sum(Debit-Credit) FILTER (WHERE account_code='6602'),0) Expense,
            COALESCE(sum(Debit),0) Debit,COALESCE(sum(Credit),0) Credit,
            COALESCE(sum(Credit) FILTER (WHERE account_code='1002' AND NOT manual),0)
                +COALESCE(sum(Credit-Debit) FILTER (WHERE account_code='1002' AND payable_payment),0) BankOut
        FROM posted;
        SELECT id,label FROM platform_finance.bank_account WHERE account_set_id=1 AND district_id IS NULL AND active ORDER BY id;
        """;

    private const string ExpenseRowsSql = """
        SELECT e.id,COALESCE(d.document->>'name',CASE WHEN e.headquarters THEN '总部' ELSE '未归属' END) CenterName,
            e.posting_date PostingDate,b.label BankLabel,e.reference,e.description,e.amount
        FROM platform_finance.operating_expense e JOIN platform_finance.bank_account b ON b.id=e.bank_account_id
        LEFT JOIN community.district d ON d.id=e.district_id WHERE e.posting_date>=@period AND e.posting_date<@next
        """;
}
