#nullable enable
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Services.Basket;

public sealed record CustomerCartSnapshot(CustomerContext.Scope Customer,IReadOnlyList<StoreCartGroup> Groups)
{
    public int? ShopId{get;init;}
    public bool HasErrors=>Groups.Any(group=>group.Error is not null);
    public int Quantity=>Groups.Sum(group=>group.Quantity);
}

public sealed class CustomerCartReader(IStoreCommerceService commerce,CustomerContext customers,eShop.ClientApp.Services.Settings.ISettingsService? settings=null)
{
    public string ImageUrl(StoreCartGroup group,StoreCartLine line)
    {
        var product=line.ProductId>0?line.ProductId:line.Components.FirstOrDefault()?.ProductId??0;
        var gateway=settings?.GatewayCatalogEndpointBase;
        return product>0&&!string.IsNullOrWhiteSpace(gateway)?$"{gateway.TrimEnd('/')}/platform-admin-api/api/shops/{group.ShopId}/local-discovery/image/{product}":line.PictureUrl??"noimage.png";
    }
    public bool IsCurrent(CustomerCartSnapshot snapshot)=>customers.IsCurrent(snapshot.Customer);
    public async Task<CustomerCartSnapshot> ReadAsync(CancellationToken ct,int? shopId=null)
    {
        var scope=customers.Current.Scope;
        if(!scope.IsAuthenticated)return new(scope,[]){ShopId=shopId};
        var stores=(await commerce.GetCheckoutStoresAsync(ct)).Where(shop=>shopId is null||shop.Id==shopId).DistinctBy(shop=>shop.Id).ToArray();
        if(shopId.HasValue&&stores.Length==0)throw new InvalidOperationException("本店购物车暂不可访问，请返回我的页面重试。");
        var active=commerce is IShopWorkspaceService directory
            ?(await directory.GetStoreDirectoryAsync(false,ct)).Where(shop=>!shop.HistoryOnly).Select(shop=>shop.Id).ToHashSet()
            :stores.Where(shop=>!shop.HistoryOnly).Select(shop=>shop.Id).ToHashSet();
        Check(scope,ct);
        using var gate=new SemaphoreSlim(4);
        var results=await Task.WhenAll(stores.DistinctBy(shop=>shop.Id).Select(async shop=>
        {
            await gate.WaitAsync(ct);
            try
            {
                Check(scope,ct);
                var cart=await commerce.GetStoreCartAsync(shop.Id,ct);
                Check(scope,ct);
                return cart.Items.Count==0?null:new StoreCartGroup(shop.Id,shop.Name,cart,HistoryOnly:shop.HistoryOnly||!active.Contains(shop.Id));
            }
            catch(HttpRequestException error)when(error.StatusCode!=System.Net.HttpStatusCode.Unauthorized)
            {return new StoreCartGroup(shop.Id,shop.Name,null,"暂时无法读取本店购物车，请刷新重试。",shop.HistoryOnly||!active.Contains(shop.Id));}
            catch(InvalidOperationException)
            {return new StoreCartGroup(shop.Id,shop.Name,null,"本店购物车暂不可用，请稍后重试。",shop.HistoryOnly||!active.Contains(shop.Id));}
            finally{gate.Release();}
        }));
        Check(scope,ct);
        var groups=results.OfType<StoreCartGroup>().OrderBy(group=>group.ShopId).ToArray();
        var counts=stores.ToDictionary(shop=>shop.Id,_=>0);
        foreach(var group in groups.Where(group=>group.Cart is not null))counts[group.ShopId]=group.Quantity;
        foreach(var group in groups.Where(group=>group.Error is not null))counts.Remove(group.ShopId);
        customers.TryReplaceShopBasketCounts(scope,counts,shopId is null&&!groups.Any(group=>group.Error is not null));
        return new(scope,groups){ShopId=shopId};
    }

    public async Task ChangeAsync(CustomerCartSnapshot snapshot,StoreCartGroup group,StoreCartLine line,int quantity,CancellationToken ct)
    {
        Check(snapshot.Customer,ct);
        if(!snapshot.Customer.IsAuthenticated||!snapshot.Groups.Contains(group)||group.HistoryOnly||group.Cart is null||!group.Cart.Items.Contains(line))
            throw new InvalidOperationException("购物车归属已变化，请刷新后重试。");
        if(quantity is <0 or >999)throw new InvalidOperationException("数量须为 0 至 999。");
        var updated=await commerce.ChangeStoreCartAsync(group.ShopId,new(line.ProductId,quantity,group.Cart.Revision)
        {BundleId=line.BundleId,AttributeValueIds=line.AttributeValueIds},ct);
        Check(snapshot.Customer,ct);
        customers.TrySetBasketCount(snapshot.Customer,group.ShopId,updated.Items.Sum(item=>item.Quantity));
    }

    private void Check(CustomerContext.Scope scope,CancellationToken ct)
    {ct.ThrowIfCancellationRequested();if(!customers.IsCurrent(scope))throw new OperationCanceledException("账号已变化，请重新打开购物车。");}
}
