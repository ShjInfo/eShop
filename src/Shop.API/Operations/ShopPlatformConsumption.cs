using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopPlatformConsumption
{
    private static readonly TimeSpan CalendarOffset = TimeSpan.FromHours(8);

    internal static bool IsMonth(DateOnly date) => date.Day == 1 && date.Year is > 1 and < 9999;

    internal static async Task<PlatformConsumptionMonth> ReadAsync(NpgsqlConnection db, Guid person, DateOnly month, CancellationToken ct)
    {
        var start = new DateTimeOffset(month.ToDateTime(TimeOnly.MinValue), CalendarOffset).UtcDateTime;
        var end = new DateTimeOffset(month.AddMonths(1).ToDateTime(TimeOnly.MinValue), CalendarOffset).UtcDateTime;
        var rows = (await db.QueryAsync<ConsumptionFact>(new CommandDefinition("""
            WITH own AS MATERIALIZED (
                SELECT Id, OrderNumber, CurrencyCode, Channel FROM dbo.ShopOrder WHERE GlobalPersonId=@person
            ), online AS (
                SELECT o.Id, o.OrderNumber, o.CurrencyCode, p.PaidOnUtc, p.PaidAmount, p.IsSimulated IS NULL AS Unclassified
                FROM own o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id
                WHERE o.Channel='Platform' AND p.Status='Applied' AND p.IsSimulated IS DISTINCT FROM true
            ), pos AS (
                SELECT p.Id, o.OrderNumber, o.CurrencyCode, p.Amount, f.OccurredOnUtc
                FROM own o JOIN dbo.PosPayment p ON p.ShopOrderId=o.Id
                JOIN dbo.PosPaymentTender t ON t.PaymentId=p.Id
                JOIN dbo.FundTransaction f ON f.Id=t.FundTransactionId
                WHERE o.Channel='InStore' AND p.Provider IN ('Manual','External')
            ), facts AS (
                SELECT OrderNumber,CurrencyCode,PaidOnUtc AS At,PaidAmount AS Amount,false AS Refund,Unclassified FROM online
                UNION ALL
                SELECT p.OrderNumber,p.CurrencyCode,r.OccurredOnUtc,r.Amount,true,p.Unclassified
                FROM online p JOIN dbo.ShopRefund r ON r.ShopOrderId=p.Id
                UNION ALL
                SELECT OrderNumber,CurrencyCode,OccurredOnUtc,Amount,false,false FROM pos
                UNION ALL
                SELECT p.OrderNumber,p.CurrencyCode,f.OccurredOnUtc,r.Amount,true,false
                FROM pos p JOIN dbo.PosRefund r ON r.PaymentId=p.Id
                JOIN dbo.FundTransaction f ON f.Id=r.FundTransactionId
            )
            SELECT f.OrderNumber,f.CurrencyCode AS Currency,f.At,f.Amount,f.Refund,f.Unclassified,s.Name AS Shop
            FROM facts f CROSS JOIN dbo.ShopInstance s
            WHERE s.Id=1 AND f.At>=@start AND f.At<@end
            ORDER BY f.At,f.OrderNumber,f.Refund,f.Amount
            """, new { person, start, end }, cancellationToken: ct))).ToArray();
        var entries = rows.Where(row => !row.Unclassified).Select(row => new PlatformConsumptionEntry(
            DateOnly.FromDateTime(row.At.Add(CalendarOffset)), row.Refund, row.Currency, row.Amount, row.Shop, row.OrderNumber)).ToArray();
        return new(true, entries, rows.Any(row => row.Unclassified));
    }

    private sealed record ConsumptionFact(string OrderNumber, string Currency, DateTime At, decimal Amount, bool Refund, bool Unclassified, string Shop);
}
