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
