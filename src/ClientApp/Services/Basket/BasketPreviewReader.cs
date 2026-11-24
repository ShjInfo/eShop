using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Services.Basket;

public sealed record BasketPreviewRow(string Name,string Picture,int Quantity,bool IsBundle,decimal Amount);
public sealed record BasketPreviewSnapshot(CustomerContext.Scope Customer,int? ShopId,string Title,
    string Currency,IReadOnlyList<BasketPreviewRow> Rows,int LineCount,int Singles,int Bundles,int PhysicalCount,decimal Total);

// A read-only, bounded summary. Never publishes results into a different customer's or shop's context.
public sealed class BasketPreviewReader(IAppEnvironmentService environment,IStoreCommerceService commerce,
    CustomerContext customers,IShopContext shops)
{
    public bool IsCurrent(BasketPreviewSnapshot snapshot)=>customers.IsCurrent(snapshot.Customer)&&shops.CurrentShopId==snapshot.ShopId;
    public async Task<BasketPreviewSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var customer=customers.Current.Scope;
        var shop=shops.CurrentShop;
        var rows=new List<BasketPreviewRow>();
        var currency="CNY";var singles=0;var bundles=0;var physical=0;decimal total=0;
        if(customer.IsAuthenticated)
        {
            if(shop is not null)
            {
                var cart=await commerce.GetStoreCartAsync(shop.Id,cancellationToken);
                currency=cart.CurrencyCode;total=cart.Total;
                foreach(var line in cart.Items)
                {
                    var bundle=line.BundleId.HasValue;
                    if(bundle)bundles+=line.Quantity;else singles+=line.Quantity;
                    physical+=line.Quantity*(bundle?line.Components.Sum(item=>item.Quantity):1);
                    rows.Add(new(line.Name,line.PictureUrl??"noimage.png",line.Quantity,bundle,line.Total));
                }
            }
            else
            {
                var cart=await environment.BasketService.GetBasketAsync().WaitAsync(cancellationToken);
                foreach(var line in cart?.Items??[])
                {
                    singles+=line.Quantity;physical+=line.Quantity;total+=line.Total;
                    rows.Add(new(line.ProductName,line.PictureUrl??"noimage.png",line.Quantity,false,line.Total));
                }
            }
        }
        var snapshot=new BasketPreviewSnapshot(customer,shop?.Id,shop is null?"购物车":shop.Name+" · 购物车",
            currency,rows.Take(3).ToArray(),rows.Count,singles,bundles,physical,total);
        cancellationToken.ThrowIfCancellationRequested();
        if(!IsCurrent(snapshot))throw new OperationCanceledException("购物车上下文已切换。");
        return snapshot;
    }
}
