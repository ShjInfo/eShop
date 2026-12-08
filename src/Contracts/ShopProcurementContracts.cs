using System.Text.Json.Serialization;

namespace eShop.Shop.API;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopPurchaseOrderLineInput(
    long ProductId, decimal Quantity, decimal UnitPrice, decimal TaxRate,
    decimal DiscountAmount = 0, DateOnly? ExpectedDate = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopPurchaseOrderCreateRequest(
    Guid PurchaseOrderKey, long SupplierId, long WarehouseId,
    DateOnly OrderDate, DateOnly? ExpectedDate, string? Remark,
    ShopPurchaseOrderLineInput[] Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopPurchaseOrderUpdateRequest(
    long RowVersion, long SupplierId, long WarehouseId,
    DateOnly OrderDate, DateOnly? ExpectedDate, string? Remark,
    ShopPurchaseOrderLineInput[] Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopPurchaseOrderTransitionRequest(long RowVersion, string? Reason = null);

public sealed record ShopPurchaseOrderLine(
    long Id, Guid LineKey, long ProductId, string? Sku, string ProductName,
    string? Unit, decimal Quantity, decimal ReceivedQuantity,
    decimal UnitPrice, decimal TaxRate, decimal TaxAmount,
    decimal DiscountAmount, decimal LineAmount, DateOnly? ExpectedDate);

public sealed record ShopPurchaseOrder(
    long Id, Guid PurchaseOrderKey, string OrderNumber,
    long SupplierId, string SupplierName, long WarehouseId, string WarehouseName,
    int Status, string StatusLabel, string CurrencyCode,
    DateOnly OrderDate, DateOnly? ExpectedDate,
    decimal Subtotal, decimal TaxAmount, decimal TotalAmount,
    string? Remark, long RowVersion, DateTimeOffset CreatedOnUtc,
    DateTimeOffset? ApprovedOnUtc, ShopPurchaseOrderLine[] Lines);

public sealed record ShopPurchaseOrderPage(
    int PageIndex, int PageSize, long Count, IReadOnlyList<ShopPurchaseOrder> Data);
