using System.Collections.ObjectModel;
using System.Globalization;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;
using eShop.Shop.API;
using eShop.Suppliers;

namespace eShop.ClientApp.ViewModels;

public sealed record ShopCategorySelection(long Id,string Name,string Path,long? ParentId=null);
public partial class ProductCategoryTreeRow(ShopCategorySelection category,int depth,bool hasChildren,bool isExpanded,bool isSelected):ObservableObject
{
    public ShopCategorySelection Category {get;}=category;
    public int Depth {get;}=depth;
    public bool HasChildren {get;}=hasChildren;
    public bool IsExpanded {get;}=isExpanded;
    public Thickness Indent=>new(Depth*20,0,0,0);
    public string ToggleText=>HasChildren?(IsExpanded?"▾":"▸"):"·";
    public string SelectionText=>IsSelected?"已选择":"选择";
    [ObservableProperty] private bool _isSelected=isSelected;
    partial void OnIsSelectedChanged(bool value)=>OnPropertyChanged(nameof(SelectionText));
}

public sealed record ProductFilterChoice(string Name,string DisplayName);

public partial class ProductTagChoice(string name):ObservableObject
{
    public string Name {get;}=name;
    [ObservableProperty] private bool _isSelected;
}
public partial class ProductEditorImage:ObservableObject
{
    public Guid ImageKey {get;init;}=Guid.NewGuid();
    public byte[] Bytes {get;set;}
    public int? TemplateId {get;set;}
    public bool Uploaded {get;set;}
    [ObservableProperty] private ImageSource _source;
    [ObservableProperty] private bool _isPrimary;
    [ObservableProperty] private int _position;
    [ObservableProperty] private bool _canMovePrevious;
    [ObservableProperty] private bool _canMoveNext;
    [ObservableProperty] private bool _isDropTarget;
    public string PrimaryText=>IsPrimary?"当前主图":"设为主图";
    partial void OnIsPrimaryChanged(bool value)=>OnPropertyChanged(nameof(PrimaryText));
}

