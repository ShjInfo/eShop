using Dapper;
using Npgsql;
using static eShop.Shop.API.ShopLedger;

namespace eShop.Shop.API;

internal static class ShopPeriodClose
{
    private const string PeriodColumns = "Id,PeriodKey,Year,Month,Status,ClosedOnUtc,ClosedBy,OpeningRevision";

    internal static async Task<ShopPeriodCloseStatus> PreviewAsync(NpgsqlConnection db, Month month, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var period = await PeriodAsync(db, tx, month, false, ct);
        var result = await CheckAsync(db, tx, month, period, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<ShopAccountingPeriod> CloseAsync(NpgsqlConnection db, Guid actor, Month month, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await LockOwnerAsync(db, tx, actor, ct);
        var period = await PeriodAsync(db, tx, month, true, ct);
        if (period.Status!=0)
            throw Conflict("会计期间已结账。", "period_closed");
        var precheck = await CheckAsync(db, tx, month, period, ct);
        if (!precheck.CanClose)
            throw Conflict("月结检查未通过。"+string.Join("、", precheck.Checks.Where(check => !check.Passed).Select(check => check.Code)),
                "period_close_blocked");
        var updated = await db.QuerySingleAsync<ShopAccountingPeriod>(Cmd("""
            UPDATE dbo.AccountingPeriod SET Status=1,ClosedOnUtc=clock_timestamp(),ClosedBy=@actor
            WHERE Id=@Id RETURNING
            """+" "+PeriodColumns, new { actor, period.Id }, tx, ct));
        await ShopAuditWriter.WriteAsync(db, tx, "AccountingPeriod", period.PeriodKey, "Close", actor, period,
            new { Period = updated, precheck.Checks, precheck.PayableAging, precheck.ReceivableAging }, ct);
        await tx.CommitAsync(ct);
        return updated;
    }

    internal static async Task<ShopAccountingPeriod> ReopenAsync(NpgsqlConnection db, Guid actor, Month month,
        ShopPeriodReopenRequest input, CancellationToken ct)
    {
        var reason = ShopVouchers.Clean(input.Reason, 500) ?? throw ShopProcurement.Invalid("请填写重开原因。");
        await using var tx = await db.BeginTransactionAsync(ct);
        await LockOwnerAsync(db, tx, actor, ct);
        var period = await PeriodAsync(db, tx, month, true, ct);
        if (period.Status!=1)
            throw Conflict("只有已结账期间可以重开。", "period_not_closed");
        if (await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.AccountingPeriod WHERE Status=1 AND (Year,Month)>(@Year,@Month))
            """, period, tx, ct)))
            throw Conflict("请先重开之后的已结账期间。", "later_period_closed");
        var updated = await db.QuerySingleAsync<ShopAccountingPeriod>(Cmd("""
            UPDATE dbo.AccountingPeriod SET Status=0,ClosedOnUtc=NULL,ClosedBy=NULL WHERE Id=@Id RETURNING
            """+" "+PeriodColumns, period, tx, ct));
        await ShopAuditWriter.WriteAsync(db, tx, "AccountingPeriod", period.PeriodKey, "Reopen", actor, period,
            new { Period = updated, Reason = reason }, ct);
        await tx.CommitAsync(ct);
        return updated;
    }

    private static async Task LockOwnerAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, CancellationToken ct)
    {
        // Writers take a shared lock on this row before touching business data. A close must wait for those writers
        // and prevent new ones until the checks and the status update have committed.
        await db.ExecuteAsync(Cmd("SELECT Id FROM dbo.ShopInstance WHERE Id=1 FOR UPDATE", null, tx, ct));
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        if (await ShopStaffAuthorization.GetRoleAsync(db, actor, ct) != "Owner")
            throw new ShopOperationException("只有店主可以结账或重开期间。", 403, "forbidden");
    }

    private static async Task<ShopAccountingPeriod> PeriodAsync(NpgsqlConnection db, NpgsqlTransaction tx, Month month,
        bool locked, CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<ShopAccountingPeriod>(Cmd(
            "SELECT "+PeriodColumns+" FROM dbo.AccountingPeriod WHERE Year=@Year AND Month=@MonthNumber"
            +(locked ? " FOR UPDATE" : ""), month, tx, ct))
        ?? throw new ShopOperationException("会计期间不存在。", 404, "period_not_found");

    private static async Task<ShopPeriodCloseStatus> CheckAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Month month, ShopAccountingPeriod period, CancellationToken ct)
    {
        var range = new { from = Iso(month.From), to = Iso(month.To), period.Id };
        var counts = await db.QuerySingleAsync<CheckCounts>(Cmd("""
            SELECT
                (SELECT count(*) FROM dbo.Voucher WHERE PeriodId=@Id AND Status=0) Drafts,
                (SELECT count(*) FROM dbo.Voucher v LEFT JOIN LATERAL (
                    SELECT COALESCE(sum(Debit),0) Debit,COALESCE(sum(Credit),0) Credit
                    FROM dbo.VoucherEntry WHERE VoucherId=v.Id
                ) e ON true WHERE v.PeriodId=@Id
                    AND (v.TotalDebit<>v.TotalCredit OR v.TotalDebit<>e.Debit OR v.TotalCredit<>e.Credit)) Unbalanced,
                (SELECT count(*) FROM (
                    SELECT ProductId,WarehouseId FROM dbo.InventoryLedger
                    WHERE OccurredOnUtc<((CAST(@to AS date)+1)::timestamp AT TIME ZONE 'UTC')
                    GROUP BY ProductId,WarehouseId HAVING sum(Quantity)<0
                    UNION
                    SELECT ProductId,WarehouseId FROM dbo.InventoryBalance WHERE QuantityOnHand<0
                        AND CAST(@to AS date)>=(CURRENT_TIMESTAMP AT TIME ZONE 'UTC')::date
                ) negative) NegativeStock,
                (SELECT count(*) FROM dbo.AccountingPeriod WHERE Status=0 AND (Year,Month)<
                    (extract(year FROM CAST(@from AS date)),extract(month FROM CAST(@from AS date)))) PriorOpen
            """, range, tx, ct));
        var payable = await ShopOpenItems.AgingAsync(db, "payable", month.To, null, ct, tx);
        var receivable = await ShopOpenItems.AgingAsync(db, "receivable", month.To, null, ct, tx);
        var trial = await TrialAsync(db, month, 0, 1, ct, tx);
        ShopPeriodCloseCheck[] checks =
        [
            Check("unposted_vouchers", counts.Drafts),
            Check("unbalanced_vouchers", counts.Unbalanced),
            Check("negative_inventory", counts.NegativeStock),
            Check("payable_open_items", HasOpenItems(payable) ? 1 : 0),
            Check("receivable_open_items", HasOpenItems(receivable) ? 1 : 0),
            Check("trial_balance", trial.IsBalanced ? 0 : 1),
            Check("prior_period_open", counts.PriorOpen)
        ];
        return new(period, period.Status==0 && checks.All(check => check.Passed), checks, payable, receivable);
    }

    private static bool HasOpenItems(ShopOpenItemAging aging) => aging.Total-aging.Credits!=0 || aging.Credits!=0;
    private static ShopPeriodCloseCheck Check(string code, long count) => new(code, count==0, count);
    private static ShopOperationException Conflict(string message, string type) => new(message, 409, type);
    private sealed record CheckCounts(long Drafts, long Unbalanced, long NegativeStock, long PriorOpen);
}
