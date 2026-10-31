using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Images;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class ProductEditorViewModel : ViewModelBase
{
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly IDialogService _dialogService;
    private readonly IImagePreparationService _imagePreparationService;
    private CatalogItem _queryItem;
    private bool _initialized;

    [ObservableProperty] private CatalogItem _item = CreateEmptyItem();
    [ObservableProperty] private IReadOnlyList<CatalogBrand> _brands = Array.Empty<CatalogBrand>();
    [ObservableProperty] private IReadOnlyList<CatalogType> _types = Array.Empty<CatalogType>();
    [ObservableProperty] private CatalogBrand _selectedBrand;
    [ObservableProperty] private CatalogType _selectedType;
    [ObservableProperty] private ImageSpecification _selectedImageSpecification;
    [ObservableProperty] private ImageSource _previewImage;

    public ProductEditorViewModel(
        IAppEnvironmentService appEnvironmentService,
        IImagePreparationService imagePreparationService,
        IDialogService dialogService,
        INavigationService navigationService)
        : base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
        _imagePreparationService = imagePreparationService;
        _dialogService = dialogService;
        _selectedImageSpecification = ImageSpecifications.First(specification => specification.Size == ImageSize.Detail);
    }

    public IReadOnlyList<ImageSpecification> ImageSpecifications => _imagePreparationService.Specifications;

    public string PageTitle => Item.Id > 0 ? "修改商品" : "添加商品";

    public bool CanDelete => Item.Id > 0;

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        base.ApplyQueryAttributes(query);
        _queryItem = query.ValueAs<CatalogItem>("CatalogItem");
    }

    public override async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        Brands = (await _appEnvironmentService.CatalogService.GetCatalogBrandAsync()).ToArray();
        Types = (await _appEnvironmentService.CatalogService.GetCatalogTypeAsync()).ToArray();

        Item = _queryItem is null ? CreateEmptyItem() : Clone(_queryItem);
        SelectedBrand = Brands.FirstOrDefault(brand => brand.Id == Item.CatalogBrandId) ?? Brands.FirstOrDefault();
        SelectedType = Types.FirstOrDefault(type => type.Id == Item.CatalogTypeId) ?? Types.FirstOrDefault();
        PreviewImage = CreateImageSource(Item.PictureUri);
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(CanDelete));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy || !await ValidateAsync())
        {
            return;
        }

        try
        {
            await IsBusyFor(SaveCoreAsync);
            await _dialogService.ShowAlertAsync("商品已保存。", "保存成功", "确定");
        }
        catch (Exception exception)
        {
            await _dialogService.ShowAlertAsync(exception.Message, "保存失败", "确定");
        }
    }

    [RelayCommand]
    private async Task SelectImageAsync()
    {
        if (IsBusy || !await ValidateAsync())
        {
            return;
        }

        try
        {
            await IsBusyFor(async () =>
            {
                if (Item.Id <= 0)
                {
                    await SaveCoreAsync();
                }

                var prepared = await _imagePreparationService.PickAndPrepareAsync(
                    ImageOwnerType.Product,
                    Item.Id,
                    SelectedImageSpecification.Size);
                if (prepared is null)
                {
                    return;
                }

                PreviewImage = ImageSource.FromStream(prepared.OpenReadStream);
                Item = await _appEnvironmentService.CatalogService.UploadProductImageAsync(Item.Id, prepared);
                OnPropertyChanged(nameof(PageTitle));
                OnPropertyChanged(nameof(CanDelete));
            });
        }
        catch (Exception exception)
        {
            await _dialogService.ShowAlertAsync(exception.Message, "图片上传失败", "确定");
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!CanDelete || IsBusy)
        {
            return;
        }

        var confirmed = await _dialogService.ShowConfirmationAsync(
            $"确定删除“{Item.Name}”吗？此操作无法撤销。",
            "删除商品",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        try
        {
            await IsBusyFor(() => _appEnvironmentService.CatalogService.DeleteCatalogItemAsync(Item.Id));
            await NavigationService.PopAsync();
        }
        catch (Exception exception)
        {
            await _dialogService.ShowAlertAsync(exception.Message, "删除失败", "确定");
        }
    }

    private async Task SaveCoreAsync()
    {
        Item.CatalogBrandId = SelectedBrand.Id;
        Item.CatalogTypeId = SelectedType.Id;
        Item = Item.Id <= 0
            ? await _appEnvironmentService.CatalogService.CreateCatalogItemAsync(Item)
            : await _appEnvironmentService.CatalogService.UpdateCatalogItemAsync(Item);
        SelectedBrand = Brands.FirstOrDefault(brand => brand.Id == Item.CatalogBrandId) ?? SelectedBrand;
        SelectedType = Types.FirstOrDefault(type => type.Id == Item.CatalogTypeId) ?? SelectedType;
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(CanDelete));
    }

    private async Task<bool> ValidateAsync()
    {
        string message = null;
        if (string.IsNullOrWhiteSpace(Item.Name))
        {
            message = "请输入商品名称。";
        }
        else if (Item.Price < 0)
        {
            message = "商品价格不能小于 0。";
        }
        else if (SelectedBrand is null || SelectedType is null)
        {
            message = "请选择商品品牌和类型。";
        }
        else if (Item.AvailableStock < 0 || Item.RestockThreshold < 0 || Item.MaxStockThreshold < 0)
        {
            message = "库存数量和阈值不能小于 0。";
        }
        else if (Item.MaxStockThreshold > 0 && Item.AvailableStock > Item.MaxStockThreshold)
        {
            message = "当前库存不能大于最大库存。";
        }

        if (message is null)
        {
            return true;
        }

        await _dialogService.ShowAlertAsync(message, "请检查商品信息", "确定");
        return false;
    }

    private static CatalogItem CreateEmptyItem() => new()
    {
        Name = string.Empty,
        Description = string.Empty,
        PictureUri = string.Empty,
        PictureFileName = string.Empty
    };

    private static ImageSource CreateImageSource(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        return Uri.TryCreate(source, UriKind.Absolute, out var uri)
            ? ImageSource.FromUri(uri)
            : ImageSource.FromFile(source);
    }

    private static CatalogItem Clone(CatalogItem source) => new()
    {
        Id = source.Id,
        Name = source.Name,
        Description = source.Description,
        Price = source.Price,
        PictureUri = source.PictureUri,
        PictureFileName = source.PictureFileName,
        CatalogBrandId = source.CatalogBrandId,
        CatalogBrand = source.CatalogBrand,
        CatalogTypeId = source.CatalogTypeId,
        CatalogType = source.CatalogType,
        AvailableStock = source.AvailableStock,
        RestockThreshold = source.RestockThreshold,
        MaxStockThreshold = source.MaxStockThreshold,
        OnReorder = source.OnReorder
    };
}
