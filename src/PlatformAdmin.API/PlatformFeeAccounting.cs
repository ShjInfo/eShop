using System.Data;
using System.Globalization;
using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private const int PageSize = 50;
    internal sealed record ReceiptTarget(DateOnly Period, int ShopId, long? CampaignId, DateOnly BillDate, decimal Outstanding);
    private sealed record RecordedReceipt(decimal Amount, DateOnly PostingDate, long? BankAccountId);

    internal static void MapPlatformFeeAccounting(RouteGroupBuilder routes)
    {
        routes.MapGet("/accounting/header", HeaderAsync);
        routes.MapGet("/accounting/opening", OpeningAsync);
        routes.MapPost("/accounting/opening", SaveOpeningAsync);
        routes.MapGet("/accounting", ReadAsync);
        routes.MapPost("/accounting/setup", SetupAsync);
        routes.MapPost("/accounting/bank-accounts/{id:long}", ChangeBankAsync);
        routes.MapPost("/accounting/export", ExportReconciliationAsync);
        routes.MapPost("/accounting/group-buying/{campaignId:long}/{shopId:int}/receipt", GroupBuyingReceiptAsync);
        MapPlatformFeeCorrections(routes);
        MapPlatformJournal(routes);
        MapPlatformFunds(routes);
        routes.MapGet("/accounting/ledger", ReadLedgerAsync);
        routes.MapGet("/accounting/ledger/voucher", ReadLedgerVoucherAsync);
        routes.MapPost("/accounting/ledger/adjustments", SavePeriodAdjustmentAsync);
        routes.MapGet("/accounting/ledger/period", ReadLedgerPeriodAsync);
        routes.MapPost("/accounting/ledger/period", ChangeLedgerPeriodAsync);
        routes.MapGet("/accounting/ledger/period/archive/{version:int}", DownloadLedgerArchiveAsync);
        routes.MapGet("/accounting/statements", ReadStatementsAsync);
        routes.MapGet("/accounting/statements/export", ExportStatementsAsync);
        routes.MapGet("/accounting/settlement-cycle", ReadSettlementCycleAsync);
        routes.MapGet("/accounting/settlement-cycle/export", ExportSettlementCycleAsync);
        routes.MapGet("/accounting/investor-package", InvestorPackageAsync);
        routes.MapGet("/accounting/investor-package/export", ExportInvestorPackageAsync);
        routes.MapGet("/accounting/investor-package/releases", InvestorReleasesAsync);
        routes.MapPost("/accounting/investor-package/releases", ApproveInvestorPackageAsync);
        routes.MapPost("/accounting/investor-package/disclosure", SaveInvestorDisclosureAsync);
    }

    private static async Task<IResult> HeaderAsync(HttpContext http, PlatformAdminRepository repository,
        IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        using var rows = await db.QueryMultipleAsync(new CommandDefinition(HeaderSql + """
            SELECT bank_account_id BankAccountId,action,old_label OldLabel,new_label NewLabel,reason,recorded_at RecordedAt
            FROM platform_finance.bank_account_change ORDER BY id DESC LIMIT 50;
            """, cancellationToken: ct));
        var header = await ReadHeaderAsync(rows);
        return Results.Ok(header with { RecentBankAccountChanges = (await rows.ReadAsync<PlatformBankAccountAudit>()).ToArray() });
    }

    private static async Task<PlatformFeeAccountingHeader> ReadHeaderAsync(SqlMapper.GridReader rows)
    {
        var legalName = await rows.ReadSingleAsync<string?>();
        var accounts = (await rows.ReadAsync<PlatformBankAccountStatus>()).ToArray();
        return new(legalName, accounts.Where(account => account.Active).Select(account => new PlatformFeeBankAccount(account.Id, account.Label)).ToArray())
        { BankAccountHistory = accounts };
    }

    private const string HeaderSql = """
        SELECT legal_name FROM platform_finance.account_set WHERE id=1;
        SELECT id,label,active FROM platform_finance.bank_account WHERE account_set_id=1 AND district_id IS NULL ORDER BY id;
        """;

    private static async Task<IResult> SetupAsync(PlatformFeeAccountingSetup input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        var legalName = input.LegalName?.Trim() ?? "";
        var bankLabel = input.BankLabel?.Trim();
        if (legalName.Length is < 1 or > 160 || bankLabel?.Length > 80)
            return Results.BadRequest(new { detail = "请填写真实签约主体名称，银行账户简称最多 80 字。" });
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var name = await db.QuerySingleAsync<string?>(new CommandDefinition("""
            SELECT legal_name FROM platform_finance.account_set WHERE id=1 FOR UPDATE
            """, transaction: tx, cancellationToken: ct));
        if (name is not null && name != legalName)
            return Results.Conflict(new { detail = "账套主体已确认，当前入口仅能登记该主体的收款账户。" });
        if (name is null)
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE platform_finance.account_set SET legal_name=@legalName,confirmed_by=@actor,confirmed_at=now() WHERE id=1
                """, new { legalName, actor }, tx, cancellationToken: ct));
        if (!string.IsNullOrEmpty(bankLabel))
        {
            var enabled = await db.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition("""
                SELECT active FROM platform_finance.bank_account WHERE district_id IS NULL AND label=@bankLabel FOR SHARE
                """, new { bankLabel }, tx, cancellationToken: ct));
            if (enabled == false)
                return Results.Conflict(new { detail = "该简称对应已停用账户。登记其他实际账户时请使用可区分的简称。" });
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO platform_finance.bank_account(label,registered_by)
                VALUES(@bankLabel,@actor) ON CONFLICT (district_id,label) DO NOTHING
                """, new { bankLabel, actor }, tx, cancellationToken: ct));
        }
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ReadAsync(string? month, int? shopId, int? page, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        if (shopId is <= 0 || page is < 1 or > 1000000) return Results.BadRequest();
        var offset = ((page ?? 1) - 1) * PageSize;
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var args = new { period, shopId, offset, limit = PageSize + 1 };
        PlatformFeeAccountingReport report;
        using (var rows = await db.QueryMultipleAsync(new CommandDefinition(HeaderSql + AccountingSql, args, tx, cancellationToken: ct)))
        {
            var header = await ReadHeaderAsync(rows);
            var totals = await rows.ReadSingleAsync<PlatformFeeAccountingTotals>();
            var accounts = (await rows.ReadAsync<PlatformFeeLedgerAccount>()).ToArray();
            var vouchers = (await rows.ReadAsync<PlatformFeeVoucher>()).ToArray();
            report = new(period.ToString("yyyy-MM", CultureInfo.InvariantCulture), header, totals, accounts,
                vouchers.Take(PageSize).ToArray(), vouchers.Length > PageSize);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(report);
    }

    private static async Task<IResult> GroupBuyingReceiptAsync(long campaignId, int shopId, PlatformFeeReceipt input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var key = new { campaignId, shopId };
        var bill = await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT id FROM platform_finance.fee_voucher
            WHERE campaign_id=@campaignId AND shop_id=@shopId AND kind='bill' FOR UPDATE
            """, key, tx, cancellationToken: ct));
        if (!bill.HasValue) return Results.NotFound();
        var target = await db.QuerySingleAsync<ReceiptTarget>(new CommandDefinition("""
            SELECT month_start Period,shop_id ShopId,campaign_id CampaignId,BillDate,Receivable-Received Outstanding
            FROM platform_finance.groupbuy_fee_balance WHERE campaign_id=@campaignId AND shop_id=@shopId
            """, key, tx, cancellationToken: ct));
        var error = await PostReceiptAsync(db, tx, actor, target, input, ct);
        if (error is not null) return Results.Conflict(new { detail = error });
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static async Task<string?> PostReceiptAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor,
        ReceiptTarget target, PlatformFeeReceipt input, CancellationToken ct)
    {
        var reference = input.Reference?.Trim() ?? "";
        if (reference.Length is < 1 or > 200 || input.Amount <= 0 || decimal.Round(input.Amount,2) != input.Amount)
            return "请填写银行流水编号和大于零的到账金额，金额保留两位小数。";
        if (input.ReceiptDate < target.BillDate || input.ReceiptDate > PlatformFeeReports.Today())
            return "实际到账日期应在出账日到今天之间。";
        if (input.BankAccountId <= 0) return "请选择已登记的实际到账银行账户。";
        var args = new { target.Period, target.ShopId, target.CampaignId, reference, input.Amount, input.ReceiptDate, input.BankAccountId, actor };
        CommandDefinition Cmd(string sql) => new(sql, args, tx, cancellationToken: ct);
        var existing = await db.QuerySingleOrDefaultAsync<RecordedReceipt>(Cmd("""
            SELECT cash_amount Amount,posting_date PostingDate,bank_account_id BankAccountId
            FROM platform_finance.fee_voucher WHERE month_start=@Period AND shop_id=@ShopId
                AND kind='receipt' AND reference=@reference AND campaign_id IS NOT DISTINCT FROM @CampaignId
            """));
        if (existing is not null)
            return existing.Amount == input.Amount && existing.PostingDate == input.ReceiptDate && existing.BankAccountId == input.BankAccountId
                ? null : "该到账凭据已登记，请核对原金额、日期和账户。";
        if (!await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM platform_finance.bank_account
                WHERE id=@BankAccountId AND account_set_id=1 AND district_id IS NULL AND active FOR SHARE)
            """))) return "银行账户已停用或不属于总部，请刷新后重新选择。";
        if (input.Amount > target.Outstanding) return "到账金额超过该账单未收金额。";
        if (target.CampaignId is null)
            await db.ExecuteAsync(Cmd("""
                INSERT INTO billing.platform_shop_fee_receipt(month_start,shop_id,reference,amount,recorded_by)
                VALUES(@Period,@ShopId,@reference,@Amount,@actor)
                """));
        var posted = await db.ExecuteAsync(Cmd("""
            INSERT INTO platform_finance.fee_voucher(month_start,shop_id,campaign_id,kind,reference,posting_date,cash_amount,bank_account_id,actor)
            VALUES(@Period,@ShopId,@CampaignId,'receipt',@reference,@ReceiptDate,@Amount,@BankAccountId,@actor)
            ON CONFLICT DO NOTHING
            """));
        return posted == 1 ? null : "该银行账户的流水编号已核销，请先核对原到账记录。";
    }

    private const string AccountingSql = """
        WITH documents AS (
            SELECT f.shop_id, f.transaction_fee+f.billed_tool_fee Receivable, COALESCE(r.amount,0) Received
            FROM billing.platform_shop_fee_month f
            LEFT JOIN LATERAL (
                SELECT sum(amount) amount FROM billing.platform_shop_fee_receipt r
                WHERE r.month_start=f.month_start AND r.shop_id=f.shop_id
            ) r ON true
            WHERE f.month_start=@period AND f.billed_at IS NOT NULL AND (@shopId IS NULL OR f.shop_id=@shopId)
        ), ledger AS (
            SELECT shop_id,Receivable,Received FROM platform_finance.fee_balance
            WHERE month_start=@period AND (@shopId IS NULL OR shop_id=@shopId)
        ), procurement AS (
            SELECT COALESCE(sum(Receivable),0) Receivable,COALESCE(sum(Received),0) Received,
                COALESCE(sum(GREATEST(Receivable-Received,0)),0) Outstanding
            FROM platform_finance.groupbuy_fee_balance WHERE month_start=@period AND (@shopId IS NULL OR shop_id=@shopId)
        ), procurement_diff AS (
            SELECT count(*)::integer Differences FROM (
                SELECT campaign_id,shop_id,fee FROM platform_finance.groupbuy_fee_source
                WHERE PostingDate>=@period AND PostingDate<(@period+interval '1 month') AND (@shopId IS NULL OR shop_id=@shopId)
            ) s FULL JOIN (
                SELECT campaign_id,shop_id,Receivable FROM platform_finance.groupbuy_fee_balance
                WHERE month_start=@period AND (@shopId IS NULL OR shop_id=@shopId)
            ) g USING(campaign_id,shop_id) WHERE s.fee IS DISTINCT FROM g.Receivable
        )
        SELECT COALESCE(sum(l.Receivable),0) Receivable,COALESCE(sum(l.Received),0) Received,
            COALESCE(sum(GREATEST(l.Receivable-l.Received,0)),0) Outstanding,
            COALESCE(sum(GREATEST(l.Received-l.Receivable,0)),0) CustomerCredit,
            (SELECT COALESCE(sum(Debit-Credit),0) FROM platform_finance.fee_entry
              WHERE account_code='1122' AND month_start=@period AND (@shopId IS NULL OR shop_id=@shopId)) LedgerBalance,
            (count(*) FILTER (WHERE COALESCE(d.Receivable,0) IS DISTINCT FROM COALESCE(l.Receivable,0)
                OR COALESCE(d.Received,0) IS DISTINCT FROM COALESCE(l.Received,0)))::integer
                +(SELECT Differences FROM procurement_diff) Discrepancies,
            (SELECT count(*)::integer FROM platform_finance.fee_voucher v
              WHERE v.kind='receipt' AND v.legacy AND v.month_start=@period
                AND (@shopId IS NULL OR v.shop_id=@shopId)
                AND NOT EXISTS(SELECT 1 FROM platform_finance.legacy_receipt_allocation a WHERE a.voucher_id=v.id)) LegacyReceipts,
            (SELECT Receivable FROM procurement) GroupBuyingReceivable,(SELECT Received FROM procurement) GroupBuyingReceived,
            (SELECT Outstanding FROM procurement) GroupBuyingOutstanding
        FROM documents d FULL JOIN ledger l USING(shop_id);

        SELECT e.account_code Code,
            CASE e.account_code
                WHEN '1122' THEN '应收账款'
                WHEN '6001-01' THEN '交易服务费'
                WHEN '6001-02' THEN '工具费'
                WHEN '6001-03' THEN '集采服务费'
                WHEN '1012-01' THEN '历史到账待归集'
                ELSE '银行存款 · '||b.label
            END Name,
            sum(e.Debit) Debit,sum(e.Credit) Credit
        FROM platform_finance.fee_entry e
        LEFT JOIN platform_finance.bank_account b ON b.id=e.bank_account_id
        WHERE e.month_start=@period AND (@shopId IS NULL OR e.shop_id=@shopId)
        GROUP BY e.account_code,b.label ORDER BY e.account_code,b.label;

        SELECT v.id,v.shop_id ShopId,s.name ShopName,v.kind,v.reference,v.posting_date PostingDate,
            v.transaction_fee TransactionFee,v.tool_fee ToolFee,v.cash_amount CashAmount,b.label BankLabel,v.legacy,
            v.campaign_id CampaignId,v.groupbuy_fee GroupBuyingFee,
            CASE WHEN v.kind='bill' THEN GREATEST(g.Receivable-g.Received,0) END GroupBuyingOutstanding
        FROM platform_finance.fee_voucher v JOIN dbo.shop s ON s.id=v.shop_id
        LEFT JOIN platform_finance.legacy_receipt_allocation a ON a.voucher_id=v.id
        LEFT JOIN platform_finance.bank_account b ON b.id=COALESCE(a.bank_account_id,v.bank_account_id)
        LEFT JOIN platform_finance.groupbuy_fee_balance g
            ON g.month_start=v.month_start AND g.campaign_id=v.campaign_id AND g.shop_id=v.shop_id
        WHERE v.month_start=@period AND (@shopId IS NULL OR v.shop_id=@shopId)
        ORDER BY v.posting_date DESC,v.id DESC LIMIT @limit OFFSET @offset;
        """;
}