public partial class ShopWorkspaceViewModel(IShopWorkspaceService service,IDialogService dialogs,INavigationService navigation,IStoreCommerceService commerce=null,IAppEnvironmentService environment=null,IShopSupplierService supplierService=null,ShopRegistrationService operations=null,IShopContext shopContext=null):ViewModelBase(navigation)
{
    private readonly IShopSupplierService _supplierService=supplierService??service as IShopSupplierService;
    public ObservableCollection<SupplierOption> SupplierOptions {get;}=[];
    [ObservableProperty] private SupplierOption _selectedSupplier;
    [ObservableProperty] private string _barcode="";
    [ObservableProperty] private string _supplierMessage="";
    private long? _originalSupplierId;
    private bool _supplierReady;
    private void SetSupplier(long? id,string name="")
    {
        _originalSupplierId=id;_supplierReady=_supplierService is null;
        SupplierOptions.Clear();SupplierOptions.Add(new(0,"未选择"));
        if(id is >0)SupplierOptions.Add(new(id.Value,string.IsNullOrWhiteSpace(name)?"原供货商":name));
        SelectedSupplier=SupplierOptions.Last();SupplierMessage="";
    }
    private async Task LoadSupplierOptionsAsync(int shopId,CancellationToken ct)
    {
        if(_supplierService is null)return;
        try
        {
            var choices=await _supplierService.GetSupplierOptionsAsync(shopId,ct);
            ct.ThrowIfCancellationRequested();if(!IsEditing||CurrentShop?.Id!=shopId)return;
            var selectedId=SelectedSupplier?.Id??_originalSupplierId??0;
            SupplierOptions.Clear();SupplierOptions.Add(new(0,"未选择"));
            foreach(var option in choices)SupplierOptions.Add(option);
            SelectedSupplier=SupplierOptions.FirstOrDefault(x=>x.Id==selectedId);
            if(SelectedSupplier is null)
            {
                SelectedSupplier=SupplierOptions[0];
                SupplierMessage="原供货商已删除，请重新选择供货商后保存。";
            }
            else SupplierMessage="";
            _supplierReady=true;
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception){_supplierReady=false;SupplierMessage="供货商加载失败，请点击重新加载选项后再保存。";}
    }
    private readonly HashSet<long> _collapsedEditorCategories=[];
    [ObservableProperty] private bool _isCategoryTreeVisible;
    [ObservableProperty] private bool _isBrandSelectionVisible;
    [ObservableProperty] private bool _isTagSelectionVisible;
    [ObservableProperty] private bool _isSupplierSelectionVisible;
    [ObservableProperty] private bool _isImageEditingVisible;
    public ObservableCollection<ProductCategoryTreeRow> EditorCategoryRows {get;}=[];
    private void RebuildEditorCategoryRows()
    {
        EditorCategoryRows.Clear();var ids=CategoryChoices.Where(x=>x.Id>0).Select(x=>x.Id).ToHashSet();
        var children=CategoryChoices.Where(x=>x.ParentId is >0).ToLookup(x=>x.ParentId.Value);var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(ShopCategorySelection category,int depth)
        {
            if(!seen.Add(category.Name))return;
            var descendants=category.Id>0?children[category.Id].OrderBy(x=>x.Name).ToList():[];
            var expanded=!_collapsedEditorCategories.Contains(category.Id);
            EditorCategoryRows.Add(new(category,depth,descendants.Count>0,expanded,category.Name==ProductCategoryName));
            if(expanded)foreach(var child in descendants)Add(child,depth+1);
        }
        foreach(var root in CategoryChoices.Where(x=>x.ParentId is null or 0||!ids.Contains(x.ParentId.Value)).OrderBy(x=>x.Name))Add(root,0);
    }
    private void UpdateEditorCategorySelection()
    {foreach(var row in EditorCategoryRows)row.IsSelected=row.Category.Name==ProductCategoryName;}
    [RelayCommand] private void ToggleEditorCategory(ProductCategoryTreeRow row)
    {
        if(!CanEditMetadata||row is null||!row.HasChildren||!CategoryChoices.Contains(row.Category))return;
        if(!_collapsedEditorCategories.Add(row.Category.Id))_collapsedEditorCategories.Remove(row.Category.Id);RebuildEditorCategoryRows();
    }
    [RelayCommand] private void SelectEditorCategory(ProductCategoryTreeRow row)
    {
        if(!CanEditMetadata||row is null||!CategoryChoices.Contains(row.Category))return;
        SelectedCategoryChoice=row.Category;
    }
    public ObservableCollection<ShopCategorySelection> CategoryChoices {get;}=[];
    [ObservableProperty] private ShopCategorySelection _selectedCategoryChoice;
    private bool _syncingCategoryChoice;
    partial void OnSelectedCategoryChoiceChanged(ShopCategorySelection value)
    {if(!_syncingCategoryChoice&&value is not null)ProductCategoryName=value.Name;UpdateEditorCategorySelection();}
    private void SyncCategoryChoice()
    {
        if(_syncingCategoryChoice)return;
        _syncingCategoryChoice=true;
        try
        {
            var selected=CategoryChoices.FirstOrDefault(x=>x.Name==ProductCategoryName);
            if(selected is null&&!string.IsNullOrWhiteSpace(ProductCategoryName)){selected=new(0,ProductCategoryName,ProductCategoryName);CategoryChoices.Add(selected);RebuildEditorCategoryRows();}
            SelectedCategoryChoice=selected;
        }
        finally{_syncingCategoryChoice=false;}
    }
    private void ReplaceCategoryChoices(IEnumerable<ShopMetadataFacet> rows)
    {
        _syncingCategoryChoice=true;
        try
        {
            CategoryChoices.Clear();
            foreach(var row in rows.DistinctBy(x=>x.Name).OrderBy(x=>x.DisplayPath))CategoryChoices.Add(new(row.Id,row.Name,row.DisplayPath,row.ParentId));
        }
        finally{_syncingCategoryChoice=false;}
        SyncCategoryChoice();RebuildEditorCategoryRows();
    }
    public ObservableCollection<string> CategoryOptions {get;}=[];
    public ObservableCollection<string> BrandOptions {get;}=[];
    public ObservableCollection<ProductTagChoice> TagOptions {get;}=[];
    [ObservableProperty] private string _metadataMessage="";
    private bool _settingMetadata,_syncingTags;
    public bool CanEditMetadata=>CanManage&&IsEditing&&!IsWorking;
    partial void OnProductCategoryNameChanged(string value)
    {
        if(!_settingMetadata)_productCategoryId=1;
        if(!string.IsNullOrWhiteSpace(value)&&!CategoryOptions.Contains(value))CategoryOptions.Add(value);
        SyncCategoryChoice();
    }
    partial void OnProductBrandNameChanged(string value)
    {
        if(!_settingMetadata)_productBrandId=1;
        if(!string.IsNullOrWhiteSpace(value)&&!BrandOptions.Contains(value))BrandOptions.Add(value);
    }
    private const int TemplatePageSize=10;
    private int _templatePage, _templateCount;
    public ObservableCollection<CatalogItem> PlatformTemplates {get;}=[];
    [ObservableProperty] private bool _isTemplatePickerVisible;
    [ObservableProperty] private string _templateSearchText="";
    [ObservableProperty] private string _templateMessage="";
    private bool _owned;
    private int? _requestedShop;
    [ObservableProperty] private int? _linkedProductId;
    public bool HasLinkedProduct=>LinkedProductId.HasValue;
    public string LinkedProductText=>$"当前定位商品：#{LinkedProductId}";
    partial void OnLinkedProductIdChanged(int? value){OnPropertyChanged(nameof(HasLinkedProduct));OnPropertyChanged(nameof(LinkedProductText));}
    [RelayCommand] private Task ClearLinkedProductAsync()=>RunAsync(async ct=>{LinkedProductId=null;_page=0;await LoadAsync(ct);});
    private int _page;
    private long _count;
    private CancellationTokenSource _lifetime=new();
    public ObservableCollection<ShopDirectoryEntry> Shops {get;}=[];
    public ObservableCollection<ShopProduct> Products {get;}=[];
    [ObservableProperty] private ShopDirectoryEntry _currentShop;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private string _message="";
    [ObservableProperty] private string _searchText="";
    [ObservableProperty] private int _publicationFilterIndex;
    public ObservableCollection<ProductFilterChoice> FilterCategoryOptions {get;}=[new(null,"全部分类")];
    public ObservableCollection<ProductFilterChoice> FilterBrandOptions {get;}=[new(null,"全部品牌")];
    public ObservableCollection<ProductFilterChoice> FilterTagOptions {get;}=[new(null,"全部标签")];
    [ObservableProperty] private ProductFilterChoice _categoryFilter=new(null,"全部分类");
    [ObservableProperty] private ProductFilterChoice _brandFilter=new(null,"全部品牌");
    [ObservableProperty] private ProductFilterChoice _tagFilter=new(null,"全部标签");
    public ObservableCollection<SupplierOption> FilterSupplierOptions {get;}=[new(0,"全部供货商")];
    [ObservableProperty] private SupplierOption _supplierFilter=new(0,"全部供货商");
    private int _loadedSupplierFilterShopId;
    private string _supplierFilterLoadWarning="";
    public Task SelectSupplierFilterAsync(SupplierOption choice)
    {
        if(!CanFilterProducts||choice is null||!FilterSupplierOptions.Contains(choice)||Equals(choice,SupplierFilter))return Task.CompletedTask;
        return RunAsync(async ct=>{SupplierFilter=choice;_page=0;_count=0;Products.Clear();NotifyPaging();await LoadAsync(ct);});
    }
    private async Task EnsureSupplierFiltersAsync(CancellationToken ct)
    {
        if(!CanManage||_supplierService is null||_loadedSupplierFilterShopId==CurrentShop.Id)return;
        try
        {
            var choices=await _supplierService.GetSupplierOptionsAsync(CurrentShop.Id,ct);ct.ThrowIfCancellationRequested();
            var selected=SupplierFilter;FilterSupplierOptions.Clear();FilterSupplierOptions.Add(new(0,"全部供货商"));
            foreach(var choice in choices)FilterSupplierOptions.Add(choice);
            // Keep a deleted selection until the user explicitly clears it, so a refresh cannot broaden the result silently.
            if(selected.Id>0&&!choices.Any(x=>x.Id==selected.Id))FilterSupplierOptions.Add(selected);
            SupplierFilter=FilterSupplierOptions.First(x=>x.Id==selected.Id);OnPropertyChanged(nameof(SupplierFilter));
            _loadedSupplierFilterShopId=CurrentShop.Id;_supplierFilterLoadWarning="";
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception){_supplierFilterLoadWarning="供货商筛选选项加载失败，请刷新重试。";}
    }
    private int _loadedProductFilterShopId;
    private string _productFilterLoadWarning="";
    public Task SelectMetadataFilterAsync(string kind,ProductFilterChoice choice)
    {
        if(!CanFilterProducts||choice is null)return Task.CompletedTask;
        var options=kind switch{"categories"=>FilterCategoryOptions,"brands"=>FilterBrandOptions,"tags"=>FilterTagOptions,_=>null};
        var selected=kind switch{"categories"=>CategoryFilter,"brands"=>BrandFilter,"tags"=>TagFilter,_=>null};
        if(options is null||!options.Contains(choice)||Equals(choice,selected))return Task.CompletedTask;
        return RunAsync(async ct=>
        {
            if(kind=="categories")CategoryFilter=choice;else if(kind=="brands")BrandFilter=choice;else TagFilter=choice;
            _page=0;_count=0;Products.Clear();NotifyPaging();await LoadAsync(ct);
        });
    }
    private void ResetProductFilters()
    {
        _loadedProductFilterShopId=0;_productFilterLoadWarning="";_loadedSupplierFilterShopId=0;_supplierFilterLoadWarning="";
        SupplierFilter=new(0,"全部供货商");FilterSupplierOptions.Clear();FilterSupplierOptions.Add(SupplierFilter);
        CategoryFilter=new(null,"全部分类");BrandFilter=new(null,"全部品牌");TagFilter=new(null,"全部标签");
        FilterCategoryOptions.Clear();FilterCategoryOptions.Add(CategoryFilter);
        FilterBrandOptions.Clear();FilterBrandOptions.Add(BrandFilter);
        FilterTagOptions.Clear();FilterTagOptions.Add(TagFilter);
    }
    private async Task EnsureProductFiltersAsync(CancellationToken ct)
    {
        if(!CanManage||_loadedProductFilterShopId==CurrentShop.Id)return;
        try
        {
            async Task<List<string>> Names(string kind)
            {
                var names=new List<string>();var index=0;
                while(true)
                {
                    var page=await service.GetShopMetadataAsync(CurrentShop.Id,kind,"",index,100,ct);
                    ct.ThrowIfCancellationRequested();names.AddRange(page.Data.Select(x=>x.Name));
                    if(page.Data.Count==0||(index+1L)*100>=page.Count)break;
                    index++;
                }
                return names.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToList();
            }
            var categories=await Names("categories");var brands=await Names("brands");var tags=await Names("tags");
            void Fill(ObservableCollection<ProductFilterChoice> options,List<string> names,ProductFilterChoice selected,string all)
            {
                options.Clear();options.Add(new(null,all));foreach(var name in names)options.Add(new(name,name));
                if(selected.Name is not null&&!names.Contains(selected.Name))options.Add(selected);
            }
            Fill(FilterCategoryOptions,categories,CategoryFilter,"全部分类");Fill(FilterBrandOptions,brands,BrandFilter,"全部品牌");Fill(FilterTagOptions,tags,TagFilter,"全部标签");
            OnPropertyChanged(nameof(CategoryFilter));OnPropertyChanged(nameof(BrandFilter));OnPropertyChanged(nameof(TagFilter));
            _loadedProductFilterShopId=CurrentShop.Id;_productFilterLoadWarning="";
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception){_productFilterLoadWarning="分类、品牌或标签筛选选项加载失败，请刷新重试。";}
    }
    public bool CanFilterProducts=>CanManage&&!IsWorking&&!IsEditing;
    public Task SelectPublicationFilterAsync(int index)
    {
        if(index is <0 or >2||index==PublicationFilterIndex||!CanFilterProducts)return Task.CompletedTask;
        return RunAsync(async ct=>
        {
            PublicationFilterIndex=index;_page=0;_count=0;Products.Clear();NotifyPaging();await LoadAsync(ct);
        });
    }
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private bool _expirySettingsAvailable;
    [ObservableProperty] private bool _expirySettingsVisible;
    [ObservableProperty] private bool _productIsPerishable;
    [ObservableProperty] private string _productShelfLifeDays;
    [ObservableProperty] private string _productExpiryWarningDays;
    [ObservableProperty] private string _productExpiryCriticalDays;

    [RelayCommand]
    private Task LoadExpirySettingsAsync() => RunAsync(async ct =>
    {
        if (!CanManage || !IsEditing || _editingId <= 0 || operations is null)
            return;
        var target = new ShopOperationsTarget(CurrentShop.Id, CurrentShop.Name, false);
        var capabilities = await operations.GetOperationAsync<eShop.Shop.API.ShopCapabilitiesDto>(target, "/capabilities", ct);
        if (capabilities.FeatureVersion < 21 || capabilities.Role != "Owner")
        {
            Message = "商品效期设置需要店主权限及店铺效期功能。";
            return;
        }
        var value = await operations.GetOperationAsync<eShop.Shop.API.ShopProductExpirySettings>(target,
            $"/inventory/expiry/products/{_editingId}", ct);
        ct.ThrowIfCancellationRequested();
        ProductIsPerishable = value.IsPerishable;
        ProductShelfLifeDays = value.ShelfLifeDays?.ToString(CultureInfo.InvariantCulture);
        ProductExpiryWarningDays = value.ExpiryWarningDays.ToString(CultureInfo.InvariantCulture);
        ProductExpiryCriticalDays = value.ExpiryCriticalDays.ToString(CultureInfo.InvariantCulture);
        ExpirySettingsVisible = true;
    });

