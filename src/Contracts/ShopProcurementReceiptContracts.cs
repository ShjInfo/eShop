using System.Text.Json.Serialization;

namespace eShop.Shop.API;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopGoodsReceiptLineInput(long PurchaseOrderLineId, decimal Quantity,
    string? BatchNo = null, DateOnly? ProductionDate = null, DateOnly? ExpiryDate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ShelfLifeDays = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopGoodsReceiptCreateRequest(Guid GoodsReceiptKey, ShopGoodsReceiptLineInput[] Lines,
    DateTimeOffset? ReceivedOnUtc = null);

public sealed record ShopGoodsReceiptLine(long Id, Guid LineKey, long PurchaseOrderLineId, long ProductId,
    decimal Quantity, decimal UnitCost, decimal TaxRate, decimal TaxAmount, decimal LineAmount,
    string? BatchNo, DateOnly? ProductionDate, DateOnly? ExpiryDate, int? ShelfLifeDays = null);

public sealed record ShopGoodsReceiptPayable(Guid PayableKey, string CurrencyCode, decimal Amount,
    decimal SettledAmount, DateOnly DueDate, int Status);

public sealed record ShopGoodsReceipt(long Id, Guid GoodsReceiptKey, string ReceiptNumber,
    long PurchaseOrderId, long SupplierId, long WarehouseId, int Status, DateTimeOffset ReceivedOnUtc,
    decimal Subtotal, decimal TaxAmount, decimal TotalAmount, Guid CreatedBy, DateTimeOffset CreatedOnUtc,
    int PurchaseOrderStatus, long PurchaseOrderRowVersion, ShopGoodsReceiptLine[] Lines,
    ShopGoodsReceiptPayable? Payable);

