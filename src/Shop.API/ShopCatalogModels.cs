namespace eShop.Shop.API;

public sealed record CatalogPage(int PageIndex, int PageSize, long Count, IReadOnlyList<ShopCatalogItem> Data);

public sealed class ShopCatalogItem
{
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
    public int AvailableStock { get; set; }
    public int RestockThreshold { get; set; }
    public int MaxStockThreshold { get; set; }
    public bool OnReorder { get; set; }
}

public sealed record CatalogBrand(int Id, string Brand);
public sealed record CatalogType(int Id, string Type);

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
