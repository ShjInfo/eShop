namespace eShop.Shop.API;

public sealed record CatalogPage(int PageIndex, int PageSize, long Count, IReadOnlyList<ShopCatalogItem> Data);

public sealed record ShopVariantValue(Guid Id, string Attribute, string Value, decimal PriceAdjustment, int Kind = 0, long? DefinitionId = null, bool Required = false, int Control = 0, Guid? ImageKey = null);
public sealed record ShopVariantCombination(Guid[] ValueIds, decimal PriceAdjustment);
public sealed record ShopQuantityPrice(int MinimumQuantity, decimal UnitPrice);
public sealed record ShopProductOffer(bool IsPercentage, decimal Discount, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
public sealed record ShopVariantConfiguration(ShopVariantValue[] Values, ShopVariantCombination[] Combinations, ShopQuantityPrice[]? QuantityPrices = null, ShopProductOffer? Offer = null, bool? AllowsCoupons = null, bool? AllowsComments = null, bool? AllowsRatings = null,
    string? TrialMode = null, string? TrialTerms = null, bool? HasPurchaseLottery = null, string? LotteryTerms = null);

public sealed class ShopCatalogItem
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? VariantJson { get; set; }

    public ShopVariantConfiguration? Variants
    {
        get => VariantJson is null ? null : System.Text.Json.JsonSerializer.Deserialize<ShopVariantConfiguration>(VariantJson);
        set => VariantJson = value is null ? null : System.Text.Json.JsonSerializer.Serialize(value);
    }

    public string? Barcode {get;set;}
    public long? SupplierId {get;set;}
    public string SupplierName {get;set;}="";
    public bool Published { get; set; } = true;
    public Guid ProductKey { get; set; }
    public Guid ShopKey { get; set; }
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public string? PictureUri { get; set; }
    public string? PictureFileName { get; set; }
    public int CatalogBrandId { get; set; } = 1;
    public CatalogBrand? CatalogBrand { get; set; }
    public int CatalogTypeId { get; set; } = 1;
    public CatalogType? CatalogType { get; set; }
    public string? CatalogTypeName { get; set; }
    public string? CatalogBrandName { get; set; }
    public string[]? Tags { get; set; }
    public int AvailableStock { get; set; }
    public ShopProductPurchaseFields? PurchaseFields { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    public decimal AvailableQuantity { get; internal set; }
    [System.Text.Json.Serialization.JsonInclude]
    public bool InventoryEnabled { get; internal set; }
    public decimal? InitialQuantity { get; set; }
    public decimal? InitialUnitCost { get; set; }
    public int RestockThreshold { get; set; }
    public int MaxStockThreshold { get; set; }
    public bool OnReorder { get; set; }
}

public sealed record CatalogBrand(int Id, string Brand);
public sealed record CatalogType(int Id, string Type);
public sealed record ShopMetadataFacet(string Name,long ProductCount,long Id=0,long? ParentId=null,string Path="",int Depth=0)
{public string DisplayPath=>string.IsNullOrWhiteSpace(Path)?Name:Path;}
public sealed record ShopCategoryCopyNode(int SourceId,int? ParentSourceId,string Name);
public sealed record ShopCategoryCopyRequest(int RootSourceId,long? ParentId,string RootName,ShopCategoryCopyNode[] Nodes);
public sealed record ShopCategoryCopyResult(long RootId,int Count,int RenamedCount=0);
public sealed record ShopMetadataEdit(string Name,long? ParentId=null);
public sealed record ProductGalleryImage(Guid ImageKey,bool IsPrimary,int DisplayOrder);
public sealed record ProductGallerySelection(Guid[] ImageKeys,Guid PrimaryKey,Guid[]? RemovedImageKeys=null);
public sealed record ShopMetadataFacetPage(int PageIndex,int PageSize,long Count,IReadOnlyList<ShopMetadataFacet> Data);

public sealed record ShopSummary(
    Guid ShopInstanceKey,
    int GlobalShopId,
    Guid OwnerGlobalPersonId,
    string Name,
    string PlatformBaseUrl,
    string DefaultCurrencyCode);

public sealed class ShopStorageOptions
{
    public const string SectionName = "ShopStorage";
    public string Root { get; set; } = "../../artifacts/shop-object-storage";
}
