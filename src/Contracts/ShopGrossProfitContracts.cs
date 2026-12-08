namespace eShop.Shop.API;

public sealed record ShopGrossProfitOrder(long OrderId, string OrderNumber, int OrderStatus,
    decimal NetQuantity, decimal NetRevenue, decimal? NetCost, decimal? GrossProfit, long MissingCostEvents);

public sealed record ShopGrossProfitProduct(Guid ProductKey, string ProductName, bool IsBundle,
    decimal NetQuantity, decimal NetRevenue, decimal? NetCost, decimal? GrossProfit, long MissingCostEvents);

public sealed record ShopGrossProfitCustomer(long? CustomerId,
    decimal NetQuantity, decimal NetRevenue, decimal? NetCost, decimal? GrossProfit, long MissingCostEvents);

public sealed record ShopGrossProfitLine(long OrderItemId, Guid ProductKey, string ProductName, bool IsBundle,
    decimal NetQuantity, decimal NetRevenue, decimal? NetCost, decimal? GrossProfit, long MissingCostEvents);

public sealed record ShopGrossProfitEvent(long OrderItemId, long WarehouseId, string EventKind, Guid EventKey,
    string EventNumber, long EventItemId, long OriginDeliveryItemId, DateTime OccurredOnUtc,
    decimal Quantity, decimal Revenue, decimal? Cost, decimal? GrossProfit);

public sealed record ShopGrossProfitComponent(string EventKind, long EventItemId, Guid LineKey,
    long ProductId, long OriginDeliveryLineId, decimal Quantity, decimal UnitCost, decimal CostAmount);

public sealed record ShopGrossProfitDetail(ShopGrossProfitOrder Order, IReadOnlyList<ShopGrossProfitLine> Lines,
    IReadOnlyList<ShopGrossProfitEvent> Events, IReadOnlyList<ShopGrossProfitComponent> Components);

public sealed record ShopGrossProfitPage<T>(int PageIndex, int PageSize, long Total, IReadOnlyList<T> Items);

public sealed record ShopBusinessDay(DateTime Day, long OrderCount, decimal Sales, decimal Returns,
    decimal NetRevenue, decimal? NetCost, decimal? GrossProfit, long MissingCostEvents);
