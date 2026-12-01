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

    internal static void MapPlatformResponsibilityCenters(this WebApplication app)
    {
        var routes = app.MapGroup("/api/platform/responsibility-centers").RequireAuthorization();
        routes.MapGet("", ReadAsync);
        routes.MapPost("/expenses", RecordExpenseAsync).RequireAuthorization("PlatformAdmin");
    }

    private static async Task<IResult> ReadAsync(string? month, HttpContext http, IAuthorizationService authorization,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        if (!GovernanceAccess.Registered(http.User) || !Guid.TryParse(http.User.FindFirst("global_person_id")?.Value, out var actor))
            return Results.Forbid();
        var admin = (await authorization.AuthorizeAsync(http.User, null, "PlatformAdmin")).Succeeded
            && await PlatformFeeReports.ActorAsync(http, repository, ct) is not null;
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var args = new { actor, admin, period, next = period.AddMonths(1) };
        var centers = (await db.QueryAsync<PlatformResponsibilityCenterRow>(
            new CommandDefinition(CentersSql, args, tx, cancellationToken: ct))).ToArray();
        if (!admin && centers.Length == 0) return Results.Forbid();
        PlatformResponsibilityReconciliation? control = null;
        PlatformFeeBankAccount[] banks = [];
        PlatformExpenseRow[] expenses = [];
        if (admin)
        {
            using var rows = await db.QueryMultipleAsync(new CommandDefinition(ControlSql, args, tx, cancellationToken: ct));
            control = await rows.ReadSingleAsync<PlatformResponsibilityReconciliation>();
            banks = (await rows.ReadAsync<PlatformFeeBankAccount>()).ToArray();
            expenses = (await rows.ReadAsync<PlatformExpenseRow>()).ToArray();
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new PlatformResponsibilityReport(period.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            centers, control, banks, expenses));
    }

    private static async Task<IResult> RecordExpenseAsync(PlatformExpenseInput input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        var reference = input.Reference?.Trim() ?? "";
        var description = input.Description?.Trim() ?? "";
        if (reference.Length is < 1 or > 200 || description.Length is < 1 or > 300 || input.Amount <= 0
            || input.Amount >= 100000000000000000000m || decimal.Round(input.Amount, 2) != input.Amount
            || input.BankAccountId <= 0 || input.PostingDate.Year < 2000 || input.PostingDate > PlatformFeeReports.Today())
            return Results.BadRequest(new { detail = "请填写已支付支出的日期、实际账户、流水编号、用途和金额。" });
        var headquarters = input.CenterKey == "hq";
        Guid? districtId = null;
        if (!headquarters && input.CenterKey != "unassigned")
        {
            if (!Guid.TryParse(input.CenterKey, out var district) || district == Guid.Empty)
                return Results.BadRequest(new { detail = "请选择有效的责任中心。" });
            districtId = district;
        }
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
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
            SELECT EXISTS(SELECT 1 FROM platform_finance.bank_account WHERE id=@BankAccountId AND account_set_id=1)
                AND (@districtId IS NULL OR EXISTS(SELECT 1 FROM community.district
                    WHERE id=@districtId AND (document->>'active')::boolean));
            """)))
            return Results.Conflict(new { detail = "银行账户或小区已不可用，请刷新后重新核对。" });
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
                sum(e.Debit) FILTER (WHERE e.account_code IN ('1002','1012-01')) CashIn,
                sum(e.Debit-e.Credit) FILTER (WHERE e.account_code='6602') Expense
            FROM platform_finance.journal_entry e JOIN visible v ON v.Key=e.center_key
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
            SELECT e.account_code,e.Debit,e.Credit FROM platform_finance.fee_entry e
            JOIN platform_finance.fee_voucher v ON v.id=e.VoucherId WHERE v.posting_date>=@period AND v.posting_date<@next
            UNION ALL
            SELECT leg.code,leg.debit,leg.credit FROM platform_finance.operating_expense e
            CROSS JOIN LATERAL (VALUES ('6602',e.amount,0::numeric),('1002',0::numeric,e.amount)) leg(code,debit,credit)
            WHERE e.posting_date>=@period AND e.posting_date<@next
        )
        SELECT COALESCE((SELECT sum(Receivable) FROM balances),0) Receivable,
            COALESCE((SELECT sum(Received) FROM balances),0) Received,
            COALESCE((SELECT sum(greatest(Receivable-Received,0)) FROM balances),0) Outstanding,
            COALESCE((SELECT sum(greatest(Received-Receivable,0)) FROM balances),0) CustomerCredit,
            COALESCE((SELECT sum(Debit-Credit) FROM platform_finance.fee_entry
                WHERE month_start=@period AND account_code='1122'),0) ArBalance,
            COALESCE(sum(Credit-Debit) FILTER (WHERE account_code IN ('6001-01','6001-02','6001-03')),0) Income,
            COALESCE(sum(Credit-Debit) FILTER (WHERE account_code='6001-03'),0) GroupBuyingIncome,
            COALESCE(sum(Debit) FILTER (WHERE account_code IN ('1002','1012-01')),0) CashIn,
            COALESCE(sum(Debit-Credit) FILTER (WHERE account_code='6602'),0) Expense,
            COALESCE(sum(Debit),0) Debit,COALESCE(sum(Credit),0) Credit,
            COALESCE(sum(Credit) FILTER (WHERE account_code='1002'),0) BankOut
        FROM posted;
        SELECT id,label FROM platform_finance.bank_account WHERE account_set_id=1 ORDER BY id;
        SELECT e.id,COALESCE(d.document->>'name',CASE WHEN e.headquarters THEN '总部' ELSE '未归属' END) CenterName,
            e.posting_date PostingDate,b.label BankLabel,e.reference,e.description,e.amount
        FROM platform_finance.operating_expense e JOIN platform_finance.bank_account b ON b.id=e.bank_account_id
        LEFT JOIN community.district d ON d.id=e.district_id WHERE e.posting_date>=@period AND e.posting_date<@next
        ORDER BY e.posting_date DESC,e.id DESC LIMIT 50;
        """;
}
