namespace eShop.Shop.API;

public sealed record ShopPurchasingOption(long Id, string Name);
public sealed record ShopPurchasingDocument(long Id, string Number, int Status, long WarehouseId, DateTime CreatedOnUtc);
public sealed record ShopPayableRow(long Id, Guid PayableKey, string SourceType, long DocumentId, string DocumentNumber,
    long PurchaseOrderId, string PurchaseOrderNumber, long SupplierId, string SupplierName, string CurrencyCode,
    decimal Amount, decimal SettledAmount, string DueDate, int Status, Guid? OriginalPayableKey);

