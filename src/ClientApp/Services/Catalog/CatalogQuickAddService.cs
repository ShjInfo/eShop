using eShop.ClientApp.Models.Basket;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Basket;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Services.Catalog;

public static class CatalogQuickAddService
{
    public static async Task<int> AddAsync(CatalogItem item, IBasketService basketService,
        IStoreCommerceService commerce, Func<bool> isCurrent, CancellationToken ct = default)
    {
        void CheckScope()
        {
            ct.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new OperationCanceledException("客户或店铺已切换，请重新加购。");
        }
        CheckScope();
        if (!item.IsAvailable) throw new InvalidOperationException("该商品当前不可购买。");
        if (item.Bundle is null && item.Variants?.Values is { Length: > 0 })
            throw new InvalidOperationException("请先选择商品规格。");
        if (item.ShopId > 0)
        {
            if (commerce is null) throw new InvalidOperationException("店铺购物车服务未配置。");
            var cart = await commerce.GetStoreCartAsync(item.ShopId, ct);
            CheckScope();
            StoreCartChange change;
            if (item.Bundle is { } bundle)
            {
                var latest = (await commerce.GetStoreBundleOptionsAsync(item.ShopId, ct)).SingleOrDefault(row => row.Id == bundle.Id);
                CheckScope();
                if (latest?.CanPurchase != true || latest.Components.Length == 0)
                    throw new InvalidOperationException("该组合当前不可购买，请刷新后重试。");
                var quantity = checked((cart.Items.FirstOrDefault(row => row.BundleId == bundle.Id)?.Quantity ?? 0) + 1);
                change = new(0, quantity, cart.Revision) { BundleId = bundle.Id };
            }
            else
            {
                var line = cart.Items.FirstOrDefault(row => row.ProductId == item.Id && row.BundleId is null && row.AttributeValueIds.Length == 0);
                change = new(item.Id, checked((line?.Quantity ?? 0) + 1), cart.Revision);
            }
            CheckScope();
            // One server-side change preserves the full bundle, its price, stock checks and revision.
            var updated = await commerce.ChangeStoreCartAsync(item.ShopId, change, ct);
            return updated.Items.Sum(row => row.Quantity);
        }
        if (item.Bundle is not null) throw new InvalidOperationException("组合商品需进入所属店铺购买。");
        var basket = await basketService.GetBasketAsync() ?? throw new InvalidOperationException("暂时无法读取购物车。");
        CheckScope();
        var copy = new CustomerBasket { BuyerId = basket.BuyerId };
        foreach (var row in basket.Items)
            copy.AddItemToBasket(new BasketItem { Id = row.Id, ProductId = row.ProductId, ProductKey = row.ProductKey,
                ShopKey = row.ShopKey, ShopId = row.ShopId, ProductName = row.ProductName, PictureUrl = row.PictureUrl,
                UnitPrice = row.UnitPrice, OldUnitPrice = row.OldUnitPrice, Quantity = row.Quantity });
        copy.AddItemToBasket(new BasketItem { ProductId = item.Id, ProductKey = item.ProductKey,
            ShopKey = item.ShopKey, ShopId = item.ShopId, ProductName = item.Name,
            PictureUrl = item.PictureUri, UnitPrice = item.Price, Quantity = 1 });
        CheckScope();
        return (await basketService.UpdateBasketAsync(copy)).ItemCount;
    }
}
