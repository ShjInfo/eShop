using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Feedback;

namespace eShop.ClientApp.ViewModels;

public partial class CatalogViewModel
{
    [RelayCommand]
    private Task ViewCatalogDetailsAsync(CatalogItem item)
    {
        if (item is null || item.ShopId > 0 && _shopContext?.CurrentShopId != item.ShopId)
            return Task.CompletedTask;
        var customer = _customers.Current.Scope;
        var shop = _shopContext?.CurrentShopId;
        return NavigationService.NavigateToAsync("ViewCatalogItem", new Dictionary<string, object>
        {
            ["CatalogItem"] = item, ["shopId"] = item.ShopId,
            ["DismissAction"] = (Func<Task>)(async () =>
            {
                await NavigationService.PopAsync();
                // A stale detail must never restore a shop after switching account or scope.
                if (item.ShopId > 0 && _customers.IsCurrent(customer) && _shopContext?.CurrentShopId == shop)
                    await NavigationService.NavigateToAsync("//Main/Catalog", new Dictionary<string, object> { ["shopId"] = item.ShopId });
            }),
            ["CanExitShop"] = (Func<bool>)(() => _customers.IsCurrent(customer) && _shopContext?.CurrentShopId == shop),
            ["ExitShopAction"] = (Func<Task>)(async () =>
            {
                await NavigationService.PopAsync();
                if (!_customers.IsCurrent(customer) || _shopContext?.CurrentShopId != shop) return;
                await ReturnToPlatformAsync();
                await NavigationService.NavigateToAsync("//Main/Catalog");
            }),
            ["ShopHeader"] = new CatalogDetailHeader(item.ShopId,
                item.ShopId > 0 ? _shopContext.CurrentShop.Name : PlatformName,
                item.ShopId > 0 ? StorefrontLogo : ImageSource.FromFile(ShopLogo),
                item.ShopId > 0 ? StorefrontAccent : Colors.Transparent),
            ["ReadShopCartCount"] = (Func<int>)(() => _customers.IsCurrent(customer) && _shopContext?.CurrentShopId == shop
                ? _customers.GetBasketCount(item.ShopId) : 0),
            ["CanEditShopCart"] = (Func<bool>)(() => item.ShopId > 0 && customer.IsAuthenticated &&
                _customers.IsCurrent(customer) && _shopContext?.CurrentShopId == shop),
            ["ShopCartAction"] = (Func<Task>)(async () =>
            {
                if (item.ShopId <= 0 || !customer.IsAuthenticated || !_customers.IsCurrent(customer) || _shopContext?.CurrentShopId != shop)
                    return;
                // Dismiss the detail modal before showing the editable, explicitly scoped cart.
                await NavigationService.PopAsync();
                if (!_customers.IsCurrent(customer) || _shopContext?.CurrentShopId != shop) return;
                await NavigationService.NavigateToAsync("StoreCheckout", new Dictionary<string, object>
                { ["shopId"] = item.ShopId, ["lockShop"] = true });
            }),
            ["AddAction"] = (Func<Task>)(async () =>
            {
                if (!_customers.IsCurrent(customer) || _shopContext?.CurrentShopId != shop)
                {
                    _feedbackService.Publish(FeedbackLevel.Info, "商品详情", "客户或店铺已变化，请返回列表重新打开商品。");
                    return;
                }
                // Reuse login, variant selection, bundle identity and server cart pricing from the list.
                await AddCatalogToCartAsync(item);
            })
        });
    }
}
