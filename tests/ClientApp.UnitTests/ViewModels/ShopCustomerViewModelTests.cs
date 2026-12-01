using System.Reflection;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class ShopCustomerViewModelTests
{
    [TestMethod]
    public async Task CheckoutAndOrdersUseCurrentShopAndDoNotNavigateAfterLeavingShop()
    {
        var navigation=new ShopNavigation();
        var (vm,_,shops,_)=Create("Customer",navigation:navigation);
        await shops.SetShopAsync(1);
        await vm.CheckoutCommand.ExecuteAsync(null);
        Assert.AreEqual("StoreCheckout",navigation.Route);
        Assert.AreEqual(1,navigation.Parameters!["shopId"]);
        Assert.AreEqual(true,navigation.Parameters["lockShop"]);
        Assert.AreEqual("cart",navigation.Parameters["section"]);
        await shops.SetShopAsync(2);
        await vm.ViewOrdersCommand.ExecuteAsync(null);
        Assert.AreEqual(2,navigation.Parameters["shopId"]);
        Assert.AreEqual(true,navigation.Parameters["lockShop"]);
        Assert.AreEqual("orders",navigation.Parameters["section"]);
        shops.ClearShop();
        await vm.CheckoutCommand.ExecuteAsync(null);
        await vm.ViewOrdersCommand.ExecuteAsync(null);
        Assert.AreEqual(2,navigation.Calls);
    }
    private sealed class ShopNavigation : INavigationService
    {
        public string? Route;public IDictionary<string,object>? Parameters;public int Calls;
        public Task InitializeAsync()=>Task.CompletedTask;
        public void SetAuthenticationState(bool authenticated){}
        public Task PopAsync()=>Task.CompletedTask;
        public Task NavigateToAsync(string route,IDictionary<string,object>? routeParameters=null)
        {Route=route;Parameters=routeParameters;Calls++;return Task.CompletedTask;}
    }
    [TestMethod]
    [DataRow("Owner", "店主")]
    [DataRow("Cashier", "收银员")]
    [DataRow("Customer", "普通客户")]
    public async Task MyPageUsesCurrentShopRoleOrdersAndCouponWallet(string role, string expected)
    {
        var (vm, customers, shops, _) = Create(role);
        await shops.SetShopAsync(1); await vm.ActivateAsync();
        Assert.AreEqual(expected, vm.RoleText);
        Assert.AreEqual("order-1", vm.Orders.Single().Number);
        CollectionAssert.AreEqual(new[] { "coupon-1", "task-1" }, vm.Coupons.Select(row => row.Code).ToArray());
        await shops.SetShopAsync(2); await vm.RefreshCommand.ExecuteAsync(null);
        Assert.AreEqual("店铺2", vm.ShopName);
        Assert.AreEqual("order-2", vm.Orders.Single().Number);
        Assert.IsTrue(vm.Coupons.All(row => row.Code.EndsWith("-2")));
        shops.ClearShop();
        Assert.IsEmpty(vm.Orders); Assert.IsEmpty(vm.Coupons); Assert.AreEqual("", vm.RoleText);
        Assert.IsTrue(customers.Current.Scope.IsAuthenticated);
        vm.Deactivate();
    }

    [TestMethod]
    public async Task LateOrdersCannotReturnAfterSwitchingShopOrSigningOut()
    {
        var (vm, customers, shops, backend) = Create("Customer");
        var delayed = new TaskCompletionSource<List<StoreOrder>>(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Delayed = delayed;
        await shops.SetShopAsync(1); var old = vm.ActivateAsync();
        await shops.SetShopAsync(2); await vm.RefreshCommand.ExecuteAsync(null);
        delayed.SetResult([Order(1)]); await old;
        Assert.AreEqual("order-2", vm.Orders.Single().Number);
        customers.TrySetIdentity(customers.Current.Scope, eShop.ClientApp.Models.User.UserInfo.Default);
        Assert.IsEmpty(vm.Orders); Assert.IsEmpty(vm.Coupons); Assert.IsNull(shops.CurrentShopId);
        vm.Deactivate();
    }

    [TestMethod]
    public async Task GuestSeesShopAndLoginHintWithoutReadingCustomerOrdersOrCoupons()
    {
        var (vm, _, shops, backend) = Create("Customer", guest: true);
        await shops.SetShopAsync(1); await vm.ActivateAsync();
        Assert.AreEqual("游客", vm.RoleText); Assert.Contains("登录", vm.Message);
        Assert.IsEmpty(vm.Orders); Assert.IsEmpty(vm.Coupons); Assert.AreEqual(0, backend.Reads);
        vm.Deactivate();
    }

    [TestMethod]
    public async Task NewAccountCannotSeePreviousCustomersCompletedReads()
    {
        var (vm, customers, shops, _) = Create("Member");
        await shops.SetShopAsync(1); await vm.ActivateAsync();
        Assert.HasCount(1, vm.Orders);
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "buyer-b", PreferredUsername = "buyer-b" });
        Assert.IsEmpty(vm.Orders); Assert.IsEmpty(vm.Coupons); Assert.IsNull(shops.CurrentShopId);
        vm.Deactivate();
    }
    [TestMethod]
    public async Task OrderDetailsShowPurchasedLinesAndReplaceItemsAfterShopChange()
    {
        var (vm, _, shops, _) = Create("Customer");
        await shops.SetShopAsync(1); await vm.ActivateAsync();
        var order = vm.Orders.Single();
        Assert.AreEqual("商品1", order.Items.Single().Name);
        Assert.AreEqual("× 2", order.Items.Single().Quantity);
        Assert.Contains("型号：标准款", order.Items.Single().Specification);
        Assert.Contains("成员 × 3", order.Items.Single().Components);
        Assert.AreEqual("test-product.png",order.Items.Single().Picture);
        await shops.SetShopAsync(2);
        Assert.AreEqual("商品2", vm.Orders.Single().Items.Single().Name);
        Assert.IsFalse(vm.Orders.Contains(order));
        vm.Deactivate();
    }
    [TestMethod]
    public async Task CouponDetailsShowActualUseAndRestorationAndClearOnAccountChange()
    {
        var (vm, customers, shops, _) = Create("Customer");
        await shops.SetShopAsync(1); await vm.ActivateAsync();
        var coupon = vm.Coupons.First();
        Assert.AreEqual("used-order", coupon.History.Single().OrderNumber);
        Assert.Contains("已退回", coupon.History.Single().Restored);
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId="buyer-b", PreferredUsername="buyer-b" });
        Assert.IsEmpty(vm.Coupons);
        vm.Deactivate();
    }
    private static StoreOrder Order(int shop) => new(Guid.NewGuid(), "order-" + shop, 80, "CNY", 0, 0, DateTime.UtcNow, "{}") {
        Items=[new(shop,"商品"+shop,40,2,80) { PictureUrl="test-product.png", Attributes=[new(Guid.Empty,"型号","标准款")], Components=[new(3,"成员",3)] }] };
    [TestMethod]
    public async Task OrdersHeaderTotalsLoadedOrdersAndClearsWhenCustomerChanges()
    {
        var (vm,customers,shops,backend)=Create("Customer");
        backend.OrdersOverride=[Order(1),Order(1) with {Total=20,OrderStatus=4}];
        await shops.SetShopAsync(1);await vm.ActivateAsync();
        Assert.AreEqual("合计 "+eShop.ClientApp.Services.Theme.CurrencyDisplayState.Current.Format(100,"CNY"),vm.OrdersTotal);
        backend.OrdersOverride=[];await vm.RefreshCommand.ExecuteAsync(null);Assert.AreEqual("合计 0",vm.OrdersTotal);
        customers.TrySetIdentity(customers.Current.Scope,new() {UserId="buyer-b",PreferredUsername="buyer-b"});
        Assert.AreEqual("",vm.OrdersTotal);vm.Deactivate();
    }
    [TestMethod]
    public async Task MyCartEditsOnlyCurrentShopPreservesBundleAndAttributesAndUpdatesBadge()
    {
        var (vm,customers,shops,backend)=Create("Customer");
        await shops.SetShopAsync(1); await vm.ActivateAsync();
        await vm.IncreaseCartCommand.ExecuteAsync(vm.CartItems.Single());
        Assert.AreEqual(3,vm.CartItems.Single().Line.Quantity); Assert.AreEqual(3,customers.GetBasketCount(1));
        Assert.AreEqual(1,backend.Changes.Single().Shop); Assert.AreEqual(1L,backend.Changes.Single().Change.BundleId);
        Assert.HasCount(1,backend.Changes.Single().Change.AttributeValueIds);
        await vm.DecreaseCartCommand.ExecuteAsync(vm.CartItems.Single());
        Assert.AreEqual(2,vm.CartItems.Single().Line.Quantity);
        var old=vm.CartItems.Single(); await shops.SetShopAsync(2); await vm.RefreshCommand.ExecuteAsync(null);
        await vm.RemoveCartCommand.ExecuteAsync(old); Assert.HasCount(2,backend.Changes);
        Assert.AreEqual(2,backend.Carts[1].Items.Single().Quantity);
        await vm.RemoveCartCommand.ExecuteAsync(vm.CartItems.Single());
        Assert.IsEmpty(vm.CartItems); Assert.IsEmpty(backend.Carts[2].Items); Assert.AreEqual(0,customers.GetBasketCount(2));
        Assert.AreEqual(2,backend.Carts[1].Items.Single().Quantity); vm.Deactivate();
    }
    [TestMethod]
    public async Task LateMyCartEditCannotReplaceAnotherShopsCart()
    {
        var (vm,customers,shops,backend)=Create("Customer");
        await shops.SetShopAsync(1); await vm.ActivateAsync();
        backend.DelayedChange=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var edit=vm.IncreaseCartCommand.ExecuteAsync(vm.CartItems.Single());
        await shops.SetShopAsync(2); await vm.RefreshCommand.ExecuteAsync(null);
        backend.DelayedChange.SetResult(backend.Carts[1]); await edit;
        Assert.AreEqual(2,vm.CartItems.Single().Line.ProductId); Assert.AreEqual(2,customers.GetBasketCount(2));
        Assert.HasCount(1,backend.Changes); Assert.IsFalse(vm.IsCartWorking); vm.Deactivate();
    }
    [TestMethod]
    public async Task AccountChangeClearsMyCartAndRejectsOldEditCallbacks()
    {
        var (vm,customers,shops,backend)=Create("Customer");
        await shops.SetShopAsync(1); await vm.ActivateAsync(); var old=vm.CartItems.Single();
        customers.TrySetIdentity(customers.Current.Scope,new() { UserId="buyer-b",PreferredUsername="buyer-b" });
        Assert.IsEmpty(vm.CartItems); Assert.AreEqual("",vm.CartTotal);
        await vm.RemoveCartCommand.ExecuteAsync(old); Assert.IsEmpty(backend.Changes); vm.Deactivate();
    }
    private static (ShopCustomerViewModel, CustomerContext, ShopContext, Double) Create(string role, bool guest = false, INavigationService? navigation=null)
    {
        var customers = new CustomerContext();
        if (!guest) customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "buyer-a", PreferredUsername = "buyer-a" });
        var directory = DispatchProxy.Create<IShopWorkspaceService, Double>();
        ((Double)(object)directory).Role = role;
        var commerce = DispatchProxy.Create<IStoreCommerceService, Double>();
        var backend = (Double)(object)commerce;
        var shops = new ShopContext(directory, customers);
        return (new(customers, shops, commerce,navigation), customers, shops, backend);
    }
    public class Double : DispatchProxy
    {
        public string Role = "Customer";
        public int Reads;
        public Dictionary<int,StoreCart> Carts = [];
        public List<(int Shop,StoreCartChange Change)> Changes = [];
        public TaskCompletionSource<StoreCart>? DelayedChange;
        public TaskCompletionSource<List<StoreOrder>>? Delayed;
        public List<StoreOrder>? OrdersOverride;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var shop = (int)args![0]!;
            if (method!.Name is nameof(IShopWorkspaceService.GetStoreDirectoryEntryAsync) or nameof(IShopWorkspaceService.GetPublicStoreDirectoryEntryAsync))
                return Task.FromResult(new ShopDirectoryEntry(shop, "店铺" + shop, "", "", false, Role: Role));
            Reads++;
            if(method.Name==nameof(IStoreCommerceService.GetStoreCartAsync)) return Task.FromResult(Cart(shop));
            if(method.Name==nameof(IStoreCommerceService.ChangeStoreCartAsync))
            {
                var change=(StoreCartChange)args[1]!; Changes.Add((shop,change));
                var cart=Cart(shop);
                if(change.ExpectedRevision!=cart.Revision)throw new InvalidOperationException("revision");
                Carts[shop]=cart with { Revision=cart.Revision+1,Items=cart.Items.Where(line=>change.Quantity>0||line.ProductId!=change.ProductId)
                    .Select(line=>line.ProductId==change.ProductId?line with {Quantity=change.Quantity}:line).ToList() };
                return DelayedChange?.Task ?? Task.FromResult(Carts[shop]);
            }
            return method.Name switch {
                nameof(IStoreCommerceService.GetStoreOrdersAsync) => shop == 1 && Delayed is not null ? Delayed.Task : Task.FromResult(OrdersOverride ?? new List<StoreOrder> { Order(shop) }),
                nameof(IStoreCommerceService.GetClaimedCouponsAsync) or nameof(IStoreCommerceService.GetCouponWalletAsync) => Task.FromResult(new StoreCouponGrant[] { new("coupon-" + shop, DateTime.UtcNow.AddDays(1)) {
                    History=[new("used-order",10,DateTime.UtcNow.AddDays(-1),DateTime.UtcNow.AddHours(-1))] } }),
                nameof(IStoreCommerceService.GetTaskWalletAsync) => Task.FromResult(new StoreTaskCoupon[] { new("task-" + shop, "任务", "任务券", DateTime.UtcNow.AddDays(1), "available") }),
                _ => throw new NotSupportedException(method.Name)
            };
        }
        private StoreCart Cart(int shop)
        {
            if(!Carts.TryGetValue(shop,out var cart)) Carts[shop]=cart=new(1,"CNY",[new(shop,Guid.Empty,"店"+shop+"商品",10,2,100,true,false,true) {
                BundleId=shop, AttributeValueIds=[Guid.Parse("11111111-1111-1111-1111-111111111111")],Components=[new(3,"组合成员",2)] }]);
            return cart;
        }
    }
}
