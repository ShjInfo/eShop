using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class ProductManagementViewModel : ViewModelBase
{
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly IDialogService _dialogService;
    private readonly ObservableCollectionEx<CatalogItem> _products = new();
    private IReadOnlyList<CatalogItem> _allProducts = Array.Empty<CatalogItem>();

    [ObservableProperty] private string _searchText = string.Empty;

    public ProductManagementViewModel(
        IAppEnvironmentService appEnvironmentService,
        IDialogService dialogService,
        INavigationService navigationService)
        : base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
        _dialogService = dialogService;
    }

    public IReadOnlyList<CatalogItem> Products => _products;

    public override Task InitializeAsync() => RefreshAsync();

    partial void OnSearchTextChanged(string value) => ApplySearch();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await IsBusyFor(async () =>
        {
            _allProducts = (await _appEnvironmentService.CatalogService.GetCatalogAsync(includeUnpublished: true)).ToArray();
            ApplySearch();
        });
    }

    [RelayCommand]
    private void Search() => ApplySearch();

    [RelayCommand]
    private Task AddAsync() => NavigationService.NavigateToAsync("ProductEditor");

    [RelayCommand]
    private Task EditAsync(CatalogItem item)
    {
        if (item is null)
        {
            return Task.CompletedTask;
        }

        return NavigationService.NavigateToAsync(
            "ProductEditor",
            new Dictionary<string, object> { ["CatalogItem"] = item });
    }

    [RelayCommand]
    private async Task DeleteAsync(CatalogItem item)
    {
        if (item is null || IsBusy)
        {
            return;
        }

        var confirmed = await _dialogService.ShowConfirmationAsync(
            $"确定删除“{item.Name}”吗？此操作无法撤销。",
            "删除商品",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        try
        {
            await IsBusyFor(async () =>
            {
                await _appEnvironmentService.CatalogService.DeleteCatalogItemAsync(item.Id);
                _allProducts = _allProducts.Where(product => product.Id != item.Id).ToArray();
                ApplySearch();
            });
        }
        catch (Exception exception)
        {
            await _dialogService.ShowAlertAsync(exception.Message, "删除失败", "确定");
        }
    }

    private void ApplySearch()
    {
        var query = SearchText?.Trim();
        var filtered = string.IsNullOrWhiteSpace(query)
            ? _allProducts
            : _allProducts.Where(item =>
                item.Id.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (item.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                .ToArray();
        _products.ReloadData(filtered);
    }
}
