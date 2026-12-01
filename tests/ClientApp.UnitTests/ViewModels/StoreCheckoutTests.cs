using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.OpenUrl;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace ClientApp.UnitTests.ViewModels;
[TestClass]
public class StoreCheckoutTests
{
    [TestMethod]
    public async Task CheckoutWithoutRouteShopUsesCurrentCustomerShopAndDoesNotAllowManualSwitch()
    {
        var customers=new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="current-shop-customer",PreferredUsername="customer"});
        customers.TrySetShop(customers.Current.Scope,new(12,"本店","","",false));
        var vm=new StoreCheckoutViewModel(new Commerce(),new Dialogs(),new MockNavigationService(),customers:customers);
        vm.ApplyQueryAttributes(new Dictionary<string,object>());await vm.InitializeAsync();
        Assert.AreEqual(12,vm.CurrentShop.Id);Assert.IsTrue(vm.IsShopLocked);Assert.IsFalse(vm.CanChooseShop);
        await vm.OpenStoreCommand.ExecuteAsync(new ShopDirectoryEntry(13,"其他店","","",false));
        Assert.AreEqual(12,vm.CurrentShop.Id);
    }
    [TestMethod]
    public void RestingShopShowsProcessingNoticeAndClearsItWhenSwitchingShop()
    {
        var vm=new StoreCheckoutViewModel(new Commerce(),new Dialogs(),new MockNavigationService());
        vm.CurrentShop=new(12,"本店","分类","地址",false,IsOpen:false,
            BusinessHoursMessage:"本店休息中，仍可下单，营业后处理。");
        Assert.IsTrue(vm.HasBusinessHoursNotice);
        Assert.AreEqual("本店休息中，仍可下单，营业后处理。",vm.BusinessHoursNotice);
        vm.CurrentShop=new(13,"另一家店","分类","地址",false);
        Assert.IsFalse(vm.HasBusinessHoursNotice);
        Assert.AreEqual("",vm.BusinessHoursNotice);
    }
    [TestMethod]
    public async Task OrdersEntryDoesNotLoadCartOrOfferCheckoutAndKeepsShopLock()
    {
        var service=new Commerce {CartUnavailable=true};
        var vm=new StoreCheckoutViewModel(service,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",12},{"lockShop",true},{"section","orders"}});
        await vm.InitializeAsync();
        Assert.IsTrue(vm.IsOrdersMode);
        Assert.AreEqual("店铺订单",vm.PageTitle);
        Assert.AreEqual(12,vm.CurrentShop.Id);
        Assert.IsFalse(vm.CanChooseShop);
        Assert.IsNull(vm.Cart);
        Assert.IsFalse(vm.CanSubmit);
        Assert.HasCount(1,vm.Orders);
        Assert.AreEqual(0,service.LastShop);
        await vm.OpenStoreCommand.ExecuteAsync(new ShopDirectoryEntry(13,"其他店","","",false));
        Assert.AreEqual(12,vm.CurrentShop.Id);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",12}});
        Assert.IsFalse(vm.IsOrdersMode);
        Assert.AreEqual("购物车结算",vm.PageTitle);
    }

    [TestMethod]
    public async Task DetailCartIsLockedToItsShopAndStillAllowsQuantityEdits()
    {
        var service=new Commerce();
        var customers=new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="cart-count-user",PreferredUsername="cart-count-user"});
        var vm=new StoreCheckoutViewModel(service,new Dialogs(),new MockNavigationService(),customers:customers);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",12},{"lockShop",true}});
        await vm.InitializeAsync();
        Assert.IsTrue(vm.IsShopLocked);Assert.IsFalse(vm.CanChooseShop);Assert.HasCount(1,vm.Shops);
        Assert.AreEqual(1,customers.GetBasketCount(12));
        await vm.OpenStoreCommand.ExecuteAsync(new ShopDirectoryEntry(13,"其他店","","",false));
        Assert.AreEqual(12,vm.CurrentShop.Id);
        await vm.IncreaseCommand.ExecuteAsync(vm.Cart.Items[0]);
        Assert.AreEqual(12,service.LastShop);Assert.AreEqual(2,service.Change!.Quantity);
        Assert.AreEqual(vm.Cart.Items.Sum(item=>item.Quantity),customers.GetBasketCount(12));
        Assert.AreEqual(0,customers.GetBasketCount(13));
    }

    [TestMethod]
    public async Task MissingDetailShopCannotFallBackToAnotherShopsCart()
    {
        var service=new Commerce();
        var vm=new StoreCheckoutViewModel(service,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",99},{"lockShop",true}});
        await vm.InitializeAsync();
        Assert.IsEmpty(vm.Shops);Assert.IsNull(vm.CurrentShop);Assert.IsNull(vm.Cart);
        Assert.AreEqual(0,service.LastShop);Assert.Contains("所属店铺暂不可访问",vm.Message);
    }
    [TestMethod]
    public async Task SubmittingAndResumingOrderOpenServerCashierUrl()
    {
        const string paymentUrl="http://127.0.0.1:5680/pay/fixture";
        var service=new Commerce{PaymentUrl=paymentUrl};
        var launcher=new TestUrlLauncher();
        var vm=new StoreCheckoutViewModel(service,new Dialogs(),new MockNavigationService(),openUrl:launcher);
        await vm.InitializeAsync();
        vm.Recipient="客户";vm.Phone="1234567";vm.Address="收货地址";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.AreEqual(paymentUrl,launcher.Opened.Single());
        await vm.ResumePaymentCommand.ExecuteAsync(vm.Orders.Single());
        CollectionAssert.AreEqual(new[]{paymentUrl,paymentUrl},launcher.Opened);
        Assert.HasCount(1,service.Requests);
    }

    [TestMethod]
    [DataRow(2, 2, "已支付")]
    [DataRow(4, 0, "已取消")]
    public async Task RefreshedReceiptUsesTheSameStatusAsItsOrderCard(int orderStatus,int paymentStatus,string status)
    {
        var service=new Commerce { PaymentUrl="http://127.0.0.1:5680/pay/fixture" };
        var vm=new StoreCheckoutViewModel(service,new Dialogs(),new MockNavigationService(),openUrl:new TestUrlLauncher());
        await vm.InitializeAsync();
        Assert.Contains("打开收银台",vm.CheckoutPaymentHint);
        Assert.DoesNotContain("正式支付稍后开放",vm.CheckoutPaymentHint);
        vm.Recipient="客户";vm.Phone="1234567";vm.Address="收货地址";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.Contains("待付款",vm.Receipt);
        service.OrderStatus=orderStatus;
        service.PaymentStatus=paymentStatus;
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.AreEqual(status,vm.Orders.Single().StatusText);
        Assert.Contains($"订单 S123：{status}",vm.Receipt);
        Assert.DoesNotContain("待付款",vm.Receipt);
    }

    private sealed class TestUrlLauncher : IOpenUrlService
    {
        public List<string> Opened { get; } = [];
        public Task OpenUrl(string url) { Opened.Add(url); return Task.CompletedTask; }
    }
    [TestMethod]
    public async Task SwitchingAccountClearsPrivateCheckoutStateBeforeAnySubmission()
    {
        var service=new Commerce();var identity=new Identity();
        var vm=new StoreCheckoutViewModel(service,new Dialogs(),new MockNavigationService(),identity);await vm.InitializeAsync();
        vm.Recipient="原客户";vm.Phone="1234567";vm.Address="原地址";identity.Subject="buyer-b";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.AreEqual(0,service.Requests.Count);Assert.IsNull(vm.Cart);Assert.IsEmpty(vm.Orders);
        Assert.AreEqual("",vm.Address);Assert.Contains("账号已切换",vm.Message);
    }
    [TestMethod]
    public async Task SubmitValidatesAddressAndRetainsSameRequestAcrossUnknownOutcome()
    {
        var service=new Commerce{FailOnce=true};var dialogs=new Dialogs();
        var vm=new StoreCheckoutViewModel(service,dialogs,new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",12}});await vm.InitializeAsync();
        Assert.Contains("正式支付稍后开放",vm.CheckoutPaymentHint);
        await vm.SubmitCommand.ExecuteAsync(null);Assert.AreEqual(0,service.Requests.Count);
        vm.Recipient="客户";vm.Phone="1234567";vm.Address="收货地址";
        await vm.SubmitCommand.ExecuteAsync(null);Assert.Contains("尚未确认",vm.Message);
        Assert.AreEqual(1,service.Requests.Count);Assert.AreEqual(1,vm.Cart.Items.Count);
        await vm.SubmitCommand.ExecuteAsync(null);Assert.AreEqual(2,service.Requests.Count);
        Assert.AreEqual(service.Requests[0].RequestId,service.Requests[1].RequestId);
        Assert.IsEmpty(vm.Cart.Items);Assert.Contains("待付款",vm.Receipt);Assert.AreEqual(12,service.LastShop);
    }
    [TestMethod]
    public async Task DeclinedConfirmationKeepsCartAndDoesNotSubmit()
    {
        var service=new Commerce();var vm=new StoreCheckoutViewModel(service,new Dialogs{Confirm=false},new MockNavigationService());
        await vm.InitializeAsync();vm.Recipient="客户";vm.Phone="1234567";vm.Address="收货地址";
        await vm.SubmitCommand.ExecuteAsync(null);Assert.AreEqual(0,service.Requests.Count);Assert.AreEqual(1,vm.Cart.Items.Count);
    }
    [TestMethod]
    public async Task CartCommandsUseCurrentStoreAndServerRevision()
    {
        var service=new Commerce();var vm=new StoreCheckoutViewModel(service,new Dialogs(),new MockNavigationService());await vm.InitializeAsync();
        await vm.IncreaseCommand.ExecuteAsync(vm.Cart.Items[0]);Assert.AreEqual(7,service.Change!.ExpectedRevision);Assert.AreEqual(2,service.Change.Quantity);
        await vm.RemoveCommand.ExecuteAsync(vm.Cart.Items[0]);Assert.AreEqual(0,service.Change.Quantity);Assert.AreEqual(12,service.LastShop);
    }
    [TestMethod]
    public async Task BundleAndCouponUseServerQuoteAtCheckout()
    {
        var service=new Commerce();
        var vm=new StoreCheckoutViewModel(service,new Dialogs(),new MockNavigationService());
        await vm.InitializeAsync();
        await vm.AddBundleCommand.ExecuteAsync(vm.Bundles.Single());
        Assert.AreEqual(24L,service.Change!.BundleId);
        Assert.AreEqual(0,service.Change.ProductId);
        Assert.AreEqual(1,service.Change.Quantity);
        await vm.IncreaseCommand.ExecuteAsync(vm.Cart.Items.Single(line=>line.BundleId==24));
        Assert.AreEqual(2,service.Change.Quantity);
        vm.CouponInput="SAVE";
        await vm.ApplyCouponCommand.ExecuteAsync(null);
        Assert.AreEqual(new StoreCouponChange("SAVE",9),service.CouponChange);
        vm.Recipient="客户";vm.Phone="1234567";vm.Address="收货地址";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.AreEqual("discounted-quote",service.Requests.Single().ExpectedQuote);
        Assert.AreEqual(30m,service.Requests.Single().ExpectedTotal);
    }
    [TestMethod]
    public async Task UnavailableCartStillLoadsOwnOrderHistory()
    {
        var service=new Commerce{CartUnavailable=true};var vm=new StoreCheckoutViewModel(service,new Dialogs(),new MockNavigationService());await vm.InitializeAsync();
        Assert.IsNull(vm.Cart);Assert.AreEqual(1,vm.Orders.Count);Assert.IsFalse(vm.CanSubmit);
    }
    [TestMethod]
    public async Task ProfileOrdersAndCartHaveSeparateDestinations()
    {
        var navigation = new CheckoutNavigation();
        var environment = new ApplicationStatusTestEnvironment();
        var status = new ShopApplicationStatusViewModel(null!, environment, navigation);
        var profile = new ProfileViewModel(environment, null!, null!, navigation, null!, null!, status);

        await profile.StoreOrdersCommand.ExecuteAsync(null);

        Assert.AreEqual("StoreCheckout", navigation.Route);
        Assert.IsNotNull(navigation.Parameters);
        Assert.AreEqual("orders",navigation.Parameters["section"]);
        Assert.IsFalse(navigation.Parameters.ContainsKey("shopId"));
        await profile.ViewBasketCommand.ExecuteAsync(null);
        Assert.AreEqual("CustomerCart",navigation.Route);
        Assert.IsTrue(navigation.Parameters is null || !navigation.Parameters.ContainsKey("shopId"));
    }

    [TestMethod]
    public async Task WorkspaceCartCommandOpensIndependentCartAndRetainsItsStore()
    {
        var navigation = new CheckoutNavigation();
        var workspace = new ShopWorkspaceViewModel(null!, new Dialogs(), navigation)
        {
            CurrentShop = new ShopDirectoryEntry(12, "本店", "分类", "位置", false)
        };

        await workspace.CartCommand.ExecuteAsync(null);

        Assert.AreEqual("CustomerCart", navigation.Route);
        Assert.AreEqual(12,workspace.CurrentShop.Id);
    }

    private sealed class CheckoutNavigation : INavigationService
    {
        public string? Route { get; private set; }
        public IDictionary<string, object>? Parameters { get; private set; }

        public Task InitializeAsync() => Task.CompletedTask;
        public void SetAuthenticationState(bool isAuthenticated) { }
        public Task PopAsync() => Task.CompletedTask;

        public Task NavigateToAsync(string route, IDictionary<string, object>? routeParameters = null)
        {
            Route = route;
            Parameters = routeParameters;
            return Task.CompletedTask;
        }
    }

    private sealed class Dialogs:IDialogService
    {
        public bool Confirm=true;
        public Task ShowAlertAsync(string message,string title,string buttonLabel)=>Task.CompletedTask;
        public Task<bool> ShowConfirmationAsync(string message,string title,string accept,string cancel)=>Task.FromResult(Confirm);
    }
    private sealed class Identity:IIdentityService
    {
        public string Subject="buyer-a";
        public bool HasRegisteredAccountForMachine=>true;
        public void MarkRegisteredAccountForMachine(){}
        public Task<UserInfo> GetUserInfoAsync()=>Task.FromResult(new UserInfo{UserId=Subject});
        public Task<bool> SignInAsync()=>Task.FromResult(true);
        public Task<bool> SignInAsync(string userName,string password)=>Task.FromResult(true);
        public Task<bool> SignOutAsync()=>Task.FromResult(true);
        public Task RefreshSessionAsync()=>Task.CompletedTask;
        public Task<string> GetAuthTokenAsync()=>Task.FromResult("token");
        public Task<bool> SendHeartbeatAsync(string? errorReport=null,CancellationToken cancellationToken=default)=>Task.FromResult(true);
    }
    private sealed class Commerce:IStoreCommerceService
    {
        public string? PaymentUrl;
        public int OrderStatus=1,PaymentStatus;
        public bool FailOnce,CartUnavailable;public int LastShop;public StoreCartChange? Change;
        public StoreCouponChange? CouponChange;
        public List<StoreCheckoutRequest> Requests=[];
        private StoreCart _cart=new(7,"CNY",[new(3,Guid.NewGuid(),"店铺商品",10,1,5,true,false,true)]);
        public Task<List<ShopDirectoryEntry>> GetCheckoutStoresAsync(CancellationToken ct)=>Task.FromResult(new List<ShopDirectoryEntry>{new(12,"本店","分类","位置",false)});
        public Task<StoreCart> GetStoreCartAsync(int id,CancellationToken ct){LastShop=id;if(CartUnavailable)throw new InvalidOperationException("店铺已停用");return Task.FromResult(_cart with{HasPaymentCashier=PaymentUrl is not null});}
        public Task<StoreCart> ChangeStoreCartAsync(int id,StoreCartChange change,CancellationToken ct)
        {
            LastShop=id;Change=change;
            if(change.BundleId is not null)
            {
                var items=_cart.Items.Where(line=>line.BundleId is null).ToList();
                items.Add(new(0,Guid.Empty,"套餐",12,change.Quantity,3,true,false,true){BundleId=change.BundleId});
                _cart=_cart with{Revision=_cart.Revision+1,Items=items};
            }
            return Task.FromResult(_cart);
        }
        public Task<StoreBundleOption[]> GetStoreBundleOptionsAsync(int id,CancellationToken ct)
            =>Task.FromResult<StoreBundleOption[]>([new(24,"套餐",12,3,[new(3,"商品",2)])]);
        public Task<StoreCart> ChangeStoreCouponAsync(int id,StoreCouponChange change,CancellationToken ct)
        {
            CouponChange=change;
            _cart=_cart with{Revision=_cart.Revision+1,CouponCode=change.Code,CouponDiscount=4,Quote="discounted-quote"};
            return Task.FromResult(_cart);
        }
        public Task<StoreOrder> SubmitStoreOrderAsync(int id,StoreCheckoutRequest request,CancellationToken ct)
        {
            LastShop=id;Requests.Add(request);if(FailOnce){FailOnce=false;throw new HttpRequestException("连接中断");}
            _cart=new(8,"CNY",[]);return Task.FromResult(PaymentOrder(request.RequestId));
        }
        private StoreOrder PaymentOrder(Guid id)=>new(id,"S123",10,"CNY",OrderStatus,PaymentStatus,DateTime.UtcNow,"{}")
            {PayUrl=PaymentUrl,CanResumePayment=PaymentUrl is not null};
        public Task<StoreOrder> ResumeStorePaymentAsync(int id,Guid requestId,CancellationToken ct)=>Task.FromResult(PaymentOrder(requestId));
        public Task<List<StoreOrder>> GetStoreOrdersAsync(int id,CancellationToken ct)=>Task.FromResult(new List<StoreOrder>{PaymentOrder(Requests.LastOrDefault()?.RequestId??Guid.Empty)});
        public Task<StoreOrder> CancelStoreOrderAsync(int id,Guid requestId,CancellationToken ct)=>throw new NotSupportedException();
    }
}
