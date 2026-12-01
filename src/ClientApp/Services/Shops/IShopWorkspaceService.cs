namespace eShop.ClientApp.Services.Shops;

public sealed record ShopDirectoryEntry(
    int Id, string Name, string CategoryName, string Address, bool CanManage,
    double? Latitude = null, double? Longitude = null,
    decimal? Rating = null, bool IsOpen = true,
    int? DeliveryRadiusMeters = null, bool SupportsPickup = false,
    string? CoverImageUrl = null,
    string? Announcement = null, string? Phone = null, string? WeChatId = null, string? WeChatQrUrl = null,
    bool IsStaff = false, string? Role = null, string? Introduction = null, string? BusinessHoursMessage = null)
{ public bool HistoryOnly { get; init; } }
public sealed record ShopProductPage(int PageIndex,int PageSize,long Count,List<ShopProduct> Data);
public sealed record ShopMetadataFacet(string Name,long ProductCount,long Id=0,long? ParentId=null,string Path="",int Depth=0)
{public string DisplayPath=>string.IsNullOrWhiteSpace(Path)?Name:Path;}
public sealed record ShopCategoryCopyNode(int SourceId,int? ParentSourceId,string Name);
public sealed record ShopCategoryCopyRequest(int RootSourceId,long? ParentId,string RootName,ShopCategoryCopyNode[] Nodes);
public sealed record ShopCategoryCopyResult(long RootId,int Count,int RenamedCount=0);
public sealed record ShopMetadataEdit(string Name,long? ParentId=null);
public sealed record ProductGalleryImage(Guid ImageKey,bool IsPrimary,int DisplayOrder);
public sealed record ProductGallerySelection(Guid[] ImageKeys,Guid PrimaryKey,Guid[] RemovedImageKeys=null);
public sealed record ShopMetadataFacetPage(int PageIndex,int PageSize,long Count,List<ShopMetadataFacet> Data);
public sealed class ShopProductDeletionBlockedException(string message):InvalidOperationException(message);
public sealed record ShopVariantValue(Guid Id, string Attribute, string Value, decimal PriceAdjustment, int Kind = 0, long? DefinitionId = null, bool Required = false, int Control = 0, Guid? ImageKey = null);
public sealed record ShopVariantCombination(Guid[] ValueIds, decimal PriceAdjustment);
public sealed record ShopQuantityPrice(int MinimumQuantity, decimal UnitPrice);
public sealed record ShopProductOffer(bool IsPercentage, decimal Discount, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
public sealed record ShopVariantConfiguration(ShopVariantValue[] Values, ShopVariantCombination[] Combinations, ShopQuantityPrice[] QuantityPrices = null, ShopProductOffer Offer = null, bool? AllowsCoupons = null, bool? AllowsComments = null, bool? AllowsRatings = null,
    string TrialMode = null, string TrialTerms = null, bool? HasPurchaseLottery = null, string LotteryTerms = null);

public sealed class ShopProduct:ObservableObject
{
    private bool _isExpanded;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsExpanded
    {
        get=>_isExpanded;
        set{if(SetProperty(ref _isExpanded,value))OnPropertyChanged(nameof(DetailsButtonText));}
    }
    [System.Text.Json.Serialization.JsonIgnore] public string DetailsButtonText=>IsExpanded?"收起":"详情";
    public ShopVariantConfiguration Variants { get; set; }
    public string Barcode {get;set;}
    public long? SupplierId {get;set;}
    public string SupplierName {get;set;}="";
    public int Id {get;set;}
    public string Name {get;set;}="";
    public string Description {get;set;}="";
    public decimal Price {get;set;}
    public int AvailableStock {get;set;}
    public Guid ProductKey { get; set; }
    public decimal AvailableQuantity { get; set; }
    public bool InventoryEnabled { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public eShop.Shop.API.ShopProductPurchaseFields PurchaseFields { get; set; }
    public decimal DisplayQuantity => InventoryEnabled ? AvailableQuantity : AvailableStock;
    public bool Published {get;set;}=true;
    public string PictureFileName {get;set;}="";
    public int CatalogTypeId {get;set;}=1;
    public string CatalogTypeName {get;set;}="";
    public int CatalogBrandId {get;set;}=1;
    public string CatalogBrandName {get;set;}="";
    public string[] Tags {get;set;}=[];
    public string TagsText=>string.Join("、",Tags??[]);
    [System.Text.Json.Serialization.JsonIgnore] public byte[] Picture {get;set;}
    [System.Text.Json.Serialization.JsonIgnore] public ImageSource Photo=>Picture is {Length:>0}?ImageSource.FromStream(()=>new MemoryStream(Picture,false)):null;
    [System.Text.Json.Serialization.JsonIgnore] public bool HasPhoto=>Picture is {Length:>0};
    public string StatusText=>Published?"在售":"已下架";
    public string PublicationActionText=>Published?"下架":"上架";
    public bool CanPurchase=>Published&&AvailableStock>0;
}
public sealed record ShopProductCapabilities(bool InventoryEnabled, int FeatureVersion = 0);

public interface IShopWorkspaceService
{
    Task<PublicMallPage> GetPublicMallProductsAsync(int? afterShop, int? afterProduct, string search, string category, CancellationToken ct)
        => Task.FromResult(new PublicMallPage([], null, null));
    Task<ShopPublicNavigation> GetPublicShopNavigationAsync(int shopId,CancellationToken ct)=>Task.FromResult(new ShopPublicNavigation([],[]));
    Task<ShopProductCapabilities> GetProductCapabilitiesAsync(int shopId, CancellationToken ct) =>
        Task.FromResult(new ShopProductCapabilities(false));
    Task<List<ProductGalleryImage>> GetProductGalleryAsync(int shopId,int productId,CancellationToken ct)=>Task.FromResult(new List<ProductGalleryImage>());
    Task<List<ProductGalleryImage>> GetPublishedProductGalleryAsync(int shopId,int productId,CancellationToken ct)=>Task.FromResult(new List<ProductGalleryImage>());
    Task<byte[]> GetPublishedProductGalleryPhotoAsync(int shopId,int productId,Guid imageKey,CancellationToken ct)=>Task.FromResult<byte[]>(null);
    Task<byte[]> GetProductGalleryPhotoAsync(int shopId,int productId,Guid imageKey,CancellationToken ct)=>Task.FromResult<byte[]>(null);
    Task UploadProductGalleryPhotoAsync(int shopId,int productId,Guid imageKey,byte[] bytes,CancellationToken ct)=>throw new NotSupportedException();
    Task SaveProductGalleryAsync(int shopId,int productId,ProductGallerySelection selection,CancellationToken ct)=>throw new NotSupportedException();
    Task<ShopMetadataFacetPage> GetShopMetadataAsync(int shopId,string kind,string search,int pageIndex,int pageSize,CancellationToken ct)=>throw new NotSupportedException();
    Task<ShopMetadataFacet> SaveShopMetadataAsync(int shopId,string kind,long? id,string name,CancellationToken ct)=>throw new NotSupportedException();
    Task<ShopMetadataFacet> SaveShopMetadataAsync(int shopId,string kind,long? id,string name,long? parentId,CancellationToken ct)
        =>parentId is >0?throw new NotSupportedException():SaveShopMetadataAsync(shopId,kind,id,name,ct);
    async Task<ShopCategoryCopyResult> CopyShopCategoryTreeAsync(int shopId,ShopCategoryCopyRequest request,CancellationToken ct)
    {
        if(request.Nodes.Length!=1)throw new NotSupportedException("当前服务不支持复制分类子树。");
        var saved=await SaveShopMetadataAsync(shopId,"categories",null,request.RootName,request.ParentId,ct);return new(saved.Id,1);
    }
    Task DeleteShopMetadataAsync(int shopId,string kind,long id,CancellationToken ct)=>throw new NotSupportedException();
    Task<List<ShopDirectoryEntry>> GetStoreDirectoryAsync(bool owned,CancellationToken ct);
    Task<List<ShopDirectoryEntry>> SearchStoreDirectoryAsync(string search,CancellationToken ct)
    {
        return SearchAsync();

        async Task<List<ShopDirectoryEntry>> SearchAsync()
        {
            var term=search?.Trim()??string.Empty;
            var shops=await GetStoreDirectoryAsync(false,ct);
            return term.Length==0
                ? shops
                : shops.Where(shop=>shop.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||
                                    shop.CategoryName.Contains(term,StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }
    async Task<ShopDirectoryEntry?> GetStoreDirectoryEntryAsync(int shopId, CancellationToken ct) =>
        (await GetStoreDirectoryAsync(false, ct)).FirstOrDefault(row => row.Id == shopId);
    Task<ShopDirectoryEntry?> GetPublicStoreDirectoryEntryAsync(int shopId, CancellationToken ct) =>
        GetStoreDirectoryEntryAsync(shopId, ct);
    Task<eShop.StoreCommerce.StoreAttributeDefinition[]> GetAttributeDefinitionsAsync(int shopId,CancellationToken ct)
        => Task.FromResult(Array.Empty<eShop.StoreCommerce.StoreAttributeDefinition>());
    Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct);
    Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published)
        =>published.HasValue?throw new NotSupportedException():GetStoreProductsAsync(shopId,management,page,search,ct);
    Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published,string category,string brand,string tag)
        =>category is not null||brand is not null||tag is not null?throw new NotSupportedException():GetStoreProductsAsync(shopId,management,page,search,ct,published);
    Task<ShopProduct> SaveStoreProductAsync(int shopId,ShopProduct product,CancellationToken ct);
    Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published,string category,string brand,string tag,int? productId)
        =>productId.HasValue?throw new NotSupportedException():GetStoreProductsAsync(shopId,management,page,search,ct,published,category,brand,tag);
    Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published,string category,string brand,string tag,int? productId,long? supplierId)
        =>supplierId.HasValue?throw new NotSupportedException():GetStoreProductsAsync(shopId,management,page,search,ct,published,category,brand,tag,productId);
    Task DeleteStoreProductAsync(int shopId,int productId,CancellationToken ct);
    Task UnpublishStoreProductAsync(int shopId,int productId,CancellationToken ct)=>throw new NotSupportedException();
    Task PublishStoreProductAsync(int shopId,int productId,CancellationToken ct)=>throw new NotSupportedException();
    Task<byte[]> GetPlatformTemplatePhotoAsync(int templateId,CancellationToken ct)=>throw new NotSupportedException("平台模板图片暂不可用。");
    Task<byte[]> GetStoreProductPhotoAsync(int shopId,int productId,bool management,CancellationToken ct)=>Task.FromResult<byte[]>(null);
    Task UploadStoreProductPhotoAsync(int shopId,int productId,byte[] bytes,CancellationToken ct)=>throw new NotSupportedException();
}
public sealed record ShopPublicNavigation(string[] Categories,string[] Brands);
