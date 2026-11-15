using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class PlatformShopManagementTests
{
    [TestMethod]
    public async Task DisableRequiresReasonAndSavesSelectedStatusWithCurrentRevision()
    {
        var service = new FakeService();
        var vm = new PlatformShopDetailViewModel(service, new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 12 });
        await vm.InitializeAsync();
        vm.SelectedStatusIndex = 1;
        Assert.IsTrue(vm.ShowDisabledReason);
        await vm.SubmitStatusCommand.ExecuteAsync(null);
        Assert.IsNull(service.StatusRequest);
        Assert.AreEqual("请填写停用原因。", vm.ErrorMessage);
        vm.DisabledReason = " 暂停经营 ";
        await vm.SubmitStatusCommand.ExecuteAsync(null);
        Assert.IsTrue(service.StatusRequest!.IsDisabled);
        Assert.AreEqual("暂停经营", service.StatusRequest.Reason);
        Assert.AreEqual("已停用", vm.Shop.StatusText);
        Assert.IsFalse(string.IsNullOrWhiteSpace(vm.Message));
        vm.SelectedStatusIndex = 0;
        await vm.SubmitStatusCommand.ExecuteAsync(null);
        Assert.IsFalse(service.StatusRequest.IsDisabled);
        Assert.AreEqual(1L, service.StatusRequest.ExpectedRevision);
    }

    [TestMethod]
    public async Task ApplicationDetailsNavigateToExactApplicationAndShopDetailsKeepShopRoute()
    {
        var navigation = new CapturingNavigation();
        var vm = new PlatformShopListViewModel(new FakeService(), navigation);
        var id = Guid.NewGuid();
        await vm.OpenDetailsCommand.ExecuteAsync(new ManagedShop { ApplicationId = id, ApplicationStatus = 0 });
        Assert.AreEqual("ShopApplicationReview", navigation.Route);
        Assert.AreEqual(id, navigation.Parameters!["applicationId"]);
        await vm.OpenDetailsCommand.ExecuteAsync(new ManagedShop { Id = 12, ApplicationId = id, ApplicationStatus = 1 });
        Assert.AreEqual("PlatformShopDetail", navigation.Route);
        Assert.AreEqual(12, navigation.Parameters!["shopId"]);
    }

    [TestMethod]
    public void ApplicationStatusTakesPrecedenceOverProvisioningAndNeverClaimsPendingShopIsOpen()
    {
        Assert.AreEqual("申请中，待审核", new ManagedShop { ApplicationStatus = 0 }.StatusText);
        Assert.AreEqual("审核通过，授权待完成", new ManagedShop { Id = 12, State = 1, ApplicationStatus = 1 }.StatusText);
        Assert.AreEqual("申请未通过", new ManagedShop { ApplicationStatus = 3 }.StatusText);
        Assert.AreEqual("待店主下载安装包", new ManagedShop { Id = 12, ApplicationStatus = 2, HostingMode = "self" }.StatusText);
    }

    [TestMethod]
    public async Task RowActionsOpenSpecificReviewAndInitializationProgress()
    {
        var navigation=new CapturingNavigation();
        var vm=new PlatformShopListViewModel(new FakeService(),navigation);
        var applicationId=Guid.NewGuid();
        var pending=new ManagedShop{ApplicationId=applicationId,ApplicationStatus=0};
        Assert.AreEqual("审核",pending.PrimaryActionText);
        await vm.PrimaryActionCommand.ExecuteAsync(pending);
        Assert.AreEqual("ShopApplicationReview",navigation.Route);
        Assert.AreEqual(applicationId,navigation.Parameters!["applicationId"]);
        var authorization=pending with{Id=12,ApplicationStatus=1};
        Assert.AreEqual("继续授权",authorization.PrimaryActionText);
        await vm.PrimaryActionCommand.ExecuteAsync(authorization);
        Assert.AreEqual("ShopApplicationReview",navigation.Route);
        Assert.AreEqual(applicationId,navigation.Parameters!["applicationId"]);
        var running=new ManagedShop{Id=12,State=1,ApplicationStatus=2,DatabaseProvisioningStatus=1};
        Assert.AreEqual("查看进度",running.PrimaryActionText);
        await vm.PrimaryActionCommand.ExecuteAsync(running);
        Assert.AreEqual("ShopRegistration",navigation.Route);Assert.AreEqual(12,navigation.Parameters!["shopId"]);
    }
    [TestMethod]
    public void RowActionsReflectAvailableOperations()
    {
        var shop=new ManagedShop{Id=12,State=1,ApplicationStatus=2};
        Assert.AreEqual("初始化",shop.PrimaryActionText);
        Assert.AreEqual("重试初始化",(shop with{DatabaseProvisioningStatus=3}).PrimaryActionText);
        Assert.IsFalse((shop with{IsDisabled=true}).HasPrimaryAction);
        Assert.IsFalse((shop with{HostingMode="self"}).HasPrimaryAction);
        Assert.IsFalse((shop with{DatabaseProvisioningStatus=2,DatabaseName="ready"}).HasPrimaryAction);
        Assert.IsFalse((shop with{Id=0,ApplicationId=null,ApplicationStatus=0}).HasPrimaryAction);
    }

    private sealed class CapturingNavigation : eShop.ClientApp.Services.INavigationService
    {
        public string? Route { get; private set; }
        public IDictionary<string, object>? Parameters { get; private set; }
        public Task InitializeAsync() => Task.CompletedTask;
        public void SetAuthenticationState(bool value) { }
        public Task PopAsync() => Task.CompletedTask;
        public Task NavigateToAsync(string route, IDictionary<string, object>? routeParameters = null)
        { Route = route; Parameters = routeParameters; return Task.CompletedTask; }
    }

    [TestMethod]
    public async Task RefreshReplacesListAndFailureIsVisibleWithoutDuplicatingRows()
    {
        var service = new FakeService();
        var vm = new PlatformShopListViewModel(service, new MockNavigationService());
        await vm.InitializeAsync();
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.HasCount(1, vm.Shops);
        service.Fail = true;
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.IsFalse(string.IsNullOrWhiteSpace(vm.ErrorMessage));
        Assert.IsFalse(vm.IsLoading);
    }

    [TestMethod]
    public async Task DetailLoadsRequestedShopAndNeverRetainsPreviousShopAfterInvalidId()
    {
        var service = new FakeService();
        var vm = new PlatformShopDetailViewModel(service, new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 12 });
        await vm.InitializeAsync();
        Assert.AreEqual(12, vm.Shop.Id);
        Assert.AreEqual("店铺可用", vm.Shop.StatusText);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = "invalid" });
        await vm.InitializeAsync();
        Assert.IsNull(vm.Shop);
        Assert.IsFalse(string.IsNullOrWhiteSpace(vm.ErrorMessage));
        Assert.AreEqual(1, service.DetailCalls);
    }

    [TestMethod]
    public async Task LeavingPageCancelsLoadAndDoesNotPublishLateResult()
    {
        var service = new FakeService { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var vm = new PlatformShopListViewModel(service, new MockNavigationService());
        var load = vm.InitializeAsync();
        vm.Stop();
        service.Pending.SetResult(new List<ManagedShop> { new() { Id = 99 } });
        await load;
        Assert.IsEmpty(vm.Shops);
        Assert.AreEqual("", vm.ErrorMessage);
    }

    [TestMethod]
    public void StatusRespectsRegistrationAndIncompleteProvisioning()
    {
        Assert.AreEqual("未注册", new ManagedShop { DatabaseProvisioningStatus = 2, DatabaseName = "db" }.StatusText);
        Assert.AreEqual("初始化结果不完整", new ManagedShop { State = 1, DatabaseProvisioningStatus = 2 }.StatusText);
        Assert.AreEqual("初始化失败（点击重试）", new ManagedShop { State = 1, DatabaseProvisioningStatus = 3 }.StatusText);
    }

    private sealed class FakeService : IShopManagementService
    {
        public ChangeShopStatusRequest? StatusRequest { get; private set; }
        public Task<ManagedShop> ChangeShopStatusAsync(int id, ChangeShopStatusRequest request, CancellationToken ct)
        {
            StatusRequest = request;
            return Task.FromResult(new ManagedShop { Id = id, IsDisabled = request.IsDisabled, DisabledReason = request.Reason, StatusRevision = request.ExpectedRevision + 1 });
        }
        public bool Fail { get; set; }
        public int DetailCalls { get; private set; }
        public TaskCompletionSource<List<ManagedShop>>? Pending { get; set; }
        public Task<List<ManagedShop>> GetManagedShopsAsync(CancellationToken ct)
        {
            if (Fail) throw new HttpRequestException();
            return Pending?.Task ?? Task.FromResult(new List<ManagedShop> { new() { Id = 12, Name = "店铺" } });
        }
        public Task<ManagedShop> GetManagedShopAsync(int id, CancellationToken ct)
        {
            DetailCalls++;
            return Task.FromResult(new ManagedShop { Id = id, State = 1, DatabaseProvisioningStatus = 2, DatabaseName = "shop_db" });
        }
    }
}
