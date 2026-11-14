using Dapper;
using Npgsql;
using static eShop.Shop.API.ShopLedger;

namespace eShop.Shop.API;

internal static class ShopReports
{
    internal static async Task<ShopSalesChannelRow[]> SalesChannelsAsync(NpgsqlConnection db, Month month, CancellationToken ct) =>
        (await db.QueryAsync<ShopSalesChannelRow>(Cmd("""
            WITH events AS (
                SELECT o.Channel,e.* FROM dbo.shop_gross_profit_events() e JOIN dbo.ShopOrder o ON o.Id=e.OrderId
                WHERE e.OccurredOnUtc>=@from AND e.OccurredOnUtc<@to
            ), commerce AS (
                SELECT Channel,sum(Revenue) Revenue,CASE WHEN bool_and(Cost IS NOT NULL) THEN sum(Cost) END Cost,
                    CASE WHEN bool_and(Cost IS NOT NULL) THEN sum(Revenue-Cost) END GrossProfit
                FROM events GROUP BY Channel
            ), vouchers AS (
                SELECT e.Channel,sum(v.TotalDebit) Debit,sum(v.TotalCredit) Credit
                FROM (SELECT DISTINCT Channel,EventKey,EventKind FROM events) e JOIN dbo.Voucher v ON v.SourceId=e.EventKey
                    AND v.SourceType=CASE e.EventKind WHEN 'Delivery' THEN 'SalesDelivery' ELSE 'SalesReturn' END
                    AND v.Status IN (1,2) AND NOT v.IsReversal GROUP BY e.Channel
            ), funds AS (
                SELECT CASE WHEN SourceType IN ('PosSale','PosRefund') THEN 'InStore' ELSE 'Platform' END Channel,
                    sum(Amount) FILTER(WHERE Direction=1) Inflows,sum(Amount) FILTER(WHERE Direction=2) Outflows
                FROM dbo.FundTransaction WHERE SourceType IN ('PosSale','PosRefund','Refund','Settlement')
                    AND OccurredOnUtc>=@from AND OccurredOnUtc<@to GROUP BY 1
            )
            SELECT c.Channel,COALESCE(g.Revenue,0) Revenue,CASE WHEN g.Channel IS NULL THEN 0 ELSE g.Cost END Cost,
                CASE WHEN g.Channel IS NULL THEN 0 ELSE g.GrossProfit END GrossProfit,
                COALESCE(v.Debit,0) VoucherDebit,COALESCE(v.Credit,0) VoucherCredit,
                COALESCE(f.Inflows,0) Inflows,COALESCE(f.Outflows,0) Outflows
            FROM (VALUES('InStore'),('Platform')) c(Channel)
            LEFT JOIN commerce g USING(Channel) LEFT JOIN vouchers v USING(Channel) LEFT JOIN funds f USING(Channel)
            ORDER BY c.Channel
            """, new { from = month.From.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                to = month.To.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) }, null, ct))).ToArray();

    internal static async Task<ShopIncomeStatement> IncomeAsync(NpgsqlConnection db, Month month,
        int pageIndex, int pageSize, CancellationToken ct, bool exporting = false)
    {
        if (!exporting)
            CheckPage(pageIndex, pageSize);
        var balances = await BalancesAsync(db, month, null, ct);
        var rows = balances.Where(row => row.Category is 4 or 5).Select(row => new ShopStatementRow(
            row.AccountId, row.AccountCode, row.Name, row.Category,
            row.Category==4 ? row.Credit-row.Debit : row.Debit-row.Credit)).ToArray();
        var revenue = rows.Where(row => row.Category==4).Sum(row => row.Amount);
        if (exporting)
            ShopReportExport.CheckRowCount(rows.Length);
        var cost = rows.Where(row => row.Category==5 && row.AccountCode.StartsWith("640", StringComparison.Ordinal)).Sum(row => row.Amount);
        var expenses = rows.Where(row => row.Category==5).Sum(row => row.Amount)-cost;
        return new(month.Key, revenue, cost, expenses, revenue-cost-expenses, pageIndex, pageSize, rows.Length,
            Page(rows, pageIndex, pageSize));
    }

    internal static async Task<ShopBalanceSheet> BalanceSheetAsync(NpgsqlConnection db, Month month,
        int pageIndex, int pageSize, CancellationToken ct, bool exporting = false)
    {
        if (!exporting)
            CheckPage(pageIndex, pageSize);
        var balances = await BalancesAsync(db, month, null, ct);
        var rows = balances.Where(row => row.Category is >=1 and <=3).Select(row => new ShopStatementRow(
            row.AccountId, row.AccountCode, row.Name, row.Category,
            row.Category==1 ? row.ClosingDebit-row.ClosingCredit : row.ClosingCredit-row.ClosingDebit)).ToArray();
        var assets = rows.Where(row => row.Category==1).Sum(row => row.Amount);
        if (exporting)
            ShopReportExport.CheckRowCount(rows.Length);
        var liabilities = rows.Where(row => row.Category==2).Sum(row => row.Amount);
        var equityBeforeProfit = rows.Where(row => row.Category==3).Sum(row => row.Amount);
        var profit = balances.Where(row => row.Category is 4 or 5).Sum(row => row.ClosingCredit-row.ClosingDebit);
        var equity = equityBeforeProfit+profit;
        return new(month.Key, assets, liabilities, equityBeforeProfit, profit, equity, assets==liabilities+equity,
            pageIndex, pageSize, rows.Length, Page(rows, pageIndex, pageSize));
    }

    internal static async Task<ShopCashFlowStatement> CashFlowAsync(NpgsqlConnection db, Month month,
        int pageIndex, int pageSize, CancellationToken ct, bool exporting = false)
    {
        if (!exporting)
            CheckPage(pageIndex, pageSize);
        // The same opening treatment as the funds balance API applies to initial entries and their reversals.
        var sums = (await db.QueryAsync<CashFlowTotal>(Cmd("""
            WITH transactions AS (
                SELECT t.Direction,t.Amount,COALESCE(original.SourceType,t.SourceType) SourceType,
                    COALESCE(original.TransactionKey,t.TransactionKey) TransactionKey,
                    COALESCE(original.FundAccountId,t.FundAccountId) FundAccountId,
                    t.OccurredOnUtc<(CAST(@from AS date)::timestamp AT TIME ZONE 'UTC')
                    OR COALESCE(original.SourceType,t.SourceType)='Opening' IsOpening
                FROM dbo.FundTransaction t LEFT JOIN dbo.FundTransaction original ON original.Id=t.ReversesTransactionId
                WHERE t.OccurredOnUtc<((CAST(@to AS date)+1)::timestamp AT TIME ZONE 'UTC')
            )
            SELECT CASE WHEN t.IsOpening THEN 'Opening'
                    WHEN t.SourceType IN ('PurchasePayment','Refund','Settlement','PosSale','PosRefund') THEN 'Operating'
                    ELSE COALESCE(counter.Category,'Unclassified') END Category,
                CASE WHEN t.IsOpening THEN 'Opening' ELSE t.SourceType END SourceType,
                COALESCE(sum(t.Amount) FILTER(WHERE t.Direction=1),0) Inflows,
                COALESCE(sum(t.Amount) FILTER(WHERE t.Direction=2),0) Outflows
            FROM transactions t LEFT JOIN LATERAL (
                SELECT CASE
                    WHEN bool_and(a.Category=3) THEN 'Financing'
                    WHEN bool_and(a.Category=1 AND a.AccountCode ~ '^(15|16|17)') THEN 'Investing'
                    WHEN bool_and(a.AccountCode IN ('1122','2203') OR a.AccountCode LIKE '2202%') THEN 'Operating'
                END Category
                FROM dbo.Voucher v JOIN dbo.VoucherEntry e ON e.VoucherId=v.Id JOIN dbo.Account a ON a.Id=e.AccountId
                WHERE v.SourceType=t.SourceType AND v.SourceId=t.TransactionKey AND v.Status IN (1,2) AND NOT v.IsReversal
                  AND e.AuxiliaryKey IS DISTINCT FROM ('fund:' || t.FundAccountId::text)
            ) counter ON NOT t.IsOpening AND t.SourceType IN ('ManualReceipt','ManualPayment')
            GROUP BY 1,2 ORDER BY 1,2
            """, new { from = Iso(month.From), to = Iso(month.To) }, null, ct))).ToArray();
        var opening = sums.Where(row => row.Category=="Opening").Sum(row => row.Inflows-row.Outflows);
        var rows = sums.Where(row => row.Category!="Opening")
            .Select(row => new ShopCashFlowRow(row.Category,row.SourceType,row.Inflows,row.Outflows)).ToArray();
        var inflows = rows.Sum(row => row.Inflows);
        if (exporting)
            ShopReportExport.CheckRowCount(rows.Length);
        var outflows = rows.Sum(row => row.Outflows);
        var operating = rows.Where(row => row.Category=="Operating").Sum(row => row.Inflows-row.Outflows);
        var investing = rows.Where(row => row.Category=="Investing").Sum(row => row.Inflows-row.Outflows);
        var financing = rows.Where(row => row.Category=="Financing").Sum(row => row.Inflows-row.Outflows);
        return new(month.Key, opening, inflows, outflows, inflows-outflows, opening+inflows-outflows,
            operating, investing, financing, inflows-outflows-operating-investing-financing, pageIndex, pageSize, rows.Length, Page(rows, pageIndex, pageSize));
    }

    private sealed record CashFlowTotal(string Category, string SourceType, decimal Inflows, decimal Outflows);
}