    [RelayCommand]
    private Task SaveExpirySettingsAsync() => RunAsync(async ct =>
    {
        if (!CanManage || !IsEditing || !ExpirySettingsVisible || _editingId <= 0 || operations is null)
            return;
        int? shelfLife = null;
        if (!string.IsNullOrWhiteSpace(ProductShelfLifeDays))
        {
            if (!int.TryParse(ProductShelfLifeDays, out var days) || days is < 1 or > 3650)
            {
                Message = "默认保质期须为 1 至 3650 天。";
                return;
            }
            shelfLife = days;
        }
        if (!int.TryParse(ProductExpiryWarningDays, out var warning) || warning is < 0 or > 3650 ||
            !int.TryParse(ProductExpiryCriticalDays, out var critical) || critical < 0 || critical > warning)
        {
            Message = "紧急提醒天数须介于 0 与提前提醒天数之间，提前提醒最多 3650 天。";
            return;
        }
        var target = new ShopOperationsTarget(CurrentShop.Id, CurrentShop.Name, false);
        var settings = new eShop.Shop.API.ShopProductExpirySettings(ProductIsPerishable, shelfLife, warning, critical);
        await operations.PutOperationAsync<eShop.Shop.API.ShopProductExpirySettings, eShop.Shop.API.ShopProductExpirySettings>(
            target, $"/inventory/expiry/products/{_editingId}", settings, Guid.NewGuid().ToString("N"), ct);
        ct.ThrowIfCancellationRequested();
        Message = "商品效期设置已保存。";
    });
    [ObservableProperty] private string _productName="";
    [ObservableProperty] private string _description="";
    [ObservableProperty] private string _price="";
    [ObservableProperty] private bool _purchaseFieldsVisible;
    [ObservableProperty] private string _purchaseUnit;
    [ObservableProperty] private string _purchaseTaxRate;
    [ObservableProperty] private bool _priceIncludesTax;
    [ObservableProperty] private ShopWarehouseDto[] _purchaseWarehouses = [];
    [ObservableProperty] private ShopWarehouseDto _purchaseWarehouse;
    [ObservableProperty] private string _supplierSku;
    [ObservableProperty] private string _purchasePrice;
    [ObservableProperty] private string _minOrderQuantity;
    [ObservableProperty] private string _leadTimeDays;
    [ObservableProperty] private string _inventorySummary;
    [ObservableProperty] private string _purchaseReadiness;
    [ObservableProperty] private string[] _warehouseStock = [];
    [ObservableProperty] private bool _availableQuantityVisible;
    private long? _loadedPurchaseSupplier;
    private int _legacyStockSnapshot;
    private Guid _newProductKey;
    [ObservableProperty] private bool _published=true;
    private int _editingId;
    private int _productCategoryId=1,_productBrandId=1;
    [ObservableProperty] private string _productCategoryName="";
    [ObservableProperty] private string _productBrandName="";
    [ObservableProperty] private string[] _productTags=[];
    public string ProductTagsText=>string.Join("、",ProductTags??[]);
    partial void OnProductTagsChanged(string[] value){OnPropertyChanged(nameof(ProductTagsText));SyncTagOptions();}
    private void AddTagOption(string name)
    {
        if(string.IsNullOrWhiteSpace(name)||TagOptions.Any(x=>x.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))return;
        var option=new ProductTagChoice(name);
        option.PropertyChanged+=(_,e)=>
        {
            if(!_syncingTags&&e.PropertyName==nameof(ProductTagChoice.IsSelected))
                ProductTags=TagOptions.Where(x=>x.IsSelected).Select(x=>x.Name).ToArray();
        };
        TagOptions.Add(option);
    }
    private void SyncTagOptions()
    {
        _syncingTags=true;
        try
        {
            foreach(var tag in ProductTags??[])AddTagOption(tag);
            foreach(var option in TagOptions)option.IsSelected=(ProductTags??[]).Contains(option.Name,StringComparer.OrdinalIgnoreCase);
        }
        finally{_syncingTags=false;}
    }
    private void SetProductMetadata(int categoryId,string categoryName,int brandId,string brandName,string[] tags)
    {
        _settingMetadata=true;
        try
        {
            _productCategoryId=categoryId;_productBrandId=brandId;
            ProductCategoryName=categoryName??"";ProductBrandName=brandName??"";ProductTags=(tags??[]).ToArray();
        }
        finally{_settingMetadata=false;}
    }
    public ObservableCollection<ProductEditorImage> EditorImages {get;}=[];
    private bool _galleryDirty,_galleryReady=true;
    private readonly HashSet<Guid> _knownImageKeys=[];
    private readonly HashSet<Guid> _removedImageKeys=[];
    [ObservableProperty] private string _imageMessage="";
    public bool CanEditImages=>CanEditMetadata&&_galleryReady;
    private void GalleryReady(bool value){_galleryReady=value;OnPropertyChanged(nameof(CanEditImages));}
    [ObservableProperty] private string _copiedTemplatePictureUri;
    [ObservableProperty] private ImageSource _editorPhoto;
    [ObservableProperty] private bool _isImagePreviewVisible;
    [ObservableProperty] private ImageSource _previewPhoto;
    [ObservableProperty] private string _previewCaption="";
    [ObservableProperty] private double _previewZoom=1;
    [ObservableProperty] private double _previewOffsetX;
    [ObservableProperty] private double _previewOffsetY;
    partial void OnPreviewZoomChanged(double value){PreviewOffsetX=0;PreviewOffsetY=0;}
    private readonly List<(Guid? Key,ImageSource Source,string Caption)> _previewImages=[];
    private int _previewIndex,_previewSession,_previewShopId,_previewProductId;
    private CancellationTokenSource _previewCancellation;
    [ObservableProperty] private bool _isPreviewLoading;
    [ObservableProperty] private string _previewMessage="";
    public string PreviewPosition=>_previewImages.Count==0?"":$"{_previewIndex+1} / {_previewImages.Count}";
    public bool CanPreviousPreviewImage=>IsImagePreviewVisible&&!IsPreviewLoading&&_previewIndex>0;
    public bool CanNextPreviewImage=>IsImagePreviewVisible&&!IsPreviewLoading&&_previewIndex+1<_previewImages.Count;
    partial void OnIsPreviewLoadingChanged(bool value)=>NotifyPreviewNavigation();
    private void NotifyPreviewNavigation()
    {
        OnPropertyChanged(nameof(PreviewPosition));OnPropertyChanged(nameof(CanPreviousPreviewImage));OnPropertyChanged(nameof(CanNextPreviewImage));
    }
    private int BeginImagePreview(ImageSource source,string caption)
    {
        CloseImagePreview();_previewCancellation=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _previewImages.Add((null,source,caption));_previewIndex=0;
        ShowImagePreview(source,caption);NotifyPreviewNavigation();return _previewSession;
    }
    public void OpenImagePreview(ImageSource source,string caption)
    {
        if(!IsEditing||source is null)return;
        BeginImagePreview(source,caption);
        var images=EditorImages.Where(x=>x.Source is not null).ToList();var selected=images.FindIndex(x=>ReferenceEquals(x.Source,source));
        if(selected<0)return;
        _previewImages.Clear();
        foreach(var image in images)_previewImages.Add((null,image.Source,$"{ProductName} · 第 {image.Position} 张"+(image.IsPrimary?"（主图）":"")));
        _previewIndex=selected;ShowImagePreview(source,caption);NotifyPreviewNavigation();
    }
    public async Task OpenProductImagePreview(ShopProduct product)
    {
        if(IsEditing||product is null||!Products.Contains(product)||!product.HasPhoto||CurrentShop is null)return;
        var source=product.Photo;var caption=$"{product.Name} · 商品图片";var session=BeginImagePreview(source,caption);
        _previewShopId=CurrentShop.Id;_previewProductId=product.Id;var ct=_previewCancellation.Token;IsPreviewLoading=true;
        try
        {
            var rows=(await service.GetProductGalleryAsync(_previewShopId,product.Id,ct)).OrderBy(x=>x.DisplayOrder).ToList();
            if(session!=_previewSession||!IsImagePreviewVisible||ct.IsCancellationRequested)return;
            if(rows.Count==0)return;
            var primary=rows.FindIndex(x=>x.IsPrimary);if(primary<0)primary=0;
            _previewImages.Clear();
            for(var i=0;i<rows.Count;i++)_previewImages.Add((rows[i].ImageKey,i==primary?source:null,$"{product.Name} · 第 {i+1} 张"+(rows[i].IsPrimary?"（主图）":"")));
            _previewIndex=primary;ShowImagePreview(source,_previewImages[primary].Caption);
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception){if(session==_previewSession)PreviewMessage="商品图片列表加载失败，请关闭预览后重试。";}
        finally{if(session==_previewSession){IsPreviewLoading=false;NotifyPreviewNavigation();}}
    }
    private void ShowImagePreview(ImageSource source,string caption)
    {
        PreviewPhoto=source;PreviewCaption=caption;PreviewZoom=1;PreviewOffsetX=0;PreviewOffsetY=0;IsImagePreviewVisible=true;
    }
    private async Task MovePreviewImageAsync(int offset)
    {
        if(!IsImagePreviewVisible||IsPreviewLoading)return;
        var next=_previewIndex+offset;if(next<0||next>=_previewImages.Count)return;
        var session=_previewSession;var ct=_previewCancellation.Token;var image=_previewImages[next];
        IsPreviewLoading=true;PreviewMessage="";
        try
        {
            if(image.Source is null&&image.Key.HasValue)
            {
                var bytes=await service.GetProductGalleryPhotoAsync(_previewShopId,_previewProductId,image.Key.Value,ct);
                if(session!=_previewSession||!IsImagePreviewVisible||ct.IsCancellationRequested)return;
                if(bytes is not {Length:>0})throw new InvalidDataException("图片为空。");
                image.Source=ImageSource.FromStream(()=>new MemoryStream(bytes,false));_previewImages[next]=image;
            }
            _previewIndex=next;ShowImagePreview(image.Source,image.Caption);
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception){if(session==_previewSession)PreviewMessage="图片加载失败，请再次点击上一张或下一张重试。";}
        finally{if(session==_previewSession){IsPreviewLoading=false;NotifyPreviewNavigation();}}
    }
    public bool HandleImagePreviewWheel(int delta,double pointerX=0,double pointerY=0,double viewportWidth=0,double viewportHeight=0)
    {
        if(!IsImagePreviewVisible||PreviewPhoto is null||delta==0)return false;
        var anchored=viewportWidth>0&&viewportHeight>0&&double.IsFinite(viewportWidth)&&double.IsFinite(viewportHeight);
        if(anchored&&(!double.IsFinite(pointerX)||!double.IsFinite(pointerY)||pointerX<0||pointerX>viewportWidth||pointerY<0||pointerY>viewportHeight))return false;
        var oldZoom=PreviewZoom;var newZoom=Math.Clamp(oldZoom+delta/120d*0.5,1,5);
        if(newZoom==oldZoom)return true;
        var ratio=newZoom/oldZoom;
        // Image transforms use the viewport center as their origin. Keep the image point under the cursor fixed.
        var offsetX=(pointerX-viewportWidth/2)*(1-ratio)+PreviewOffsetX*ratio;
        var offsetY=(pointerY-viewportHeight/2)*(1-ratio)+PreviewOffsetY*ratio;
        PreviewZoom=newZoom;
        if(anchored)
        {
            var maxX=viewportWidth*(newZoom-1)/2;var maxY=viewportHeight*(newZoom-1)/2;
            PreviewOffsetX=Math.Clamp(offsetX,-maxX,maxX);PreviewOffsetY=Math.Clamp(offsetY,-maxY,maxY);
        }
        return true;
    }
    public async Task<bool> HandleImagePreviewKeyAsync(string key)
    {
        if(!IsImagePreviewVisible)return false;
        switch(key)
        {
            case "Left":await MovePreviewImageAsync(-1);return true;
            case "Right":await MovePreviewImageAsync(1);return true;
            case "Escape":CloseImagePreview();return true;
            default:return false;
        }
    }
    [RelayCommand] private Task PreviousPreviewImageAsync()=>MovePreviewImageAsync(-1);
    [RelayCommand] private Task NextPreviewImageAsync()=>MovePreviewImageAsync(1);
    [RelayCommand] private void CloseImagePreview()
    {
        _previewSession++;_previewCancellation?.Cancel();_previewCancellation?.Dispose();_previewCancellation=null;
        IsImagePreviewVisible=false;PreviewPhoto=null;_previewImages.Clear();_previewIndex=0;IsPreviewLoading=false;PreviewMessage="";NotifyPreviewNavigation();
    }
    [RelayCommand] private void TogglePreviewZoom()
    {
        if(!IsImagePreviewVisible||PreviewPhoto is null)return;
        if(PreviewZoom>1)ResetImagePreview();
        else{PreviewZoom=2;PreviewOffsetX=0;PreviewOffsetY=0;}
    }
    [RelayCommand] private void ZoomImageIn(){if(IsImagePreviewVisible)PreviewZoom=Math.Min(5,PreviewZoom+0.5);}
    [RelayCommand] private void ZoomImageOut(){if(IsImagePreviewVisible)PreviewZoom=Math.Max(1,PreviewZoom-0.5);}
    [RelayCommand] private void ResetImagePreview(){PreviewZoom=1;PreviewOffsetX=0;PreviewOffsetY=0;}
    public bool HasEditorPhoto=>EditorPhoto is not null;
    public string EditorPhotoAction=>HasEditorPhoto?"更换商品图片":"上传商品图片";
    partial void OnEditorPhotoChanged(ImageSource value){OnPropertyChanged(nameof(HasEditorPhoto));OnPropertyChanged(nameof(EditorPhotoAction));}
    public bool HasCopiedTemplatePicture=>!string.IsNullOrEmpty(CopiedTemplatePictureUri);
    partial void OnCopiedTemplatePictureUriChanged(string value)=>OnPropertyChanged(nameof(HasCopiedTemplatePicture));
    private void ClearTemplatePhoto(){EditorImages.Clear();_knownImageKeys.Clear();_removedImageKeys.Clear();_galleryDirty=false;GalleryReady(true);ImageMessage="";CopiedTemplatePictureUri=null;EditorPhoto=null;}
    public void SelectEditorPhoto(byte[] bytes)
    {
        if(!CanEditImages)throw new InvalidOperationException("请在新增或编辑商品时选择图片。");
        var main=EditorImages.FirstOrDefault(x=>x.IsPrimary);
        if(main is null)AppendEditorPhotos([bytes]);else ReplaceEditorPhoto(main,bytes);
    }
    private static void ValidateEditorPhoto(byte[] bytes)
    {
        if(bytes is null||bytes.Length==0||bytes.Length>10*1024*1024)throw new InvalidOperationException("请选择不超过 10 MB 的商品图片。");
        var valid=bytes.Length>=3&&bytes[0]==0xff&&bytes[1]==0xd8&&bytes[2]==0xff
            ||bytes.Length>=8&&bytes.AsSpan(0,8).SequenceEqual(new byte[]{0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a})
            ||bytes.Length>=12&&bytes.AsSpan(0,4).SequenceEqual("RIFF"u8)&&bytes.AsSpan(8,4).SequenceEqual("WEBP"u8)
            ||bytes.Length>=6&&(bytes.AsSpan(0,6).SequenceEqual("GIF87a"u8)||bytes.AsSpan(0,6).SequenceEqual("GIF89a"u8))
            ||bytes.Length>=2&&bytes[0]=='B'&&bytes[1]=='M';
        if(!valid)throw new InvalidOperationException("支持 JPG、PNG、WebP、GIF、BMP 图片，请重新选择。");
    }
    public void AppendEditorPhotos(IReadOnlyList<byte[]> files)
    {
        if(!CanEditImages)throw new InvalidOperationException("请先等待图片列表加载完成。");
        if(EditorImages.Count+files.Count>20)throw new InvalidOperationException("每件商品最多 20 张图片。");
        foreach(var bytes in files)ValidateEditorPhoto(bytes);
        foreach(var bytes in files)
        {
            var data=bytes.ToArray();EditorImages.Add(new(){Bytes=data,Source=ImageSource.FromStream(()=>new MemoryStream(data,false))});
        }
        _galleryDirty=true;NormalizePrimary();ImageMessage="图片已加入，保存商品后上传。";
    }
    public void ReplaceEditorPhoto(ProductEditorImage image,byte[] bytes)
    {
        if(!CanEditImages||!EditorImages.Contains(image))throw new InvalidOperationException("图片当前不可更换。");
        ValidateEditorPhoto(bytes);var data=bytes.ToArray();image.Bytes=data;image.TemplateId=null;image.Uploaded=false;
        image.Source=ImageSource.FromStream(()=>new MemoryStream(data,false));_galleryDirty=true;
        if(image.IsPrimary){EditorPhoto=image.Source;CopiedTemplatePictureUri=null;}
        ImageMessage="图片已更换，保存商品后上传。";
    }
    private void NormalizePrimary()
    {
        var main=EditorImages.FirstOrDefault(x=>x.IsPrimary)??EditorImages.FirstOrDefault();
        foreach(var image in EditorImages)image.IsPrimary=ReferenceEquals(image,main);
        EditorPhoto=main?.Source;
        UpdateImagePositions();
    }
    private void UpdateImagePositions()
    {
        for(var index=0;index<EditorImages.Count;index++)
        {
            EditorImages[index].Position=index+1;
            EditorImages[index].CanMovePrevious=index>0;
            EditorImages[index].CanMoveNext=index<EditorImages.Count-1;
        }
    }
    private void MovePhoto(ProductEditorImage image,int offset)
    {
        if(!CanEditImages)return;
        var index=EditorImages.IndexOf(image);var destination=index+offset;
        if(index<0||destination<0||destination>=EditorImages.Count)return;
        EditorImages.Move(index,destination);UpdateImagePositions();_galleryDirty=true;
        ImageMessage="图片顺序已调整，保存商品后生效。主图保持不变。";
    }
    [RelayCommand] private void MovePhotoPrevious(ProductEditorImage image)=>MovePhoto(image,-1);
    [RelayCommand] private void MovePhotoNext(ProductEditorImage image)=>MovePhoto(image,1);
    public void MovePhotoTo(ProductEditorImage image,ProductEditorImage target)
    {
        if(!EditorImages.Contains(image)||!EditorImages.Contains(target))return;
        MovePhoto(image,EditorImages.IndexOf(target)-EditorImages.IndexOf(image));
    }
    [RelayCommand] private void SetPrimaryPhoto(ProductEditorImage image)
    {
        if(!CanEditImages||!EditorImages.Contains(image))return;
        foreach(var item in EditorImages)item.IsPrimary=ReferenceEquals(item,image);
        EditorPhoto=image.Source;_galleryDirty=true;
    }
    [RelayCommand] private async Task DeleteEditorPhotoAsync(ProductEditorImage image)
    {
        if(!CanEditImages||!EditorImages.Contains(image)||dialogs is null)return;
        if(!await dialogs.ShowConfirmationAsync("确定删除这张图片？保存商品后生效；取消编辑可保留原图。","删除商品图片","删除","取消"))return;
        if(!CanEditImages||!EditorImages.Contains(image))return;
        if(_knownImageKeys.Contains(image.ImageKey))_removedImageKeys.Add(image.ImageKey);
        if(image.TemplateId.HasValue)CopiedTemplatePictureUri=null;
        EditorImages.Remove(image);_galleryDirty=true;NormalizePrimary();
        ImageMessage=EditorImages.Count==0?"图片已全部移除，保存商品后生效。":"图片已移除，保存商品后生效。";
    }
    [RelayCommand] private Task LoadEditorGalleryAsync()=>RunAsync(async ct=>
    {
        if(!CanManage||!IsEditing||_editingId<=0)return;
        if(_galleryDirty){ImageMessage="请先保存图片修改，或取消编辑后重新打开商品。";return;}
        GalleryReady(false);ImageMessage="";var id=_editingId;var shopId=CurrentShop.Id;
        try
        {
            var rows=await service.GetProductGalleryAsync(shopId,id,ct);var images=new List<ProductEditorImage>();
            foreach(var row in rows)
            {
                var bytes=await service.GetProductGalleryPhotoAsync(shopId,id,row.ImageKey,ct);
                images.Add(new(){ImageKey=row.ImageKey,Uploaded=true,IsPrimary=row.IsPrimary,Source=bytes is {Length:>0}?ImageSource.FromStream(()=>new MemoryStream(bytes,false)):null});
            }
            ct.ThrowIfCancellationRequested();if(!IsEditing||_editingId!=id||CurrentShop.Id!=shopId)return;
            EditorImages.Clear();_knownImageKeys.Clear();_removedImageKeys.Clear();foreach(var image in images){EditorImages.Add(image);_knownImageKeys.Add(image.ImageKey);}
            if(images.Count>0)NormalizePrimary();GalleryReady(true);
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception){ImageMessage="商品图片加载失败，请点击重新加载图片后再保存。";}
    });
    private async Task PrepareGalleryAsync(CancellationToken ct)
    {
        foreach(var image in EditorImages.Where(x=>x.TemplateId.HasValue&&x.Bytes is null).ToArray())
        {
            image.Bytes=await service.GetPlatformTemplatePhotoAsync(image.TemplateId.Value,ct);
            if(image.Bytes is not {Length:>0})EditorImages.Remove(image);
        }
        NormalizePrimary();
    }
    private async Task SaveGalleryAsync(CancellationToken ct)
    {
        if(!_galleryDirty||(EditorImages.Count==0&&_removedImageKeys.Count==0))return;
        foreach(var image in EditorImages.Where(x=>!x.Uploaded))
        {
            await service.UploadProductGalleryPhotoAsync(CurrentShop.Id,_editingId,image.ImageKey,image.Bytes,ct);image.Uploaded=true;_knownImageKeys.Add(image.ImageKey);
        }
        await service.SaveProductGalleryAsync(CurrentShop.Id,_editingId,new(EditorImages.Select(x=>x.ImageKey).ToArray(),EditorImages.FirstOrDefault(x=>x.IsPrimary)?.ImageKey??Guid.Empty,_removedImageKeys.ToArray()),ct);
    }
    public bool CanManage=>_owned&&CurrentShop?.CanManage==true;
    public bool CanCopyPlatformTemplate=>CanManage&&IsEditing&&_editingId==0;
    public string TemplatePageText=>$"共 {_templateCount} 条 · 第 {_templatePage+1} / {Math.Max(1,(_templateCount+TemplatePageSize-1)/TemplatePageSize)} 页";
    public bool CanPreviousTemplatePage=>!IsWorking&&_templatePage>0;
    public bool CanNextTemplatePage=>!IsWorking&&(_templatePage+1)*TemplatePageSize<_templateCount;
    partial void OnIsEditingChanged(bool value){if(!value)CloseImagePreview();ExpirySettingsAvailable=value&&_editingId>0&&operations is not null;ExpirySettingsVisible=false;OnPropertyChanged(nameof(CanCopyPlatformTemplate));OnPropertyChanged(nameof(CanFilterProducts));OnPropertyChanged(nameof(CanEditMetadata));OnPropertyChanged(nameof(CanEditImages));}
    public bool HasShop=>CurrentShop is not null;
    public bool IsCustomerBrowse=>!_owned;
    public bool ShowShopList=>!_owned;
    public string ReloadShopText=>_owned?"刷新本店资料":"重新加载店铺列表";
    public string PageText=>$"第 {_page+1} 页 · 共 {_count} 件商品";
    public string ManagementPageText=>$"共 {_count} 条 · 第 {_page+1} / {Math.Max(1,(_count+19)/20)} 页";
    public bool CanPreviousPage=>HasShop&&!IsWorking&&_page>0;
    public bool CanNextPage=>HasShop&&!IsWorking&&(_page+1)*20<_count;
    partial void OnIsWorkingChanged(bool value){NotifyPaging();NotifyTemplatePaging();OnPropertyChanged(nameof(CanFilterProducts));OnPropertyChanged(nameof(CanEditMetadata));OnPropertyChanged(nameof(CanEditImages));}
    private void NotifyTemplatePaging()
    {
        OnPropertyChanged(nameof(TemplatePageText));OnPropertyChanged(nameof(CanPreviousTemplatePage));OnPropertyChanged(nameof(CanNextTemplatePage));
    }
    private void NotifyPaging()
    {
        OnPropertyChanged(nameof(PageText));OnPropertyChanged(nameof(ManagementPageText));
        OnPropertyChanged(nameof(CanPreviousPage));OnPropertyChanged(nameof(CanNextPage));
    }
    public override void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        _owned=query.TryGetValue("manage",out var mode)&&Convert.ToBoolean(mode);
        _requestedShop=query.TryGetValue("shopId",out var id)?Convert.ToInt32(id):null;
        LinkedProductId=query.TryGetValue("productId",out var product)?Convert.ToInt32(product):null;
        if(LinkedProductId.HasValue){PublicationFilterIndex=0;SearchText="";}
    }
    partial void OnCurrentShopChanged(ShopDirectoryEntry value)
    {ClosePurchaseAttributes();ResetProductFilters();ClearTemplatePhoto();CategoryOptions.Clear();CategoryChoices.Clear();EditorCategoryRows.Clear();_collapsedEditorCategories.Clear();SelectedCategoryChoice=null;BrandOptions.Clear();TagOptions.Clear();OnPropertyChanged(nameof(CanManage));OnPropertyChanged(nameof(HasShop));OnPropertyChanged(nameof(IsCustomerBrowse));OnPropertyChanged(nameof(CanCopyPlatformTemplate));OnPropertyChanged(nameof(CanFilterProducts));OnPropertyChanged(nameof(CanEditMetadata));NotifyPaging();}
    public override Task InitializeAsync()=>RunAsync(async ct=>
    {
        if(_lifetime.IsCancellationRequested){_lifetime.Dispose();_lifetime=new();ct=_lifetime.Token;}
        Products.Clear();_page=0;_count=0;CurrentShop=null;IsEditing=false;Shops.Clear();
        foreach(var shop in await service.GetStoreDirectoryAsync(_owned,ct))Shops.Add(shop);
        var selection=_owned?ShopWorkspaceSelection.Resolve(Shops.ToArray(),_requestedShop,shopContext?.CurrentShopId):null;
        var selected=_owned?selection.Selected:_requestedShop.HasValue?Shops.FirstOrDefault(x=>x.Id==_requestedShop):Shops.Count==1?Shops[0]:null;
        OnPropertyChanged(nameof(ShowShopList));OnPropertyChanged(nameof(ReloadShopText));
        if(selected is not null){await OpenShopCoreAsync(selected,ct);}
        else Message=_owned?selection.Message:_requestedShop.HasValue?"本店当前不可访问，请刷新申请状态或联系平台。":Shops.Count==0?"暂无可浏览的店铺。":"请选择店铺。";
    });
    public void Stop(){CloseImagePreview();_lifetime.Cancel();}
    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if(IsWorking)return;
        IsWorking=true;Message="";
        try{await action(_lifetime.Token);}
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){Message=ex.Message;}
        finally{IsWorking=false;}
    }
    public void ToggleProductDetails(ShopProduct product)
    {
        if(product is null||!Products.Contains(product))return;
        var expand=!product.IsExpanded;
        foreach(var item in Products)item.IsExpanded=expand&&ReferenceEquals(item,product);
    }
    private async Task LoadAsync(CancellationToken ct)
    {
        if(CurrentShop is null)return;
        await EnsureSupplierFiltersAsync(ct);
        await EnsureProductFiltersAsync(ct);
        bool? published=CanManage?PublicationFilterIndex switch{1=>true,2=>false,_=>null}:null;
        var page=await service.GetStoreProductsAsync(CurrentShop.Id,CanManage,_page,SearchText,ct,published,CanManage?CategoryFilter.Name:null,CanManage?BrandFilter.Name:null,CanManage?TagFilter.Name:null,LinkedProductId,CanManage&&SupplierFilter.Id>0?SupplierFilter.Id:null);
        if(page.Data.Count==0&&_page>0){_page=Math.Max(0,Math.Min(_page-1,(int)((page.Count-1)/20)));await LoadAsync(ct);return;}
        await Task.WhenAll(page.Data.Where(p=>!string.IsNullOrEmpty(p.PictureFileName)).Select(async product=>
        {
            try{product.Picture=await service.GetStoreProductPhotoAsync(CurrentShop.Id,product.Id,CanManage,ct);}
            catch(OperationCanceledException){throw;}
            catch{Message="部分商品图片未能加载，可刷新重试。";}
        }));
        ct.ThrowIfCancellationRequested();Products.Clear();foreach(var product in page.Data)Products.Add(product);
        _count=page.Count;NotifyPaging();Message=Products.Count==0?"暂无匹配的商品。":"";
        if(_productFilterLoadWarning.Length>0)Message+=_productFilterLoadWarning;
        if(_supplierFilterLoadWarning.Length>0)Message+=_supplierFilterLoadWarning;
    }
    [RelayCommand] private Task OpenShopAsync(ShopDirectoryEntry shop)
        => shop is null ? Task.CompletedTask : RunAsync(ct => OpenShopCoreAsync(shop, ct));

    private async Task OpenShopCoreAsync(ShopDirectoryEntry shop, CancellationToken ct)
    {
        if (!_owned && shopContext is not null) await shopContext.SetShopAsync(shop.Id);
        ct.ThrowIfCancellationRequested();
        CurrentShop = shop;
        IsEditing = false;
        _page = 0;
        await LoadAsync(ct);
    }
    [RelayCommand] private Task RefreshAsync()=>RunAsync(async ct=>{IsEditing=false;_page=0;_loadedSupplierFilterShopId=0;_loadedProductFilterShopId=0;await LoadAsync(ct);});
    public Task OpenProductReviewsAsync(ShopProduct product)
        => IsCustomerBrowse && CurrentShop is not null
            ? NavigationService.NavigateToAsync("ShopProductReviews",new Dictionary<string,object>{{"shopId",CurrentShop.Id},{"productId",product.Id}})
            : Task.CompletedTask;
    [RelayCommand] private async Task CartAsync()
    {
        if(CurrentShop is null)return;
        if(shopContext is not null)await shopContext.SetShopAsync(CurrentShop.Id);
        await Services.Basket.CustomerCartNavigation.OpenAsync(NavigationService);
    }
    [RelayCommand] private Task AddToCartAsync(ShopProduct product)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||product is null||commerce is null||!product.Published||product.AvailableStock<=0){Message="该商品当前不可购买。";return;}
        if(product.Variants?.Values is { Length: >0 })OpenPurchaseAttributes(product);
        else await AddPurchaseAsync(product,1,[],ct);
    });
    [RelayCommand] private Task NextAsync()=>RunAsync(async ct=>{if((_page+1)*20>=_count)return;_page++;await LoadAsync(ct);});
    [RelayCommand] private Task PreviousAsync()=>RunAsync(async ct=>{if(_page==0)return;_page--;await LoadAsync(ct);});
    [RelayCommand] private async Task AddAsync(){if(!CanManage||IsWorking)return;
        _newProductKey = Guid.Empty;
        await RunAsync(async ct =>
        {
            var shop = CurrentShop;
            var capabilities = await service.GetProductCapabilitiesAsync(shop.Id, ct);
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(CurrentShop, shop)) return;
            _newProductKey = Guid.NewGuid();
            ResetPurchaseEditor();
            InventorySummary = capabilities.InventoryEnabled ? "新商品的库存为 0。" : "库存模块未启用";
            if (capabilities.FeatureVersion >= 25 && operations is not null)
                await LoadPurchaseWarehousesAsync(shop, null, ct);
        });
        if (!CanManage || _newProductKey == Guid.Empty) return;
        IsCategoryTreeVisible=IsBrandSelectionVisible=IsTagSelectionVisible=IsSupplierSelectionVisible=IsImageEditingVisible=false;_collapsedEditorCategories.Clear();ClearTemplatePhoto();SetVariants(null);SetProductMetadata(1,"",1,"",[]);_editingId=0;Barcode="";SetSupplier(0);ProductName=Description="";Price="0";Published=true;IsTemplatePickerVisible=false;IsEditing=true;OnPropertyChanged(nameof(CanCopyPlatformTemplate));await LoadMetadataOptionsAsync();}
    [RelayCommand] private async Task EditAsync(ShopProduct product){if(!CanManage||IsWorking||product is null)return;IsCategoryTreeVisible=IsBrandSelectionVisible=IsTagSelectionVisible=IsSupplierSelectionVisible=IsImageEditingVisible=false;_collapsedEditorCategories.Clear();ClearTemplatePhoto();SetVariants(product.Variants);SetProductMetadata(product.CatalogTypeId,product.CatalogTypeName,product.CatalogBrandId,product.CatalogBrandName,product.Tags);_editingId=product.Id;
        ResetPurchaseEditor();
        _legacyStockSnapshot = product.AvailableStock;
        InventorySummary = product.InventoryEnabled ? $"可售：{product.AvailableQuantity:0.####}" : "库存模块未启用";
        AvailableQuantityVisible = product.InventoryEnabled;
        Barcode=product.Barcode??"";SetSupplier(product.SupplierId,product.SupplierName);EditorPhoto=product.Photo;GalleryReady(false);ProductName=product.Name;Description=product.Description;Price=product.Price.ToString(CultureInfo.CurrentCulture);Published=product.Published;IsTemplatePickerVisible=false;IsEditing=true;OnPropertyChanged(nameof(CanCopyPlatformTemplate));await LoadMetadataOptionsAsync();await LoadEditorGalleryAsync();await LoadProductPurchaseAsync();}
    [RelayCommand] private Task LoadMetadataOptionsAsync()=>RunAsync(async ct=>
    {
        if(!CanManage||!IsEditing)return;
        MetadataMessage="";var shopId=CurrentShop.Id;var categoryRows=new List<ShopMetadataFacet>();
        await LoadSupplierOptionsAsync(shopId,ct);
        await LoadAttributeDefinitionsAsync(ct);
        try
        {
            async Task<List<string>> Names(string kind)
            {
                var names=new List<string>();var pageIndex=0;
                while(true)
                {
                    var page=await service.GetShopMetadataAsync(shopId,kind,"",pageIndex,100,ct);
                    ct.ThrowIfCancellationRequested();names.AddRange(page.Data.Select(x=>x.Name));
                    if(kind=="categories")categoryRows.AddRange(page.Data);
                    if((pageIndex+1L)*100>=page.Count||page.Data.Count==0)break;
                    pageIndex++;
                }
                return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            var categories=await Names("categories");var brands=await Names("brands");var tags=await Names("tags");
            if(!IsEditing||CurrentShop?.Id!=shopId)return;
            // Replacing choices must not clear the current draft or template-provided names.
            if(!string.IsNullOrWhiteSpace(ProductCategoryName)&&!categories.Contains(ProductCategoryName))categories.Add(ProductCategoryName);
            if(!string.IsNullOrWhiteSpace(ProductBrandName)&&!brands.Contains(ProductBrandName))brands.Add(ProductBrandName);
            var category=ProductCategoryName;var brand=ProductBrandName;var categoryId=_productCategoryId;var brandId=_productBrandId;
            CategoryOptions.Clear();foreach(var name in categories)CategoryOptions.Add(name);
            ReplaceCategoryChoices(categoryRows);
            if(environment?.CatalogService is {} catalogService){
                try{
                    var templates=(await catalogService.GetCatalogTypeAsync().WaitAsync(ct)??[]).Where(x=>x.Id>0&&!string.IsNullOrWhiteSpace(x.Type)).DistinctBy(x=>x.Id).ToDictionary(x=>x.Id);
                    if(!IsEditing||CurrentShop?.Id!=shopId)return;
                    string TemplatePath(eShop.ClientApp.Models.Catalog.CatalogType node){
                        var parts=new List<string>();var seen=new HashSet<int>();
                        while(seen.Add(node.Id)){parts.Insert(0,node.Type.Trim());if(node.ParentId is not {} parent||!templates.TryGetValue(parent,out var next))break;node=next;}
                        return string.Join(" / ",parts);
                    }
                    foreach(var path in templates.Values.Select(TemplatePath).Distinct(StringComparer.OrdinalIgnoreCase).Order()){
                        if(!CategoryOptions.Contains(path))CategoryOptions.Add(path);
                        if(!CategoryChoices.Any(x=>x.Name==path))CategoryChoices.Add(new(0,path,"平台模板 / "+path));
                    }
                    RebuildEditorCategoryRows();
                }catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
                catch(Exception){MetadataMessage="平台分类模板暂时无法读取，本店分类仍可使用。";}
            }
            BrandOptions.Clear();foreach(var name in brands)BrandOptions.Add(name);
            SetProductMetadata(categoryId,category,brandId,brand,ProductTags);
            TagOptions.Clear();foreach(var tag in tags)AddTagOption(tag);SyncTagOptions();
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception){MetadataMessage="店铺分类、品牌和标签加载失败，请点击重新加载。当前商品信息已保留。";}
    });
    [RelayCommand] private void ClearCategory(){if(CanEditMetadata)ProductCategoryName="";}
    [RelayCommand] private void ClearBrand(){if(CanEditMetadata)ProductBrandName="";}
    [RelayCommand] private void ClearTags(){if(CanEditMetadata)ProductTags=[];}
    [RelayCommand] private void CancelEdit(){if(_saving)return;ClearTemplatePhoto();IsTemplatePickerVisible=false;IsEditing=false;}
    [RelayCommand] private Task OpenPlatformTemplatesAsync()
    {
        if(!CanCopyPlatformTemplate||IsWorking)return Task.CompletedTask;
        IsTemplatePickerVisible=true;
        return LoadPlatformTemplatesAsync(0);
    }
    [RelayCommand] private void ClosePlatformTemplates()=>IsTemplatePickerVisible=false;
    [RelayCommand] private Task SearchPlatformTemplatesAsync()=>LoadPlatformTemplatesAsync(0);
    [RelayCommand] private Task PreviousPlatformTemplatesAsync()=>CanPreviousTemplatePage?LoadPlatformTemplatesAsync(_templatePage-1):Task.CompletedTask;
    [RelayCommand] private Task NextPlatformTemplatesAsync()=>CanNextTemplatePage?LoadPlatformTemplatesAsync(_templatePage+1):Task.CompletedTask;
    private Task LoadPlatformTemplatesAsync(int page)=>RunAsync(async ct=>
    {
        if(!CanCopyPlatformTemplate||!IsTemplatePickerVisible)return;
        PlatformTemplates.Clear();TemplateMessage="";_templateCount=0;_templatePage=0;NotifyTemplatePaging();
        if(environment?.CatalogService is null){TemplateMessage="平台模板服务暂不可用，请稍后重试。";return;}
        var shopId=CurrentShop.Id;
        try
        {
            var result=await environment.CatalogService.GetCatalogPageAsync(TemplateSearchText,"product",null,null,page,TemplatePageSize,true);
            ct.ThrowIfCancellationRequested();
            if(!CanCopyPlatformTemplate||!IsTemplatePickerVisible||CurrentShop.Id!=shopId)return;
            foreach(var item in result.Data??[])PlatformTemplates.Add(item);
            _templatePage=result.PageIndex;_templateCount=result.Count;NotifyTemplatePaging();
            if(PlatformTemplates.Count==0)TemplateMessage="暂无匹配的平台模板。";
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception){TemplateMessage="平台模板加载失败，请重试。";}
    });
    [RelayCommand] private void CopyPlatformTemplate(CatalogItem template)
    {
        if(!CanCopyPlatformTemplate||IsWorking||template is null||!PlatformTemplates.Contains(template))return;
        ProductName=template.Name??"";Description=template.Description??"";Price=template.Price.ToString(CultureInfo.CurrentCulture);
        Barcode="";SelectedSupplier=SupplierOptions.FirstOrDefault(x=>x.Id==0);_originalSupplierId=0;
        Published=false;IsTemplatePickerVisible=false;
        EditorImages.Clear();CopiedTemplatePictureUri=template.PictureUri;
        EditorImages.Add(new(){TemplateId=template.Id,Source=template.PictureUri,IsPrimary=true});
        _galleryDirty=true;NormalizePrimary();
        SetProductMetadata(template.CatalogTypeId,template.CatalogType?.Type,template.CatalogBrandId,template.CatalogBrand?.Brand,template.Tags);
        Message="已复制模板内容，保存商品时将一并复制模板图片。保存后可通过库存单据录入库存。";
    }
    public Task UploadPhotoAsync(ShopProduct product,byte[] bytes)=>RunAsync(async ct=>
    {
        if(!CanManage||product is null)return;
        await service.UploadStoreProductPhotoAsync(CurrentShop.Id,product.Id,bytes,ct);await LoadAsync(ct);Message="商品图片已保存。";
    });
    [RelayCommand]
    private Task OpenDataExportAsync() =>
        CanManage && CurrentShop is { } shop
            ? NavigationService.NavigateToAsync("DataExport",
                new Dictionary<string, object> { ["shopId"] = shop.Id, ["shopName"] = shop.Name })
            : Task.CompletedTask;

    [RelayCommand]
    private Task OpenInventoryAdjustmentAsync() =>
        CurrentShop is { } shop && _editingId > 0 && AvailableQuantityVisible
            ? NavigationService.NavigateToAsync("ShopOperationsWorkspace?section=shop-finance-inventory",
                new Dictionary<string, object> { ["shopId"] = shop.Id, ["productId"] = _editingId })
            : Task.CompletedTask;

    private void ResetPurchaseEditor()
    {
        PurchaseFieldsVisible = AvailableQuantityVisible = false;
        PurchaseUnit = SupplierSku = PurchasePrice = MinOrderQuantity = LeadTimeDays = PurchaseReadiness = "";
        PurchaseTaxRate = "0";
        PriceIncludesTax = true;
        PurchaseWarehouses = [];
        PurchaseWarehouse = null;
        WarehouseStock = [];
        _loadedPurchaseSupplier = null;
        _legacyStockSnapshot = 0;
    }

    private async Task LoadPurchaseWarehousesAsync(ShopDirectoryEntry shop, long? warehouseId, CancellationToken ct)
    {
        var target = new ShopOperationsTarget(shop.Id, shop.Name, false);
        var warehouses = await operations.GetOperationAsync<ShopWarehouseDto[]>(target, "/products/purchase-warehouses", ct);
        ct.ThrowIfCancellationRequested();
        PurchaseWarehouses = [new(0, "", "未设置", false, true), .. warehouses.Where(w => w.IsActive || w.Id == warehouseId)];
        PurchaseWarehouse = PurchaseWarehouses.FirstOrDefault(w => w.Id == warehouseId) ?? PurchaseWarehouses[0];
        PurchaseFieldsVisible = true;
    }

    private Task LoadProductPurchaseAsync() => RunAsync(async ct =>
    {
        if (operations is null || CurrentShop is not { } shop || !IsEditing || _editingId <= 0) return;
        var capabilities = await service.GetProductCapabilitiesAsync(shop.Id, ct);
        if (capabilities.FeatureVersion < 25) return;
        var target = new ShopOperationsTarget(shop.Id, shop.Name, false);
        var path = $"/products/{_editingId}";
        var details = await operations.GetOperationAsync<ShopProductPurchaseDetails>(target, path + "/purchase-details", ct);
        var readiness = await operations.GetOperationAsync<ShopProductPurchaseReadiness>(target, path + "/purchase-readiness", ct);
        var fields = details.Fields;
        await LoadPurchaseWarehousesAsync(shop, fields.DefaultWarehouseId, ct);
        PurchaseUnit = fields.PurchaseUnit;
        PurchaseTaxRate = fields.PurchaseTaxRate.ToString("0.####", CultureInfo.CurrentCulture);
        PriceIncludesTax = fields.PriceIncludesTax;
        SupplierSku = fields.SupplierSku;
        PurchasePrice = fields.PurchasePrice?.ToString(CultureInfo.CurrentCulture);
        MinOrderQuantity = fields.MinOrderQuantity?.ToString(CultureInfo.CurrentCulture);
        LeadTimeDays = fields.LeadTimeDays?.ToString(CultureInfo.CurrentCulture);
        _loadedPurchaseSupplier = SelectedSupplier?.Id;
        UpdateProductStock(details);
        var missing = new List<string>();
        if (!readiness.HasName) missing.Add("商品名称");
        if (!readiness.HasSupplier) missing.Add("主供应商");
        if (!readiness.HasUnit) missing.Add("采购单位");
        if (!readiness.HasTax) missing.Add("采购税率");
        if (!readiness.HasWarehouse) missing.Add("启用的默认仓库");
        if (!readiness.HasShelfLife) missing.Add("默认保质期");
        PurchaseReadiness = readiness.Ready ? "采购资料已齐全" : "采购待补充：" + string.Join("、", missing);
    });

    partial void OnSelectedSupplierChanged(SupplierOption value)
    {
        if (_loadedPurchaseSupplier is not long supplier || value is null || value.Id == supplier) return;
        SupplierSku = PurchasePrice = MinOrderQuantity = LeadTimeDays = "";
        _loadedPurchaseSupplier = value.Id;
    }

    private void UpdateProductStock(ShopProductPurchaseDetails details)
    {
        AvailableQuantityVisible = details.InventoryEnabled;
        WarehouseStock = details.Warehouses.Select(w =>
            $"{w.WarehouseName} · 在库 {w.OnHand:0.####} / 已预留 {w.Reserved:0.####} / 可售 {w.Available:0.####}").ToArray();
        InventorySummary = details.InventoryEnabled
            ? $"在库 {details.Warehouses.Sum(w => w.OnHand):0.####} / 已预留 {details.Warehouses.Sum(w => w.Reserved):0.####} / 可售 {details.Warehouses.Sum(w => w.Available):0.####}"
            : "库存模块未启用";
    }

    [RelayCommand]
    private Task RefreshProductStockAsync() => RunAsync(async ct =>
    {
        if (operations is null || CurrentShop is not { } shop || !PurchaseFieldsVisible || _editingId <= 0) return;
        var details = await operations.GetOperationAsync<ShopProductPurchaseDetails>(
            new(shop.Id, shop.Name, false), $"/products/{_editingId}/purchase-details", ct);
        UpdateProductStock(details);
    });

    [RelayCommand]
    private Task OpenProductOpeningAsync() => RunAsync(async ct =>
    {
        if (operations is null || CurrentShop is not { } shop || !PurchaseFieldsVisible) return;
        var target = new ShopOperationsTarget(shop.Id, shop.Name, false);
        var snapshot = await operations.GetOperationAsync<ShopOpeningLine[]>(target, "/inventory/opening/export?format=json", ct);
        var line = snapshot.SingleOrDefault(row => row.ProductId == _editingId);
        var product = line is null ? "这件商品没有期初记录。" :
            $"期初在库 {line.QuantityOnHand:0.####}，已预留 {line.QuantityReserved:0.####}。";
        var result = await operations.GetOperationAsync<ShopInventoryReconciliation>(
            new(shop.Id, shop.Name, false), "/inventory/reconciliation", ct);
        await dialogs.ShowAlertAsync($"{product}\n库存差异 {result.MismatchCount} 项，成本待核实 {result.MissingCostCount} 项。期初交割请从店铺期初库存流程办理。",
            "期初库存核对", "关闭");
    });

    private static decimal? OptionalPurchaseAmount(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!decimal.TryParse(text, out var amount) || amount < 0 || decimal.Round(amount, 4) != amount)
            throw new FormatException("采购价及最小起订量须为有效数字，最多四位小数。");
        return amount;
    }

    private ShopProductPurchaseFields ReadPurchaseFields()
    {
        if (!PurchaseFieldsVisible) return null;
        if (!decimal.TryParse(PurchaseTaxRate, out var tax) || tax is < 0 or > 1 || decimal.Round(tax, 4) != tax)
            throw new FormatException("采购税率须为 0 至 1，最多四位小数，例如 0.13。");
        int? lead = null;
        if (!string.IsNullOrWhiteSpace(LeadTimeDays))
        {
            if (!int.TryParse(LeadTimeDays, out var days) || days is < 0 or > 3650)
                throw new FormatException("采购提前期须为 0 至 3650 天。");
            lead = days;
        }
        var quantity = OptionalPurchaseAmount(MinOrderQuantity);
        if (quantity == 0) throw new FormatException("最小起订量须大于零。");
        return new(PurchaseUnit, tax, PriceIncludesTax, PurchaseWarehouse?.Id is > 0 ? PurchaseWarehouse.Id : null,
            SupplierSku, OptionalPurchaseAmount(PurchasePrice), quantity, lead);
    }
    private bool _saving;
    [RelayCommand] private Task SaveAsync()=>RunAsync(async ct=>
    {
        if(!CanManage||!IsEditing)return;
        if(!_supplierReady){Message="请先重新加载供货商选项，再保存商品。";return;}
        if((Barcode?.Trim().Length??0)>50||Barcode?.Any(char.IsControl)==true){Message="商品条码最多 50 个字符，不能包含控制字符。";return;}
        if(!_galleryReady){Message="请先重新加载商品图片，再保存商品。";return;}
        if (string.IsNullOrWhiteSpace(ProductName) || !decimal.TryParse(Price, out var price) || price < 0)
        {
            Message = "请填写商品名称和有效的非负价格。";
            return;
        }

        var purchaseFields = ReadPurchaseFields();
        _saving=true;
        try
        {
            var variants = BuildVariants();
            await PrepareGalleryAsync(ct);
            var saved=await service.SaveStoreProductAsync(CurrentShop.Id,new(){Id=_editingId,ProductKey=_editingId==0?_newProductKey:Guid.Empty,Name=ProductName.Trim(),Description=Description,Price=price,AvailableStock=PurchaseFieldsVisible?0:_legacyStockSnapshot,Published=Published,
                PurchaseFields=purchaseFields,
                Variants=variants,Barcode=Barcode?.Trim()??"",SupplierId=_supplierService is null?_originalSupplierId:SelectedSupplier?.Id??0,CatalogTypeId=_productCategoryId,CatalogTypeName=ProductCategoryName??"",CatalogBrandId=_productBrandId,CatalogBrandName=ProductBrandName??"",Tags=ProductTags.ToArray()},ct);
            if(saved.Id<=0)throw new InvalidOperationException("保存商品未返回有效编号，请刷新列表确认。");
            _editingId=saved.Id;
            OnPropertyChanged(nameof(CanCopyPlatformTemplate));
                try{await SaveGalleryAsync(ct);}
                catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
                catch(Exception){Message="商品已保存，但图片上传失败。请再次点击保存重试，商品不会重复创建。";return;}
            ClearTemplatePhoto();IsEditing=false;_loadedSupplierFilterShopId=0;_loadedProductFilterShopId=0;await LoadAsync(ct);Message="商品及图片已保存。";
        }
        finally{_saving=false;}
    });
    [RelayCommand] private Task TogglePublicationAsync(ShopProduct product)=>RunAsync(async ct=>
    {
        if(!CanManage||product is null||IsEditing)return;
        var publish=!product.Published;
        if(publish)await service.PublishStoreProductAsync(CurrentShop.Id,product.Id,ct);
        else await service.UnpublishStoreProductAsync(CurrentShop.Id,product.Id,ct);
        product.Published=publish;
        await LoadAsync(ct);Message=publish?"商品已上架。":"商品已下架。";
    });
    [RelayCommand] private Task DeleteAsync(ShopProduct product)=>RunAsync(async ct=>
    {
        if(!CanManage||product is null)return;
        if(!await dialogs.ShowConfirmationAsync($"确定删除“{product.Name}”？","删除商品","删除","取消"))return;
        ct.ThrowIfCancellationRequested();var shopId=CurrentShop.Id;
        try{await service.DeleteStoreProductAsync(shopId,product.Id,ct);}
        catch(ShopProductDeletionBlockedException ex)
        {
            Message=ex.Message;
            if(!await dialogs.ShowConfirmationAsync(ex.Message+"\n是否立即下架该商品？","无法删除商品","下架","取消"))return;
            ct.ThrowIfCancellationRequested();
            if(!CanManage||CurrentShop.Id!=shopId)return;
            await service.UnpublishStoreProductAsync(shopId,product.Id,ct);
            _page=0;await LoadAsync(ct);Message="商品已下架。";return;
        }
        _page=0;await LoadAsync(ct);
    });
    [RelayCommand] private Task DetailsAsync(ShopProduct product)=>product is null?Task.CompletedTask:dialogs.ShowAlertAsync($"{product.Description}\n价格：{eShop.ClientApp.Services.Theme.CurrencyDisplayState.Current.Format(product.Price)}\n库存：{product.AvailableStock}",product.Name,"关闭");
}
