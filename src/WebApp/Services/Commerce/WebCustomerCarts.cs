using eShop.StoreCommerce;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.Services.Commerce;

public sealed class WebCustomerCarts(WebStoreClient store,WebStoreContext context,IHttpContextAccessor accessor,WebWorkspaceContext workspace)
{
    private readonly Dictionary<int,Task<IReadOnlyList<StoreCartGroup>>> readings=[];
    public Task<IReadOnlyList<StoreCartGroup>> ReadAsync(int? shopId=null)
    {
        var key=shopId??0;
        if(!readings.TryGetValue(key,out var reading))readings[key]=reading=ReadCoreAsync(shopId);
        return reading;
    }
    private async Task<IReadOnlyList<StoreCartGroup>> ReadCoreAsync(int? shopId)
    {
        var account=context.Account();var ct=accessor.HttpContext!.RequestAborted;
        var shops=(await store.HistoryShopsAsync()).Where(shop=>shopId is null||shop.Id==shopId).DistinctBy(shop=>shop.Id).ToArray();
        if(shopId.HasValue&&shops.Length==0)throw new WebWorkspaceException(System.Net.HttpStatusCode.NotFound,"本店购物车暂不可访问。");
        var state=await workspace.GetAsync();
        if(state.BrowseError is {} error)throw new WebWorkspaceException(System.Net.HttpStatusCode.ServiceUnavailable,error);
        var active=state.BrowseShops.Where(shop=>!shop.HistoryOnly).Select(shop=>shop.Id).ToHashSet();
        using var gate=new SemaphoreSlim(4);
        var groups=await Task.WhenAll(shops.Select(async shop=>
        {
            await gate.WaitAsync(ct);
            try
            {
                var cart=await store.CartAsync(shop.Id);
                return cart.Items.Count==0?null:new StoreCartGroup(shop.Id,shop.Name,cart,HistoryOnly:shop.HistoryOnly||!active.Contains(shop.Id));
            }
            catch(WebWorkspaceException error)when(error.Status!=System.Net.HttpStatusCode.Unauthorized)
            {return new StoreCartGroup(shop.Id,shop.Name,null,"暂时无法读取本店购物车，请刷新重试。",shop.HistoryOnly||!active.Contains(shop.Id));}
            catch(HttpRequestException error)when(error.StatusCode!=System.Net.HttpStatusCode.Unauthorized)
            {return new StoreCartGroup(shop.Id,shop.Name,null,"暂时无法读取本店购物车，请刷新重试。",shop.HistoryOnly||!active.Contains(shop.Id));}
            finally{gate.Release();}
        }));
        if(context.Account().Subject!=account.Subject)throw new WebWorkspaceException(System.Net.HttpStatusCode.Conflict,"账号已变化，请重新加载购物车。");
        return groups.OfType<StoreCartGroup>().OrderBy(group=>group.ShopId).ToArray();
    }
}
