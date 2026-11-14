namespace eShop.Shop.API;

public sealed record ShopOpeningOrderDto(long ShopOrderId, string OrderNumber, decimal PayableAmount,
    string? Decision, string? Reason, DateTime CreatedOnUtc);
public sealed record ShopOpeningOrderPage(int PageIndex, int PageSize, long Count, IReadOnlyList<ShopOpeningOrderDto> Data);
public sealed record ShopOpeningOrderReviewRequest(string Decision, string Reason);
public sealed record ShopOpeningRequest([property: System.Text.Json.Serialization.JsonRequired] bool DryRun, string? WarehouseCode = null);
public sealed record ShopOpeningResult(bool DryRun, int ProductCount, int OrderCount, int ReserveOrderCount,
    int IgnoredOrderCount, int UnreviewedOrderCount, int ReservationCount, decimal TotalQuantity,
    decimal TotalCost, int MissingCostCount, IReadOnlyList<ShopOpeningLine> Preview);
public sealed record ShopOpeningLine(long ProductId, string Name, decimal StockQuantity, decimal OpenDemand,
    decimal QuantityOnHand, decimal QuantityReserved, decimal UnitCost, decimal Amount);
public sealed record ShopInventoryReconciliation(DateTime CheckedAtUtc, int MismatchCount, int MissingCostCount,
    IReadOnlyList<ShopInventoryMismatch> Mismatches);
public sealed record ShopInventoryMismatch(long ProductId, string Name, decimal StockQuantity, decimal BalanceAvailable);
