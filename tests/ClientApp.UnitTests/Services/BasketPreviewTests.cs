using System.Reflection;
using eShop.ClientApp.Models.Basket;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Basket;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class BasketPreviewTests
{
    [TestMethod]
    public async Task PlatformPreviewLimitsRowsButTotalsIncludeAllItems()
    {
        var (reader,customers,_,cart,basket)=Create();
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="buyer",PreferredUsername="buyer"});
        var items=new CustomerBasket();
        for(var i=1;i<=4;i++)items.AddItemToBasket(new(){ProductId=i,ProductName="商品"+i,Quantity=i,UnitPrice=10});
        basket.Result=items;
        var snapshot=await reader.ReadAsync(CancellationToken.None);
        Assert.HasCount(3,snapshot.Rows);Assert.AreEqual(4,snapshot.LineCount);
        Assert.AreEqual(10,snapshot.PhysicalCount);Assert.AreEqual(100m,snapshot.Total);
        Assert.IsNull(snapshot.ShopId);Assert.AreEqual(0,cart.Calls);
        customers.TrySetIdentity(customers.Current.Scope,eShop.ClientApp.Models.User.UserInfo.Default);
        Assert.IsFalse(reader.IsCurrent(snapshot));
        var guest=await reader.ReadAsync(CancellationToken.None);
        Assert.IsEmpty(guest.Rows);Assert.AreEqual(1,basket.Calls);
    }
    [TestMethod]
    public async Task ShopPreviewKeepsBundlesAndRejectsLateResultsAfterLeavingShop()
    {
        var (reader,customers,shops,cart,basket)=Create();
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="buyer",PreferredUsername="buyer"});
        await shops.SetShopAsync(1);
        cart.Result=new StoreCart(1,"CNY",[
            new(1,Guid.NewGuid(),"单品",10,1,99,true,false,true),
            new(0,Guid.Empty,"组合",20,2,99,true,false,true){BundleId=8,Components=[new(2,"实物",3)]}]);
        var snapshot=await reader.ReadAsync(CancellationToken.None);
        Assert.AreEqual(1,snapshot.ShopId);Assert.AreEqual(1,snapshot.Singles);
        Assert.AreEqual(2,snapshot.Bundles);Assert.AreEqual(7,snapshot.PhysicalCount);Assert.AreEqual(50m,snapshot.Total);
        Assert.AreEqual(0,basket.Calls);
        cart.Delayed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var late=reader.ReadAsync(CancellationToken.None);
        shops.ClearShop();cart.Delayed.SetResult((StoreCart)cart.Result);
        await Assert.ThrowsAsync<OperationCanceledException>(()=>late);
        Assert.IsFalse(reader.IsCurrent(snapshot));
    }
    private static (BasketPreviewReader,CustomerContext,ShopContext,Backend,Backend) Create()
    {
        var customers=new CustomerContext();
        var directory=DispatchProxy.Create<IShopWorkspaceService,Backend>();
        var shops=new ShopContext(directory,customers);
        var commerce=DispatchProxy.Create<IStoreCommerceService,Backend>();
        var basket=DispatchProxy.Create<IBasketService,Backend>();
        ((Backend)(object)basket).Result=new CustomerBasket();
        var environment=DispatchProxy.Create<IAppEnvironmentService,Backend>();
        ((Backend)(object)environment).Result=basket;
        return(new(environment,commerce,customers,shops),customers,shops,(Backend)(object)commerce,(Backend)(object)basket);
    }
    public class Backend : DispatchProxy
    {
        public object Result=null!;public int Calls;public TaskCompletionSource<StoreCart>? Delayed;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            Calls++;
            return method?.Name switch
            {
                "get_BasketService"=>Result,
                "GetBasketAsync"=>Task.FromResult((CustomerBasket)Result),
                "GetStoreCartAsync"=>Delayed?.Task??Task.FromResult((StoreCart)Result),
                "GetStoreDirectoryEntryAsync"=>Task.FromResult(new ShopDirectoryEntry((int)args![0]!,"本店","","",false)),
                _=>throw new NotSupportedException(method?.Name)
            };
        }
    }
}
