namespace eShop.Shop.API;

public sealed record ShopSalesPage<T>(int PageIndex, int PageSize, long Count, IReadOnlyList<T> Data);
public sealed record ShopSalesOrder(long Id, Guid ShopOrderKey, string OrderNumber, string CurrencyCode,
    decimal PayableAmount, int OrderStatus, int PaymentStatus, int DeliveryStatus, DateTime CreatedOnUtc, DateTime? CompletedOnUtc);
public sealed record ShopSalesOrderItem(long Id, long? ProductId, string ProductName, bool IsBundle, decimal Quantity,
    decimal UnitPrice, decimal LineTotal, decimal DeliveredQuantity, decimal ReturnedQuantity, decimal AvailableToDeliver,
    decimal AvailableToReturn, decimal? UnitCost, decimal? CostAmount)
{
    public decimal UndeliveredRefundedQuantity { get; init; }
    public decimal UndeliveredRefundPendingQuantity { get; init; }
}
public sealed record ShopSalesDeliveryItem(long Id, long DeliveryId, string DeliveryNumber, long WarehouseId,
    long ShopOrderItemId, decimal Quantity, decimal ReturnedQuantity, decimal AvailableToReturn, decimal CostAmount,
    DateTime? DeliveredOnUtc, string? Carrier, string? TrackingNumber);
public sealed record ShopSalesOrderDetail(ShopSalesOrder Order, IReadOnlyList<ShopSalesOrderItem> Items,
    IReadOnlyList<ShopSalesDeliveryItem> Deliveries);
public sealed record ShopSalesReturn(long Id, Guid ReturnKey, string ReturnNumber, long ShopOrderId, long WarehouseId,
    int RefundStatus, string? Reason, DateTime CreatedOnUtc, decimal Quantity, decimal CostAmount);
public sealed record ShopSalesDeliveryRequest(long WarehouseId, string? Carrier, string? TrackingNumber,
    IReadOnlyList<ShopSalesDeliveryRequestLine> Lines);
public sealed record ShopSalesDeliveryRequestLine(long OrderItemId, decimal Quantity)
{
    public string? UnitNumber { get; init; }
    public string? Specification { get; init; }
    public int? WeightGrams { get; init; }
    public Guid? ConsentId { get; init; }
}
public sealed record ShopSalesReturnRequest(IReadOnlyList<ShopSalesReturnRequestLine> Lines, string? Reason);
public sealed record ShopSalesReturnRequestLine(long DeliveryItemId, decimal Quantity)
{
    public string? UnitNumber { get; init; }
    public bool? Quarantine { get; init; }
}
public sealed record ShopSalesDeliveryResult(long Id, Guid DeliveryKey, string DeliveryNumber, int DeliveryStatus,
    DateTime DeliveredOnUtc, IReadOnlyList<ShopSalesDeliveryItem> Items);
public sealed record ShopSalesCompletionResult(long ShopOrderId, int OrderStatus, DateTime CompletedOnUtc);
