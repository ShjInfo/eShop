using System.Collections.ObjectModel;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class ShopManagementViewModel : ViewModelBase
{
    private readonly IShopService _shopService;
    private readonly IDialogService _dialogService;

    [ObservableProperty] private string _shopName = string.Empty;
    [ObservableProperty] private string _shopDatabase = string.Empty;
    [ObservableProperty] private string _connectionStatus = "未连接";
    [ObservableProperty] private ShopCategoryOption _selectedShopCategory;
    public ObservableCollection<ShopCategoryOption> ShopCategories { get; } = new();

    public ShopManagementViewModel(
        IShopService shopService,
        IDialogService dialogService,
        INavigationService navigationService) : base(navigationService)
    {
        _shopService = shopService;
        _dialogService = dialogService;
    }

    public override async Task InitializeAsync()
    {
        try
        {
            var shop = await _shopService.GetDirectShopAsync();
            ShopName = shop.Name;
            ShopDatabase = $"分店 #{shop.GlobalShopId} · {shop.DefaultCurrencyCode}";
            ConnectionStatus = "已连接";
            ShopCategories.Clear();
            foreach (var category in await _shopService.GetShopCategoriesAsync()) ShopCategories.Add(category);
            SelectedShopCategory = ShopCategories.FirstOrDefault(x => x.Id == shop.ShopCategoryId);
        }
        catch (Exception exception)
        {
            ConnectionStatus = "未连接";
            await _dialogService.ShowAlertAsync(exception.Message, "无法连接分店", "确定");
        }
    }

    [RelayCommand]
    private async Task SaveShopAsync()
    {
        await _shopService.UpdateCurrentShopAsync(ShopName, SelectedShopCategory?.Id);
        ConnectionStatus = "已保存";
    }

    [RelayCommand]
    private Task ManageProductsAsync() => NavigationService.NavigateToAsync("ProductManagement");
    [RelayCommand] private Task ManageCategoriesAsync() => ShowComingSoonAsync("商品分类");
    [RelayCommand] private Task ManageOrdersAsync() => NavigationService.NavigateToAsync("ShopOperationsWorkspace?section=shop-orders&direct=true");
    [RelayCommand] private Task ManagePaymentsAsync() => ShowComingSoonAsync("支付分配");
    [RelayCommand] private Task ManageRefundsAsync() => NavigationService.NavigateToAsync("ShopOperationsWorkspace?section=shop-returns&direct=true");
    [RelayCommand] private Task ManageShipmentsAsync() => ManageOrdersAsync();
    [RelayCommand] private Task ManageInventoryAsync() => NavigationService.NavigateToAsync("ShopOperationsWorkspace?section=shop-finance-inventory&direct=true");
    [RelayCommand] private Task ManageDiscountsAsync() => ShowComingSoonAsync("折扣设置");
    [RelayCommand] private Task ManageGiftCardsAsync() => ShowComingSoonAsync("礼品券");
    [RelayCommand] private Task ManageRewardsAsync() => ShowComingSoonAsync("积分规则");
    [RelayCommand] private Task ManageTierPricesAsync() => ShowComingSoonAsync("梯级价格");
    private Task ShowComingSoonAsync(string name) => _dialogService.ShowAlertAsync($"{name}管理页面正在接入。", "店铺管理", "确定");
}
