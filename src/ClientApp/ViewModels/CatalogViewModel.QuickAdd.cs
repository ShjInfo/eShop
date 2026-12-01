using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Catalog;
using eShop.ClientApp.Services.Feedback;

namespace eShop.ClientApp.ViewModels;

public partial class CatalogViewModel
{
    [RelayCommand]
    private async Task AddCatalogToCartAsync(CatalogItem item)
    {
        await TryAddCatalogToCartAsync(item);
    }

    private async Task<bool> TryAddCatalogToCartAsync(CatalogItem item)
    {
        if (item is null) return false;
        var scope = _customers.Current.Scope;
        try
        {
            if (_sharedCustomers && !scope.IsAuthenticated)
            {
                _feedbackService.Publish(FeedbackLevel.Info, "加入购物车", "请先登录后再加入购物车。");
                await NavigationService.NavigateToAsync("//Login");
                return false;
            }
            if (item.ShopId > 0 && _shopContext is not null && _shopContext.CurrentShopId != item.ShopId)
                await _shopContext.SetShopAsync(item.ShopId);
            var selectedShop = _shopContext?.CurrentShopId;
            bool IsCurrent() => _customers.IsCurrent(scope) && _shopContext?.CurrentShopId == selectedShop;
            if (!IsCurrent()) return false;
            if (selectedShop is not null && item.ShopId != selectedShop)
                throw new InvalidOperationException("商品所属店铺已变化，请重新选择商品。");
            if (item.Bundle is null && item.Variants?.Values is { Length: > 0 })
            {
                await ViewCatalogItemAsync(item);
                return false;
            }
            var count = await CatalogQuickAddService.AddAsync(item, _appEnvironmentService.BasketService, _storeCommerce, IsCurrent);
            if (!IsCurrent()) return false;
            _customers.TrySetBasketCount(scope, item.ShopId > 0 ? item.ShopId : null, count);
            BadgeCount = count;
            _feedbackService.Publish(FeedbackLevel.Success, "加入购物车", item.Bundle is null
                ? $"「{item.Name}」已加入一件。" : $"「{item.Bundle.Name}」整套商品已加入一组。");
            return true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (_customers.IsCurrent(scope)) _feedbackService.PublishException(error, "加购失败", "未能加入购物车，请重试。");
        }
        return false;
    }
}
