namespace eShop.Shop.API;

public sealed record ShopWarehouseDto(long Id, string Code, string Name, bool IsDefault, bool IsActive);
public sealed record ShopInventoryBalanceDto(long ProductId, Guid ProductKey, string Name, string? Sku, long WarehouseId,
    decimal QuantityOnHand, decimal QuantityReserved, decimal QuantityAvailable,
    decimal AverageCost, decimal ReorderPoint, DateTime UpdatedOnUtc);
public sealed record ShopInventoryBalancePage(int PageIndex, int PageSize, long Count, IReadOnlyList<ShopInventoryBalanceDto> Data);
public sealed record ShopInventoryLedgerDto(long Id, DateTime OccurredOnUtc, long ProductId, Guid ProductKey, string Name,
    long WarehouseId, decimal Quantity, decimal UnitCost, decimal Amount, decimal BalanceAfter,
    string SourceType, Guid SourceId, string? Remark);
public sealed record ShopInventoryLedgerPage(int PageIndex, int PageSize, long Count, IReadOnlyList<ShopInventoryLedgerDto> Data);
public sealed record ShopInventoryReservationDto(long Id, long ShopOrderId, long ProductId, long WarehouseId, decimal Quantity,
    int Status, DateTime? ExpiresOnUtc, DateTime CreatedOnUtc);
public sealed record ShopInventoryReservationPage(int PageIndex, int PageSize, long Count, IReadOnlyList<ShopInventoryReservationDto> Data);
public sealed record ShopInventoryAdjustmentRequest(long WarehouseId, string IdempotencyKey, string? Remark,
    IReadOnlyList<ShopInventoryAdjustmentLine> Lines);
public sealed record ShopInventoryAdjustmentLine(long ProductId, decimal Quantity, decimal? UnitCost);
public sealed record ShopInventoryAdjustmentResult(string IdempotencyKey, IReadOnlyList<ShopInventoryBalanceDto> Balances);
public sealed record ShopInventoryExpirationResult(int ReleasedCount);
