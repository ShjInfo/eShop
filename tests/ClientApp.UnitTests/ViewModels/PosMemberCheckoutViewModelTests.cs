using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Pos;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels;
using eShop.Shop.API;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class PosMemberCheckoutViewModelTests
{
    [TestMethod]
    public async Task ReviewPreferenceSurvivesReopeningButIsSeparateForAnotherAccountAndBackend()
    {
        var (_,customers,shops,api)=Create();var storage=new MemoryPreferences();var preferences=new PosCheckoutPreferences(storage);
        var vm=new PosMemberCheckoutViewModel(api,customers,shops,preferences);
        await vm.ActivateAsync();await vm.SetReviewReceiptBeforePaymentAsync(false);vm.Stop();
        vm=new(api,customers,shops,new PosCheckoutPreferences(storage));await vm.ActivateAsync();Assert.IsFalse(vm.ReviewReceiptBeforePayment);vm.Stop();
        var scope=customers.Current.Scope;
        Assert.IsTrue(preferences.ReviewReceipt(scope with{UserId="another"}));
        Assert.IsTrue(preferences.ReviewReceipt(scope with{Environment=scope.Environment with{Catalog="https://other.test"}}));
        Assert.IsTrue(preferences.ReviewReceipt(scope with{IsAuthenticated=false}));
        customers.TrySetIdentity(scope,new(){UserId="customer-b",PreferredUsername="customer-b"});
        await vm.ActivateAsync();Assert.IsTrue(vm.ReviewReceiptBeforePayment);vm.Stop();
    }

    [TestMethod]
    public async Task ReceiptReviewIsDefaultAndDoesNotAutomaticallyConfirmOrReportPayment()
    {
        var (vm,_,_,api)=Create();await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.ReviewReceiptBeforePayment);Assert.AreEqual(0,api.Decisions);Assert.AreEqual(0,api.Reports);vm.Stop();
    }

    [TestMethod]
    public async Task OptingOutOfReviewConfirmsCurrentSnapshotOnlyOnceAndNeverReportsPayment()
    {
        var (vm,_,_,api)=Create();await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);
        await vm.SetReviewReceiptBeforePaymentAsync(false);
        Assert.AreEqual(1,api.Decisions);Assert.AreEqual("CustomerConfirmed",vm.Checkouts[0].State);
        await vm.RefreshCommand.ExecuteAsync(null);await vm.RefreshCommand.ExecuteAsync(null);
        Assert.AreEqual(1,api.Decisions);Assert.AreEqual(0,api.Reports);Assert.IsFalse(vm.Checkouts[0].PaymentAvailable);vm.Stop();
    }

    [TestMethod]
    public async Task DirectPaymentNeedsAnActualShopNotNearbyRecommendation()
    {
        var (vm,_,shops,api)=Create();shops.ClearShop();api.Entries=[Shop(1)];
        await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);await vm.SetReviewReceiptBeforePaymentAsync(false);
        Assert.IsFalse(vm.HasKnownShop);Assert.AreEqual(0,api.Decisions);
        await vm.ScanShopAsync(ShopPaymentEntryCode.Create(1));Assert.AreEqual(1,api.Decisions);vm.Stop();
    }

    [TestMethod]
    public async Task FailedDirectConfirmationIsNotAutomaticallyRepeatedByPolling()
    {
        var (vm,_,_,api)=Create();api.DecisionFailure=true;
        await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);await vm.SetReviewReceiptBeforePaymentAsync(false);
        await vm.RefreshCommand.ExecuteAsync(null);Assert.AreEqual(1,api.Decisions);Assert.Contains("手动",vm.Message);
        Assert.AreEqual(0,api.Reports);vm.Stop();
    }

    [TestMethod]
    public async Task ExpiredOrMultipleActivePreviewsCannotBeAutomaticallyConfirmed()
    {
        var (vm,_,_,api)=Create();api.Expired=true;
        await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);await vm.SetReviewReceiptBeforePaymentAsync(false);
        Assert.AreEqual(0,api.Decisions);vm.Stop();
        api.Expired=false;api.ExtraPreview=true;
        await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);await vm.SetReviewReceiptBeforePaymentAsync(false);
        Assert.AreEqual(0,api.Decisions);Assert.Contains("多笔",vm.Message);vm.Stop();
    }

    [TestMethod]
    public async Task LateDirectConfirmationCannotReturnAfterAccountChange()
    {
        var (vm,customers,_,api)=Create();await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);
        api.DecisionDelay=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var request=vm.SetReviewReceiptBeforePaymentAsync(false);
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="customer-b",PreferredUsername="customer-b"});
        api.DecisionDelay.SetResult();await request;
        Assert.IsEmpty(vm.Checkouts);Assert.IsFalse(vm.HasMember);Assert.AreEqual(0,api.Reports);vm.Stop();
    }

    [TestMethod]
    public async Task ConsumptionActionsNeedKnownStoreNotRecentRecommendation()
    {
        var (vm,customers,shops,api)=Create();shops.ClearShop();
        customers.TrySetShop(customers.Current.Scope,Shop(2));customers.TrySetShop(customers.Current.Scope,null);
        await vm.ActivateAsync();Assert.AreEqual(2,vm.SelectedShop.Id);Assert.IsFalse(vm.HasKnownShop);
        Assert.IsNull(await vm.ReadConsumptionHistoryAsync(0));Assert.AreEqual(0,api.HistoryCalls);Assert.IsFalse(vm.CanViewConsumptionTerms);
        await vm.ScanShopAsync(ShopPaymentEntryCode.Create(2));Assert.IsTrue(vm.HasKnownShop);
        Assert.AreEqual(2,(await vm.ReadConsumptionHistoryAsync(0))!.ShopId);vm.Stop();
    }

    [TestMethod]
    public async Task ConsumptionTermsRequireEnabledPlanAndNonemptyTermsForSameShop()
    {
        var (vm,_,_,api)=Create();await vm.ActivateAsync();Assert.IsTrue(vm.HasKnownShop);Assert.IsFalse(vm.CanViewConsumptionTerms);
        api.Plan=new(1,true,"测试计划","消费满额权益，按实际条款执行。",1);await vm.ReadConsumptionPlanAsync();Assert.IsTrue(vm.CanViewConsumptionTerms);
        api.Plan=api.Plan with{Enabled=false};await vm.ReadConsumptionPlanAsync();Assert.IsFalse(vm.CanViewConsumptionTerms);
        api.Plan=api.Plan with{Enabled=true,ConsumptionTerms=""};await vm.ReadConsumptionPlanAsync();Assert.IsFalse(vm.CanViewConsumptionTerms);
        api.Plan=api.Plan with{ShopId=2,ConsumptionTerms="另一店条款"};await vm.ReadConsumptionPlanAsync();Assert.IsFalse(vm.CanViewConsumptionTerms);Assert.IsNull(vm.ConsumptionPlan);vm.Stop();
    }

    [TestMethod]
    public async Task ConsumptionHistoryCannotReturnAfterAccountSwitch()
    {
        var (vm,customers,_,api)=Create();await vm.ActivateAsync();
        api.HistoryDelay=new(TaskCreationOptions.RunContinuationsAsynchronously);var request=vm.ReadConsumptionHistoryAsync(0);
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="other",PreferredUsername="other"});
        api.HistoryDelay.SetResult(new(1,"旧店",0,20,1,[]));Assert.IsNull(await request);Assert.IsFalse(vm.HasKnownShop);Assert.IsFalse(vm.CanViewConsumptionTerms);vm.Stop();
    }

    [TestMethod]
    public async Task GuestDoesNotEnrollOrReadPaymentPreviews()
    {
        var api=new Backend();var customers=new CustomerContext();var shops=new Shops();
        var vm=new PosMemberCheckoutViewModel(api,customers,shops);
        await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);
        Assert.AreEqual(0,api.Calls);Assert.IsFalse(vm.HasMember);Assert.Contains("登录",vm.Message);vm.Stop();
    }

    [TestMethod]
    public async Task CurrentShopIsPreselectedAndOtherShopRowsAreIgnored()
    {
        var (vm,_,_,api)=Create();await vm.ActivateAsync();
        Assert.AreEqual(1,vm.SelectedShop.Id);Assert.IsFalse(vm.CanChooseShop);
        await vm.ShowCodeCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.HasMember);Assert.HasCount(1,vm.Checkouts);Assert.AreEqual(1,vm.Checkouts[0].ShopId);
        Assert.IsFalse(vm.Checkouts[0].PaymentAvailable);Assert.AreEqual(0,api.MemberShop);vm.Stop();
    }

    [TestMethod]
    public async Task PlatformQrRequiresNoShopAndIncomingPosNoticeSelectsShopWithoutEnrolling()
    {
        var (vm,_,shops,api)=Create();shops.ClearShop();await vm.ActivateAsync();
        Assert.IsNull(vm.SelectedShop);await vm.ShowCodeCommand.ExecuteAsync(null);
        Assert.IsTrue(PosMemberCode.IsPlatform(vm.MemberCode));Assert.AreEqual(0,api.MemberShop);
        api.Notices=[new(2,Guid.NewGuid(),DateTimeOffset.UtcNow.AddMinutes(10))];
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.AreEqual(2,vm.SelectedShop.Id);Assert.IsTrue(PosMemberCode.IsPlatform(vm.MemberCode));Assert.HasCount(1,vm.Checkouts);
        Assert.IsNull(shops.CurrentShopId);Assert.AreEqual(0,api.MemberShop);vm.Stop();
    }

    [TestMethod]
    public async Task WithdrawnNotificationDoesNotSelectAnotherShop()
    {
        var (vm,_,shops,api)=Create();shops.ClearShop();await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);
        api.Notices=[new(2,Guid.NewGuid(),DateTimeOffset.UtcNow.AddMinutes(10))];api.CheckoutState="Cancelled";
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.IsNull(vm.SelectedShop);Assert.IsEmpty(vm.Checkouts);Assert.IsTrue(PosMemberCode.IsPlatform(vm.MemberCode));vm.Stop();
    }

    [TestMethod]
    public async Task ScanningShopLoadsOnlyOwnShopPreviewsWithoutEnrollingOrChangingGlobalContext()
    {
        var (vm,_,shops,api)=Create();shops.ClearShop();await vm.ActivateAsync();
        await vm.ScanShopAsync(ShopPaymentEntryCode.Create(2));
        Assert.AreEqual(2,vm.SelectedShop.Id);Assert.HasCount(1,vm.Checkouts);Assert.AreEqual(2,vm.Checkouts[0].ShopId);
        Assert.AreEqual(0,api.MemberShop);Assert.IsNull(shops.CurrentShopId);Assert.Contains("店铺码",vm.ShopSelectionHint);vm.Stop();
    }

    [TestMethod]
    public async Task ScanningOnlyChangesCheckoutShopAndNeverTrustsForeignQr()
    {
        var (vm,_,shops,api)=Create();await vm.ActivateAsync();
        await vm.ScanShopAsync(ShopPaymentEntryCode.Create(2));Assert.AreEqual(2,vm.SelectedShop.Id);Assert.AreEqual(1,shops.CurrentShopId);
        await vm.ScanShopAsync("https://evil.test/pay?shopId=2");Assert.AreEqual(2,vm.SelectedShop.Id);Assert.Contains("不是",vm.Message);
        Assert.AreEqual(0,api.MemberShop);vm.Stop();
    }

    [TestMethod]
    public async Task PosChoosesCheckoutShopWithoutChangingCustomerBrowsingShop()
    {
        var (vm,_,shops,api)=Create();await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);
        api.Notices=[new(2,Guid.NewGuid(),DateTimeOffset.UtcNow.AddMinutes(10))];await vm.RefreshCommand.ExecuteAsync(null);
        Assert.AreEqual(2,vm.SelectedShop.Id);Assert.AreEqual(1,shops.CurrentShopId);Assert.HasCount(1,vm.Checkouts);
        Assert.AreEqual(2,vm.Checkouts[0].ShopId);Assert.AreEqual(0,api.MemberShop);vm.Stop();
    }

    [TestMethod]
    public async Task ScannedShopMustExistInCurrentBackendDirectory()
    {
        var (vm,_,shops,_)=Create();shops.ClearShop();await vm.ActivateAsync();
        await vm.ScanShopAsync(ShopPaymentEntryCode.Create(999));Assert.IsNull(vm.SelectedShop);Assert.IsEmpty(vm.Checkouts);Assert.Contains("不可访问",vm.Message);vm.Stop();
    }

    [TestMethod]
    public async Task LeavingShopKeepsRecentChoiceButAccountChangeClearsHistory()
    {
        var (vm,customers,shops,_)=Create();shops.ClearShop();
        customers.TrySetShop(customers.Current.Scope,Shop(2));customers.TrySetShop(customers.Current.Scope,null);
        await vm.ActivateAsync();
        Assert.AreEqual(2,vm.SelectedShop.Id);Assert.IsTrue(vm.CanChooseShop);Assert.Contains("最近",vm.ShopSelectionHint);vm.Stop();
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="other",PreferredUsername="other"});
        Assert.IsEmpty(customers.RecentShops);
        await vm.ActivateAsync();Assert.IsNull(vm.SelectedShop);vm.Stop();
    }

    [TestMethod]
    public async Task NearbyPreselectionAndSearchDoNotChangeGlobalShop()
    {
        var (vm,customers,shops,api)=Create();shops.ClearShop();customers.Location=new(30,120);
        api.Entries=[Shop(1) with{Latitude=40,Longitude=120},Shop(2) with{Latitude=30.001,Longitude=120},Shop(3) with{Address="测试街"}];
        await vm.ActivateAsync();Assert.AreEqual(2,vm.SelectedShop.Id);Assert.Contains("定位",vm.ShopSelectionHint);
        Assert.HasCount(1,vm.ShopChoices);Assert.AreEqual(2,vm.ShopChoices[0].Shop.Id);
        vm.ShopSearch="测试街";Assert.HasCount(1,vm.ShopChoices);Assert.AreEqual(3,vm.ShopChoices[0].Shop.Id);
        vm.ChooseShop(vm.ShopChoices[0].Shop);Assert.AreEqual(3,vm.SelectedShop.Id);Assert.IsNull(shops.CurrentShopId);
        vm.ShopSearch="不存在";Assert.IsEmpty(vm.ShopChoices);vm.Stop();
    }

    [TestMethod]
    public async Task RecentShopOutranksNearbyButUnavailableHistoryIsNotSelected()
    {
        var (vm,customers,shops,api)=Create();shops.ClearShop();customers.Location=new(30,120);
        customers.TrySetShop(customers.Current.Scope,Shop(1));customers.TrySetShop(customers.Current.Scope,null);
        api.Entries=[Shop(1),Shop(2) with{Latitude=30.001,Longitude=120}];
        await vm.ActivateAsync();Assert.AreEqual(1,vm.SelectedShop.Id);vm.Stop();
        api.Entries=[Shop(2) with{Latitude=30.001,Longitude=120},Shop(3)];
        await vm.ActivateAsync();Assert.AreEqual(2,vm.SelectedShop.Id);vm.Stop();
    }

    [TestMethod]
    public async Task DistantStoresAreNotAutomaticallySelectedAndSwitchingClearsMemberCode()
    {
        var (vm,customers,shops,api)=Create();shops.ClearShop();customers.Location=new(30,120);
        api.Entries=[Shop(1) with{Latitude=40,Longitude=120},Shop(2)];
        await vm.ActivateAsync();Assert.IsNull(vm.SelectedShop);Assert.IsFalse(vm.IsChoosingShop);
        Assert.IsEmpty(vm.ShopChoices);
        vm.ChooseShop(api.Entries[0]);await vm.JoinShopCommand.ExecuteAsync(null);Assert.IsTrue(vm.HasMember);
        vm.ChooseShop(api.Entries[1]);Assert.IsFalse(vm.HasMember);Assert.IsEmpty(vm.Checkouts);vm.Stop();
    }

    [TestMethod]
    public async Task RefundPointDebtIsNotPresentedAsSpendablePoints()
    {
        var (vm,_,_,api)=Create();api.MemberBalance=-5;
        await vm.ActivateAsync();await vm.JoinShopCommand.ExecuteAsync(null);
        Assert.Contains("积分欠额 5",vm.MemberSummary);vm.Stop();
    }

    [TestMethod]
    public async Task LateMemberReplyCannotReappearAfterAccountChange()
    {
        var (vm,customers,_,api)=Create();await vm.ActivateAsync();
        api.Delayed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading=vm.JoinShopCommand.ExecuteAsync(null);
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="customer-b",PreferredUsername="customer-b"});
        api.Delayed.SetResult(new("M-0123456789ABCDEF0123456789ABCD"));await loading;
        Assert.IsFalse(vm.HasMember);Assert.IsEmpty(vm.Checkouts);Assert.IsFalse(vm.CanShowCode);vm.Stop();
    }

    [TestMethod]
    public async Task ShopChangeClearsQrAndPreviewsAndCannotConfirmOldCheckout()
    {
        var (vm,_,shops,api)=Create();await vm.ActivateAsync();await vm.ShowCodeCommand.ExecuteAsync(null);
        var previous=vm.Checkouts[0];await shops.SetShopAsync(2);
        Assert.IsFalse(vm.HasMember);Assert.IsEmpty(vm.Checkouts);
        await vm.DecideAsync(previous,true);Assert.AreEqual(0,api.Decisions);vm.Stop();
    }

    private static (PosMemberCheckoutViewModel,CustomerContext,Shops,Backend) Create()
    {
        var customers=new CustomerContext();customers.TrySetIdentity(customers.Current.Scope,new(){UserId="customer-a",PreferredUsername="customer-a"});
        var shops=new Shops();var api=new Backend();return(new(api,customers,shops),customers,shops,api);
    }
    private sealed class Shops:IShopContext
    {
        public int? CurrentShopId=>CurrentShop?.Id;
        public ShopDirectoryEntry? CurrentShop{get;private set;}=Shop(1);
        public event EventHandler? ShopChanged;
        public Task SetShopAsync(int shop){CurrentShop=Shop(shop);ShopChanged?.Invoke(this,EventArgs.Empty);return Task.CompletedTask;}
        public void ClearShop(){CurrentShop=null;ShopChanged?.Invoke(this,EventArgs.Empty);}
    }
    private static ShopDirectoryEntry Shop(int id)=>new(id,"店铺"+id,"","",false);
    private sealed class Backend:IPosMemberCheckoutService
    {
        public int Calls,MemberShop,Decisions,Reports;
        public bool DecisionFailure,Expired,ExtraPreview;
        public TaskCompletionSource? DecisionDelay;
        private readonly Dictionary<int,Guid> _keys=new(){{1,Guid.NewGuid()},{2,Guid.NewGuid()}};
        private readonly HashSet<Guid> _confirmed=[];
        public int HistoryCalls;
        public ShopMemberConsumptionPlan? Plan;
        public TaskCompletionSource<CustomerConsumptionPage>? HistoryDelay;
        public Task<ShopMemberConsumptionPlan> ConsumptionPlanAsync(int shop,CancellationToken ct)=>Task.FromResult(Plan??new(shop,false,"","",0));
        public Task<CustomerConsumptionPage> ConsumptionHistoryAsync(int shop,int page,CancellationToken ct)
        {HistoryCalls++;return HistoryDelay?.Task??Task.FromResult(new CustomerConsumptionPage(shop,"店铺"+shop,page,20,0,[]));}
        public long MemberBalance;
        public TaskCompletionSource<PosMemberIdentity>? Delayed;
        public PlatformMemberNotice[] Notices=[];
        public string CheckoutState="PendingCustomer";
        public Task<PlatformMemberState> PlatformMemberAsync(bool issue,CancellationToken ct)=>Task.FromResult(new PlatformMemberState("P-0123456789ABCDEF0123456789ABCDEF",DateTimeOffset.UtcNow.AddMinutes(5),Notices));
        public List<ShopDirectoryEntry> Entries=[Shop(1),Shop(2)];
        public Task<List<ShopDirectoryEntry>> ShopsAsync(CancellationToken ct){Calls++;return Task.FromResult(Entries);}
        public Task<PosMemberIdentity> MemberAsync(int shop,CancellationToken ct)
        {Calls++;MemberShop=shop;return Delayed?.Task??Task.FromResult(new PosMemberIdentity("M-0123456789ABCDEF0123456789ABCD",MemberBalance));}
        public Task<PosCustomerCheckout[]> CheckoutsAsync(int shop,CancellationToken ct)
        {
            Calls++;
            var rows=new[]{Row(1),Row(2)}.Select(x=>x with{CheckoutKey=Notices.FirstOrDefault(n=>n.ShopId==x.ShopId)?.CheckoutKey??_keys[x.ShopId]})
                .Select(x=>x with{State=CheckoutState=="PendingCustomer"&&_confirmed.Contains(x.CheckoutKey)?"CustomerConfirmed":CheckoutState,
                    ExpiresOnUtc=Expired?DateTime.UtcNow.AddMinutes(-1):x.ExpiresOnUtc}).ToList();
            if(ExtraPreview)rows.Add(Row(shop));
            return Task.FromResult(rows.ToArray());
        }
        public async Task<PosCustomerCheckout> DecideAsync(int shop,Guid key,bool confirm,CancellationToken ct)
        {Decisions++;if(DecisionDelay is not null)await DecisionDelay.Task;if(DecisionFailure)throw new HttpRequestException("offline");_confirmed.Add(key);return Row(shop) with{CheckoutKey=key,State="CustomerConfirmed"};}
        public Task<PosCustomerCheckout> ReportAsync(int shop,Guid key,PosCheckoutPaymentReport report,CancellationToken ct)
        {Reports++;return Task.FromResult(Row(shop) with{CheckoutKey=key,State="CustomerReportedPaid"});}
        private static PosCustomerCheckout Row(int shop)=>new(Guid.NewGuid(),shop,"店铺"+shop,"PendingCustomer",DateTime.UtcNow,DateTime.UtcNow.AddMinutes(10),20,0,20,[new(1,"商品",2,10,20)]);
    }
    private sealed class MemoryPreferences:Microsoft.Maui.Storage.IPreferences
    {
        private readonly Dictionary<string,object> _values=[];
        public bool ContainsKey(string key,string? sharedName=null)=>_values.ContainsKey(key);
        public void Remove(string key,string? sharedName=null)=>_values.Remove(key);
        public void Clear(string? sharedName=null)=>_values.Clear();
        public void Set<T>(string key,T value,string? sharedName=null)=>_values[key]=value!;
        public T Get<T>(string key,T defaultValue,string? sharedName=null)=>_values.TryGetValue(key,out var value)?(T)value:defaultValue;
    }
}
