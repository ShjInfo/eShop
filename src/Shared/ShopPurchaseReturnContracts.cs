using System.Text.Json.Serialization;

namespace eShop.Shop.API;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopPurchaseReturnLineInput(long GoodsReceiptLineId, decimal Quantity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopPurchaseReturnCreateRequest(Guid PurchaseReturnKey, ShopPurchaseReturnLineInput[] Lines,
    DateTimeOffset? ReturnedOnUtc = null, long? SupplierId = null);

public sealed record ShopPurchaseReturnLine(long Id, Guid LineKey, long GoodsReceiptLineId, long ProductId,
    decimal Quantity, decimal UnitCost, decimal TaxAmount, decimal LineAmount);

public sealed record ShopPurchaseReturn(long Id, Guid PurchaseReturnKey, string ReturnNumber, long GoodsReceiptId,
    long SupplierId, long WarehouseId, int Status, DateTimeOffset ReturnedOnUtc, decimal Subtotal, decimal TaxAmount,
    decimal TotalAmount, Guid CreatedBy, DateTimeOffset CreatedOnUtc, ShopPurchaseReturnLine[] Lines,
    Guid? OriginalPayableKey, ShopGoodsReceiptPayable? Payable);

