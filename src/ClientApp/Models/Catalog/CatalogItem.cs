namespace eShop.ClientApp.Models.Catalog;

public partial class CatalogItem : ObservableObject
{
    private bool _isRouteFocused;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsRouteFocused
    {
        get => _isRouteFocused;
        set => SetProperty(ref _isRouteFocused, value);
    }

    public Guid ProductKey { get; set; }
    public Guid ShopKey { get; set; }
    public int Id { get; set; }
    public int ShopId { get; set; }
    public bool IsPlatformTemplate { get; set; }
    public string[] Tags { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public string TagsText=>string.Join("、",Tags??[]);
    public string Name { get; set; }
    
    public string Description { get; set; }
    private decimal _price;
    public decimal Price
    {
        get => _price;
        set { if (SetProperty(ref _price, value)) RefreshPromotion(DateTimeOffset.UtcNow); }
    }
    public string PictureUri { get; set; }
    public string PictureFileName { get; set; }
    public int CatalogBrandId { get; set; }
    public CatalogBrand CatalogBrand { get; set; }
    public int CatalogTypeId { get; set; }
    public CatalogType CatalogType { get; set; }
    public int AvailableStock { get; set; }
    public int RestockThreshold { get; set; }
    public int MaxStockThreshold { get; set; }
    public bool OnReorder { get; set; }
    public bool IsAvailable { get; set; } = true;
    public DateTime? AvailableFrom { get; set; }
    public DateTime? AvailableUntil { get; set; }
}
