using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Feedback;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class CatalogViewModel
{
    private bool _openingPreview;

    [RelayCommand]
    private async Task PreviewCatalogItemAsync(CatalogItem item)
    {
        if (item is null || _openingPreview) return;
        if (item.ShopId <= 0)
        {
            _feedbackService.Publish(Services.Feedback.FeedbackLevel.Info, "商品详情", "商品缺少有效的所属店铺，暂不可浏览。");
            return;
        }
        if(item.ShopId>0&&_shopContext?.CurrentShopId==item.ShopId)
        {
            _openingPreview=true;
            try { await NavigateCatalogDetailsAsync(item,"ShopCatalogItem"); }
            finally { _openingPreview=false; }
            return;
        }
        _openingPreview = true;
        var customer = _customers.Current.Scope;
        var originShop = _shopContext?.CurrentShopId;
        bool IsOriginCurrent() => _customers.IsCurrent(customer) && _shopContext?.CurrentShopId == originShop;
        try
        {
            if (item.IsPublicMallSummary)
            {
                var page = await _shopDirectory.GetStoreProductsAsync(item.ShopId, false, 0, null, CancellationToken.None,
                    null, null, null, null, item.Id);
                var product = page.Data.SingleOrDefault(row => row.Id == item.Id && row.Published)
                    ?? throw new InvalidOperationException("商品已下架或暂不可访问。");
                if (!IsOriginCurrent()) return;
                item = new CatalogItem
                {
                    Id = product.Id, ShopId = item.ShopId, ProductKey = product.ProductKey,
                    Name = product.Name, Description = product.Description, Price = product.Price, Variants = product.Variants,
                    AvailableStock = product.AvailableStock, Tags = product.Tags, PictureUri = item.PictureUri,
                    CatalogBrandId = product.CatalogBrandId, CatalogTypeId = product.CatalogTypeId
                };
            }
            if (!IsOriginCurrent()) return;
            var directory = _shopDirectory ?? throw new InvalidOperationException("店铺目录服务未配置。");
            var publicShop = await directory.GetPublicStoreDirectoryEntryAsync(item.ShopId, CancellationToken.None)
                ?? throw new InvalidOperationException("本店当前不可访问。");
            if (!IsOriginCurrent()) return;
            var entering = false;
            async Task<bool> AddFromDetailsAsync(Guid[] ids)
            {
                bool Current() => customer.IsAuthenticated && IsOriginCurrent();
                if (!Current() || _storeCommerce is null) return false;
                using var cancel = new CancellationTokenSource();
                void Changed() { if (!Current()) cancel.Cancel(); }
                _customers.Changed += Changed;
                try
                {
                    int count;
                    if (item.Bundle is not null || item.Variants?.Values is not { Length: > 0 })
                        count = await Services.Catalog.CatalogQuickAddService.AddAsync(item, _appEnvironmentService.BasketService, _storeCommerce, Current, cancel.Token);
                    else
                    {
                        var cart = await _storeCommerce.GetStoreCartAsync(item.ShopId, cancel.Token);
                        if (!Current()) return false;
                        var selected = ids.Order().ToArray();
                        var line = cart.Items.FirstOrDefault(row => row.BundleId is null && row.ProductId == item.Id && row.AttributeValueIds.Order().SequenceEqual(selected));
                        var updated = await _storeCommerce.ChangeStoreCartAsync(item.ShopId,
                            new(item.Id, checked((line?.Quantity ?? 0) + 1), cart.Revision) { AttributeValueIds = selected }, cancel.Token);
                        count = updated.Items.Sum(row => row.Quantity);
                    }
                    if (!Current()) return false;
                    _customers.TrySetBasketCount(customer, item.ShopId, count);
                    _feedbackService.Publish(FeedbackLevel.Success, "加入购物车", "已加入商品所属店铺的购物车。");
                    return true;
                }
                catch (OperationCanceledException) { return false; }
                catch (Exception error)
                { if (Current()) _feedbackService.PublishException(error, "加购失败", "未能加入购物车，请重试。"); return false; }
                finally { _customers.Changed -= Changed; }
            }
            await NavigationService.NavigateToAsync("ViewCatalogItem", new Dictionary<string, object>
            {
                ["CatalogItem"] = item, ["shopId"] = item.ShopId,
                ["ShopHeader"] = new CatalogDetailHeader(item.ShopId, publicShop.Name, null, Color.FromArgb("#155E63")),
                ["IsPreview"] = true,
                ["TryAddAction"] = (Func<Task<bool>>)(() => AddFromDetailsAsync([])),
                ["TryAddSelectionAction"] = (Func<Guid[], Task<bool>>)AddFromDetailsAsync,
                ["CanEnterShop"] = (Func<bool>)(() => _shopContext is not null && IsOriginCurrent() && !entering),
                ["EnterShopAction"] = (Func<Task>)(async () =>
                {
                    if (_shopContext is null || !IsOriginCurrent() || entering) return;
                    entering = true;
                    try
                    {
                        _browsingShopId = item.ShopId;
                        await _shopContext.SetShopAsync(item.ShopId);
                        await _shopReload;
                        if (!_customers.IsCurrent(customer) || _shopContext.CurrentShopId != item.ShopId) return;
                        await NavigationService.PopAsync();
                        var query = new Dictionary<string, object> { ["shopId"] = item.ShopId, ["browseShop"] = true };
                        if (item.Bundle is null) query["productId"] = item.Id;
                        await NavigationService.NavigateToAsync("//Main/Catalog", query);
                    }
                    catch (Exception error) when (error is HttpRequestException or InvalidOperationException or ShopOperationsRequestException)
                    { _feedbackService.PublishException(error, "进店", "暂时无法进入店铺，请重试。"); }
                    finally { entering = false; }
                })
            });
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or ShopOperationsRequestException)
        {
            _feedbackService.PublishException(error, "商品预览", "暂时无法打开商品详情，请重试。");
        }
        finally { _openingPreview = false; }
    }

    [RelayCommand]
    private Task ViewCatalogDetailsAsync(CatalogItem item) => NavigateCatalogDetailsAsync(item, "ViewCatalogItem");

    private Task NavigateCatalogDetailsAsync(CatalogItem item, string route, CatalogDetailSelection selection = null)
    {
        if (item is null || item.ShopId <= 0 || _shopContext?.CurrentShopId != item.ShopId)
            return Task.CompletedTask;
        var customer = _customers.Current.Scope;
        var shop = _shopContext?.CurrentShopId;
        return NavigationService.NavigateToAsync(route, new Dictionary<string, object>
        {
            ["CatalogItem"] = item, ["shopId"] = item.ShopId,
            ["DismissAction"] = (Func<Task>)(() => NavigationService.PopAsync()),
            ["DetailSelection"] = selection ?? new CatalogDetailSelection(),
            ["CanExitShop"] = (Func<bool>)(() => _customers.IsCurrent(customer) && _shopContext?.CurrentShopId == shop),
            ["ExitShopAction"] = (Func<Task>)(async () =>
            {
                await NavigationService.PopAsync();
                if (!_customers.IsCurrent(customer) || _shopContext?.CurrentShopId != shop) return;
                await ReturnToPlatformAsync();
                await NavigationService.NavigateToAsync("//Main/Catalog");
            }),
            ["TryAddSelectionAction"] = (Func<Guid[], Task<bool>>)(async ids =>
            {
                bool Current() => item.ShopId > 0 && customer.IsAuthenticated && _customers.IsCurrent(customer)
                    && _shopContext?.CurrentShopId == shop;
                if (!Current() || _storeCommerce is null) return false;
                using var cancel = new CancellationTokenSource();
                void Changed() { if (!Current()) cancel.Cancel(); }
                _customers.Changed += Changed;
                try
                {
                    var cart = await _storeCommerce.GetStoreCartAsync(item.ShopId, cancel.Token);
                    if (!Current()) return false;
                    var selected = ids.Order().ToArray();
                    var line = cart.Items.FirstOrDefault(row => row.ProductId == item.Id && row.BundleId is null && row.AttributeValueIds.Order().SequenceEqual(selected));
                    var updated = await _storeCommerce.ChangeStoreCartAsync(item.ShopId,
                        new(item.Id, checked((line?.Quantity ?? 0) + 1), cart.Revision) { AttributeValueIds = selected }, cancel.Token);
                    if (Current()) _customers.TrySetBasketCount(customer, item.ShopId, updated.Items.Sum(row => row.Quantity));
                    return Current();
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { if (Current()) _feedbackService.PublishException(error, "加购失败", "未能加入所选规格，请重试。"); }
                finally { _customers.Changed -= Changed; }
                return false;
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
                await Services.Basket.CustomerCartNavigation.OpenAsync(NavigationService);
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
            }),
            ["TryAddAction"]=(Func<Task<bool>>)(async()=>
                _customers.IsCurrent(customer)&&_shopContext?.CurrentShopId==shop&&await TryAddCatalogToCartAsync(item))
        });
    }
}
