using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopGrossProfit
{
    private const string Metrics = """
        COALESCE(sum(e.Quantity),0) NetQuantity,COALESCE(sum(e.Revenue),0) NetRevenue,
        CASE WHEN count(*) FILTER(WHERE e.EventKind IS NOT NULL AND e.Cost IS NULL)=0 THEN COALESCE(sum(e.Cost),0) END NetCost,
        CASE WHEN count(*) FILTER(WHERE e.EventKind IS NOT NULL AND e.Cost IS NULL)=0
            THEN COALESCE(sum(e.Revenue-e.Cost),0) END GrossProfit,
        count(*) FILTER(WHERE e.EventKind IS NOT NULL AND e.Cost IS NULL) MissingCostEvents
        """;

    internal static async Task<ShopBusinessDay[]> DailyAsync(NpgsqlConnection db, DateOnly from, DateOnly to,
        CancellationToken ct)
    {
        return (await db.QueryAsync<ShopBusinessDay>(new CommandDefinition("""
            WITH events AS (
                SELECT (e.OccurredOnUtc AT TIME ZONE 'Asia/Shanghai')::date AS business_day,e.OrderId,e.Revenue,e.Cost
                FROM dbo.shop_gross_profit_events() e
                WHERE e.OccurredOnUtc >= @Start AND e.OccurredOnUtc < @End
            ), days AS (
                SELECT d::date AS business_day FROM generate_series(@From::timestamp,@To::timestamp,interval '1 day') d
            )
            SELECT d.business_day::timestamp AS "Day",count(DISTINCT e.OrderId) OrderCount,
                COALESCE(sum(GREATEST(e.Revenue,0)),0) Sales,
                COALESCE(sum(GREATEST(-e.Revenue,0)),0) Returns,
                COALESCE(sum(e.Revenue),0) NetRevenue,
                CASE WHEN count(*) FILTER(WHERE e.OrderId IS NOT NULL AND e.Cost IS NULL)=0
                    THEN COALESCE(sum(e.Cost),0) END NetCost,
                CASE WHEN count(*) FILTER(WHERE e.OrderId IS NOT NULL AND e.Cost IS NULL)=0
                    THEN COALESCE(sum(e.Revenue-e.Cost),0) END GrossProfit,
                count(*) FILTER(WHERE e.OrderId IS NOT NULL AND e.Cost IS NULL) MissingCostEvents
            FROM days d LEFT JOIN events e ON e.business_day=d.business_day GROUP BY d.business_day ORDER BY d.business_day DESC
            """, new { From=from, To=to,
                Start=DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue).AddHours(-8),DateTimeKind.Utc),
                End=DateTime.SpecifyKind(to.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-8),DateTimeKind.Utc) },
                commandTimeout: 60, cancellationToken: ct))).ToArray();
    }
    internal static Task RefreshAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, CancellationToken ct) =>
        db.ExecuteAsync(Cmd("""
            UPDATE dbo.ShopOrderItem i SET GrossProfit=profit.Value
            FROM (
                SELECT OrderItemId, CASE WHEN bool_and(Cost IS NOT NULL) THEN sum(Revenue-Cost) END AS Value
                FROM dbo.shop_gross_profit_events(@orderId) GROUP BY OrderItemId
            ) profit WHERE i.Id=profit.OrderItemId
            """, new { orderId }, tx, ct));

    internal static Task<ShopGrossProfitPage<ShopGrossProfitOrder>> OrdersAsync(NpgsqlConnection db, Filter filter, CancellationToken ct) =>
        ReadPageAsync<ShopGrossProfitOrder>(db, filter, """
            SELECT o.Id OrderId,o.OrderNumber,o.OrderStatus::int OrderStatus,
            """ + " " + Metrics + """
             FROM dbo.shop_gross_profit_events() e JOIN dbo.ShopOrder o ON o.Id=e.OrderId
             WHERE
            """ + " " + DateRange + """
             AND (@Status IS NULL OR o.OrderStatus=@Status)
             GROUP BY o.Id
            """, "OrderId DESC", ct);

    internal static Task<ShopGrossProfitPage<ShopGrossProfitProduct>> ProductsAsync(NpgsqlConnection db, Filter filter, CancellationToken ct) =>
        ReadPageAsync<ShopGrossProfitProduct>(db, filter, """
            SELECT e.ProductKey,(array_agg(e.ProductName ORDER BY e.OccurredOnUtc DESC,e.EventKind,e.EventItemId DESC))[1] ProductName,
                   e.IsBundle,
            """ + " " + Metrics + """
             FROM dbo.shop_gross_profit_events() e JOIN dbo.ShopOrder o ON o.Id=e.OrderId WHERE
            """ + " " + DateRange + """
             AND (@WarehouseId IS NULL OR e.WarehouseId=@WarehouseId)
             GROUP BY e.ProductKey,e.IsBundle
            """, "NetRevenue DESC,ProductKey,IsBundle", ct);

    internal static Task<ShopGrossProfitPage<ShopGrossProfitCustomer>> CustomersAsync(NpgsqlConnection db, Filter filter, CancellationToken ct) =>
        ReadPageAsync<ShopGrossProfitCustomer>(db, filter, "SELECT o.CustomerId, " + Metrics + """
             FROM dbo.shop_gross_profit_events() e JOIN dbo.ShopOrder o ON o.Id=e.OrderId WHERE
            """ + " " + DateRange + " GROUP BY o.CustomerId", "NetRevenue DESC,CustomerId NULLS LAST", ct);

    internal static async Task<ShopGrossProfitDetail> DetailAsync(NpgsqlConnection db, long orderId, CancellationToken ct)
    {
        if (orderId <= 0)
            throw new ShopOperationException("订单编号无效。", 400);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var args = new { orderId };
        using var results = await db.QueryMultipleAsync(Cmd(DetailSql, args, tx, ct));
        var order = await results.ReadSingleOrDefaultAsync<ShopGrossProfitOrder>()
            ?? throw new ShopOperationException("订单不存在。", 404, "not_found");
        var lines = (await results.ReadAsync<ShopGrossProfitLine>()).ToArray();
        var events = (await results.ReadAsync<ShopGrossProfitEvent>()).ToArray();
        var components = (await results.ReadAsync<ShopGrossProfitComponent>()).ToArray();
        await tx.CommitAsync(ct);
        return new(order, lines, events, components);
    }

    private const string DateRange = """
        (CAST(@From AS timestamptz) IS NULL OR e.OccurredOnUtc>=@From)
        AND (CAST(@To AS timestamptz) IS NULL OR e.OccurredOnUtc<@To)
        AND (@Channel IS NULL OR o.Channel=@Channel)
        """;

    private const string DetailSql = """
        SELECT o.Id OrderId,o.OrderNumber,o.OrderStatus::int OrderStatus,
        """ + " " + Metrics + """
         FROM dbo.ShopOrder o LEFT JOIN dbo.shop_gross_profit_events(@orderId) e ON e.OrderId=o.Id
         WHERE o.Id=@orderId AND o.CurrencyCode='CNY' GROUP BY o.Id;
         SELECT i.Id OrderItemId,i.ProductKey,i.ProductName,i.IsBundle,
        """ + " " + Metrics + """
         FROM dbo.ShopOrderItem i LEFT JOIN dbo.shop_gross_profit_events(@orderId) e ON e.OrderItemId=i.Id
         WHERE i.ShopOrderId=@orderId GROUP BY i.Id ORDER BY i.Id;
         SELECT OrderItemId,WarehouseId,EventKind,EventKey,EventNumber,EventItemId,OriginDeliveryItemId,
                OccurredOnUtc,Quantity,Revenue,Cost,Revenue-Cost GrossProfit
         FROM dbo.shop_gross_profit_events(@orderId) ORDER BY OccurredOnUtc,EventKind,EventItemId;
         SELECT e.EventKind,e.EventItemId,c.LineKey,c.ProductId,c.Id OriginDeliveryLineId,c.Quantity,c.UnitCost,c.CostAmount
         FROM dbo.shop_gross_profit_events(@orderId) e
         JOIN dbo.SalesDeliveryLine c ON e.EventKind='Delivery' AND c.SalesDeliveryItemId=e.EventItemId
         UNION ALL
         SELECT e.EventKind,e.EventItemId,c.LineKey,c.ProductId,c.SalesDeliveryLineId,-c.Quantity,c.UnitCost,-c.CostAmount
         FROM dbo.shop_gross_profit_events(@orderId) e
         JOIN dbo.SalesReturnLine c ON e.EventKind='Return' AND c.SalesReturnItemId=e.EventItemId
         ORDER BY EventKind,EventItemId,LineKey;
        """;

    private static async Task<ShopGrossProfitPage<T>> ReadPageAsync<T>(NpgsqlConnection db, Filter filter,
        string query, string sort, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var args = new
        {
            filter.From, filter.To, filter.Status, filter.WarehouseId, filter.PageSize, filter.Channel,
            offset = (long)filter.PageIndex * filter.PageSize
        };
        using var results = await db.QueryMultipleAsync(Cmd(
            $"SELECT count(*) FROM ({query}) rows; {query} ORDER BY {sort} LIMIT @PageSize OFFSET @offset",
            args, tx, ct));
        var total = await results.ReadSingleAsync<long>();
        var rows = (await results.ReadAsync<T>()).ToArray();
        await tx.CommitAsync(ct);
        return new(filter.PageIndex, filter.PageSize, total, rows);
    }

    private static CommandDefinition Cmd(string sql, object args, NpgsqlTransaction tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);

    internal sealed record Filter(DateTime? From, DateTime? To, int? Status, long? WarehouseId, int PageIndex, int PageSize,
        string? Channel = null);
}
