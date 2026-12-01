using System.Net;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.Services.Commerce;

public sealed class WebStoreContext(WebWorkspaceContext workspace, IHttpContextAccessor accessor,WebStoreClient store)
{
    public WebStoreScope Account()
    {
        var http = accessor.HttpContext!;
        if (http.User.Identity?.IsAuthenticated != true || http.Items[WebSessionEvents.AccountKey] is not WebAccount account)
            throw new WebWorkspaceException(HttpStatusCode.Unauthorized, "请先登录。");
        return new(account.Subject, 0, "个人资料");
    }
    public async Task<WebStoreScope> RequireAsync(int? expectedShop = null, bool allowHistory = false)
    {
        var account = Account();
        var state = await workspace.GetAsync();
        if (state.BrowseError is { } error) throw new WebWorkspaceException(HttpStatusCode.ServiceUnavailable, error);
        if (state.BrowseShop is not { } shop) throw new WebWorkspaceException(HttpStatusCode.Conflict, "请先选择要消费的店铺。");
        if (expectedShop.HasValue && expectedShop != shop.Id)
            throw new WebWorkspaceException(HttpStatusCode.Conflict, "浏览店铺已切换，请从当前店铺重新打开商品或订单。");
        if (shop.HistoryOnly && !allowHistory)
            throw new WebWorkspaceException(HttpStatusCode.Conflict, "本店当前仅支持查看历史订单，请切换其他店铺购物。");
        return account with { ShopId = shop.Id, ShopName = shop.Name, Active = !shop.HistoryOnly };
    }
    public async Task<WebStoreScope> ForProductAsync(int shopId)
    {
        var account = Account();
        var state = await workspace.GetAsync();
        if (state.BrowseError is { } error) throw new WebWorkspaceException(HttpStatusCode.ServiceUnavailable, error);
        var shop = state.FindAllowed(ShopContextKind.Browse, shopId);
        if (shop is null || shop.HistoryOnly) throw new WebWorkspaceException(HttpStatusCode.Conflict, "商品所属店铺当前不可购买。");
        return account with { ShopId = shop.Id, ShopName = shop.Name, Active = true };
    }
    public async Task<WebStoreScope> ForOrderAsync(int shopId)
    {
        var account=Account();
        var shop=(await store.HistoryShopsAsync()).FirstOrDefault(shop=>shop.Id==shopId)
            ?? throw new WebWorkspaceException(HttpStatusCode.NotFound,"订单所属店铺不可访问。");
        return account with{ShopId=shop.Id,ShopName=shop.Name,Active=!shop.HistoryOnly};
    }
}
