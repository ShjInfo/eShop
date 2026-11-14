using System.Text.Json.Serialization;

namespace eShop.Shop.API;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopStocktakeLineInput(long ProductId, decimal CountedQuantity, decimal? GainUnitCost = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopStocktakeCreateRequest(Guid StocktakeKey, long WarehouseId, ShopStocktakeLineInput[] Lines);
public sealed record ShopStocktakeLine(Guid LineKey, long ProductId, decimal ExpectedQuantity, decimal CountedQuantity,
    decimal Difference, decimal? GainUnitCost, long? LedgerId);
public sealed record ShopStocktakeDocument(long Id, Guid StocktakeKey, long WarehouseId, int Status,
    Guid CreatedBy, DateTime CreatedOnUtc, DateTime? PostedOnUtc, ShopStocktakeLine[] Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopStockTransferLineInput(long ProductId, decimal Quantity);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShopStockTransferCreateRequest(Guid StockTransferKey, long FromWarehouseId, long ToWarehouseId,
    ShopStockTransferLineInput[] Lines);
public sealed record ShopStockTransferLine(Guid LineKey, long ProductId, decimal Quantity, decimal? UnitCost,
    decimal? Amount, long? OutLedgerId, long? InLedgerId);
public sealed record ShopStockTransferDocument(long Id, Guid StockTransferKey, long FromWarehouseId, long ToWarehouseId,
    int Status, Guid CreatedBy, DateTime CreatedOnUtc, DateTime? PostedOnUtc, ShopStockTransferLine[] Lines);

public sealed record ShopInventoryReportPage<T>(int PageIndex, int PageSize, bool HasMore, string Basis,
    IReadOnlyList<T> Data);
public sealed record ShopExpiryRow(long ProductId, string ProductName, long WarehouseId, string WarehouseName,
    string? BatchNo, string? ProductionDate, string ExpiryDate, decimal RemainingQuantity, decimal UnitCost,
    decimal RetailValue, int DaysToExpiry, string Level, DateTime LastReceiptOnUtc);
public sealed record ShopProductExpirySettings(bool IsPerishable, int? ShelfLifeDays, int ExpiryWarningDays = 30,
    int ExpiryCriticalDays = 7);
public sealed record ShopStockSummaryRow(long ProductId, string ProductName, long WarehouseId, string WarehouseName,
    decimal OpeningQuantity, decimal InQuantity, decimal OutQuantity, decimal ClosingQuantity,
    decimal OpeningAmount, decimal InAmount, decimal OutAmount, decimal ClosingAmount);
public sealed record ShopStockMovementRow(long ProductId, string ProductName, long WarehouseId, string WarehouseName,
    string SourceType, decimal InQuantity, decimal OutQuantity, decimal InAmount, decimal OutAmount, long Entries);
public sealed record ShopLowStockRow(long ProductId, string ProductName, long WarehouseId, string WarehouseName,
    decimal QuantityOnHand, decimal QuantityReserved, decimal QuantityAvailable, decimal ReorderPoint);
public sealed record ShopStockAgeRow(long ProductId, string ProductName, long WarehouseId, string WarehouseName,
    long InboundLedgerId, DateTime InboundOnUtc, string? BatchNo, int AgeDays, string AgeBucket, decimal RemainingQuantity);


public sealed record ShopProductPurchaseFields(string? PurchaseUnit, decimal PurchaseTaxRate, bool PriceIncludesTax,
    long? DefaultWarehouseId, string? SupplierSku, decimal? PurchasePrice, decimal? MinOrderQuantity, int? LeadTimeDays);
public sealed record ShopProductPurchaseReadiness(bool HasName, bool HasSupplier, bool HasUnit, bool HasTax,
    bool HasWarehouse, bool HasShelfLife, bool Ready, string[] Missing);
public sealed record ShopProductWarehouseStock(string WarehouseName, decimal OnHand, decimal Reserved, decimal Available);
public sealed record ShopProductPurchaseDetails(ShopProductPurchaseFields Fields, bool InventoryEnabled,
    ShopProductWarehouseStock[] Warehouses);
