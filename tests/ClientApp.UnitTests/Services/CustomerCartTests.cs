using System.Net;
using System.Reflection;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Basket;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class CustomerCartTests
{
    [TestMethod]
    public async Task DifferentShopsWithSameProductIdRemainSeparateAndPreserveCurrencyAndBundles()
    {
        var (reader,customers,backend)=Create();
        backend.Carts[13]=new(7,"USD",[new(0,Guid.Empty,"套装",5,2,20,true,false,true){BundleId=8,Components=[new(1,"件",3)]}]);
        var result=await reader.ReadAsync(CancellationToken.None);
        Assert.HasCount(2,result.Groups);Assert.AreEqual("CNY",result.Groups[0].Cart!.CurrencyCode);Assert.AreEqual("USD",result.Groups[1].Cart!.CurrencyCode);
        Assert.AreEqual(8L,result.Groups[1].Cart!.Items.Single().BundleId);Assert.AreEqual(3,customers.GetBasketCount(null));
        var group=result.Groups[1];await reader.ChangeAsync(result,group,group.Cart!.Items.Single(),3,CancellationToken.None);
        var write=backend.Writes.Single();Assert.AreEqual(13,write.Shop);Assert.AreEqual(8L,write.Change.BundleId);Assert.AreEqual(7L,write.Change.ExpectedRevision);
        Assert.AreEqual(1,backend.Carts[12].Items.Single().Quantity);
    }
    [TestMethod]
    public async Task EditingOneGroupKeepsItsVariantAndRevisionAndNeverWritesTheOtherShop()
    {
        var (reader,_,backend)=Create();var selected=Guid.NewGuid();
        backend.Carts[13]=new(9,"CNY",[backend.Carts[13].Items.Single() with{AttributeValueIds=[selected]}]);
        var result=await reader.ReadAsync(CancellationToken.None);var group=result.Groups.Single(group=>group.ShopId==13);
        await reader.ChangeAsync(result,group,group.Cart!.Items.Single(),4,CancellationToken.None);
        var write=backend.Writes.Single();Assert.AreEqual(13,write.Shop);Assert.AreEqual(9L,write.Change.ExpectedRevision);
        CollectionAssert.AreEqual(new[]{selected},write.Change.AttributeValueIds);Assert.AreEqual(1,backend.Carts[12].Items.Single().Quantity);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>reader.ChangeAsync(result,result.Groups[0],group.Cart.Items.Single(),0,CancellationToken.None));
        Assert.HasCount(1,backend.Writes);
    }
    [TestMethod]
    public async Task GuestDoesNotReadPrivateCartsAndOldAccountCannotChangeOrPublish()
    {
        var (reader,customers,backend)=Create();var snapshot=await reader.ReadAsync(CancellationToken.None);
        customers.Clear();Assert.AreEqual(0,customers.GetBasketCount(null));
        await Assert.ThrowsAsync<OperationCanceledException>(()=>reader.ChangeAsync(snapshot,snapshot.Groups[0],snapshot.Groups[0].Cart!.Items[0],2,CancellationToken.None));
        var calls=backend.Reads;Assert.HasCount(0,(await reader.ReadAsync(CancellationToken.None)).Groups);Assert.AreEqual(calls,backend.Reads);Assert.HasCount(0,backend.Writes);
    }
    [TestMethod]
    public async Task UnavailableShopIsNotReportedAsEmptyOrCheckoutable()
    {
        var (reader,_,backend)=Create();backend.FailingShop=13;
        var snapshot=await reader.ReadAsync(CancellationToken.None);
        Assert.IsTrue(snapshot.HasErrors);var failed=snapshot.Groups.Single(group=>group.ShopId==13);
        Assert.IsNotNull(failed.Error);Assert.IsFalse(failed.CanCheckout);Assert.IsNull(failed.Cart);Assert.IsTrue(snapshot.Groups[0].CanCheckout);
    }
    [TestMethod]
    public async Task PlatformCheckoutUsesExplicitGroupWithoutEnteringStoreOrPos()
    {
        var (reader,customers,_)=Create();
        var navigation=DispatchProxy.Create<INavigationService,NavigationDouble>();
        var vm=new CustomerCartViewModel(reader,navigation,customers);await vm.InitializeAsync();
        await vm.CheckoutAsync(vm.Groups.Single(group=>group.ShopId==13));
        var recorded=(NavigationDouble)(object)navigation;
        Assert.AreEqual("StoreCheckout",recorded.Route);Assert.AreEqual(13,recorded.Query!["shopId"]);Assert.AreEqual(true,recorded.Query["lockShop"]);
        Assert.IsNull(customers.CurrentShop);vm.Stop();
    }
    [TestMethod]
    public async Task StoreReaderOnlyFetchesThisStoreAndKeepsOtherStoreCounts()
    {
        var (reader,customers,backend)=Create();await reader.ReadAsync(CancellationToken.None);backend.ReadShops.Clear();
        var snapshot=await reader.ReadAsync(CancellationToken.None,12);
        Assert.HasCount(1,snapshot.Groups);Assert.AreEqual(12,snapshot.Groups.Single().ShopId);
        CollectionAssert.AreEqual(new[]{12},backend.ReadShops.ToArray());Assert.AreEqual(3,customers.GetBasketCount(null));
    }
    [TestMethod]
    public async Task EnteringStoreFiltersCartAndLeavingRestoresGroupsWithoutLosingItems()
    {
        var (reader,customers,backend)=Create();var navigation=DispatchProxy.Create<INavigationService,NavigationDouble>();
        var vm=new CustomerCartViewModel(reader,navigation,customers);await vm.InitializeAsync();var previous=vm.Groups.Single(group=>group.ShopId==13);
        customers.TrySetShop(customers.Current.Scope,new(12,"A店","","",false));
        Assert.HasCount(1,vm.Groups);Assert.AreEqual(12,vm.Groups.Single().ShopId);
        await vm.CheckoutAsync(previous);Assert.IsNull(((NavigationDouble)(object)navigation).Route);
        customers.TrySetShop(customers.Current.Scope,null);Assert.HasCount(2,vm.Groups);
        Assert.HasCount(1,backend.Carts[12].Items);Assert.HasCount(1,backend.Carts[13].Items);Assert.HasCount(0,backend.Writes);vm.Stop();
    }
    [TestMethod]
    public async Task InFlightPlatformReadCannotOverwriteTheNewStoreCart()
    {
        var (reader,customers,backend)=Create();backend.DeferredShop=13;backend.Pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm=new CustomerCartViewModel(reader,DispatchProxy.Create<INavigationService,NavigationDouble>(),customers);
        var oldRead=vm.InitializeAsync();customers.TrySetShop(customers.Current.Scope,new(12,"A店","","",false));
        Assert.HasCount(1,vm.Groups);Assert.AreEqual(12,vm.Groups.Single().ShopId);
        backend.Pending.SetResult(backend.Carts[13]);await oldRead;
        Assert.HasCount(1,vm.Groups);Assert.AreEqual(12,vm.Groups.Single().ShopId);vm.Stop();
    }
    private static (CustomerCartReader,CustomerContext,Backend) Create()
    {
        var customers=new CustomerContext();customers.TrySetIdentity(customers.Current.Scope,new(){UserId="buyer",PreferredUsername="buyer"});
        var commerce=DispatchProxy.Create<IStoreCommerceService,Backend>();var backend=(Backend)(object)commerce;
        return(new CustomerCartReader(commerce,customers),customers,backend);
    }
    public class NavigationDouble:DispatchProxy
    {
        public string? Route;public IDictionary<string,object>? Query;
        protected override object? Invoke(MethodInfo? method,object?[]? args){if(method!.Name==nameof(INavigationService.NavigateToAsync)){Route=(string)args![0]!;Query=(IDictionary<string,object>)args[1]!;}return Task.CompletedTask;}
    }
    public class Backend:DispatchProxy
    {
        public int Reads;public int? FailingShop;
        public int? DeferredShop;public TaskCompletionSource<StoreCart>? Pending;
        public System.Collections.Concurrent.ConcurrentQueue<int> ReadShops=new();
        public Dictionary<int,StoreCart> Carts=new(){[12]=new(4,"CNY",[new(7,Guid.NewGuid(),"A商品",10,1,20,true,false,true)]),[13]=new(7,"CNY",[new(7,Guid.NewGuid(),"B商品",15,2,20,true,false,true)])};
        public List<(int Shop,StoreCartChange Change)> Writes=[];
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IStoreCommerceService.GetCheckoutStoresAsync))return Task.FromResult(new List<ShopDirectoryEntry>{new(12,"A店","","",false),new(13,"B店","","",false)});
            var shop=(int)args![0]!;
            if(method.Name==nameof(IStoreCommerceService.GetStoreCartAsync)){Interlocked.Increment(ref Reads);ReadShops.Enqueue(shop);if(FailingShop==shop)throw new HttpRequestException("unavailable",null,HttpStatusCode.ServiceUnavailable);if(DeferredShop==shop&&Pending is not null)return Pending.Task;return Task.FromResult(Carts[shop]);}
            if(method.Name==nameof(IStoreCommerceService.ChangeStoreCartAsync)){var change=(StoreCartChange)args[1]!;Writes.Add((shop,change));return Task.FromResult(Carts[shop]);}
            throw new NotSupportedException(method.Name);
        }
    }
}
