using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class ShopApplicationStatusViewModelTests
{
    [TestMethod]
    public async Task NoApplicationShowsApplyEntryAndOpensForm()
    {
        var navigation = new StatusNavigation();
        var vm = Create(new StatusService(), navigation);
        await vm.InitializeAsync();
        Assert.AreEqual("申请自己的店铺", vm.EntryTitle);
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.AreEqual("ShopApplication", navigation.Route);
    }

    [TestMethod]
    [DataRow((byte)0)]
    [DataRow((byte)1)]
    [DataRow((byte)2)]
    [DataRow((byte)3)]
    public async Task AnyApplicationShowsMyApplicationsAndOpensResults(byte state)
    {
        var service = new StatusService { Rows = new() { Application(state) } };
        var navigation = new StatusNavigation();
        var vm = Create(service, navigation);
        await vm.InitializeAsync();
        Assert.AreEqual("我的申请", vm.EntryTitle);
        Assert.AreEqual(state == 3, vm.CanApplyAgain);
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.AreEqual("ShopApplicationResult", navigation.Route);
    }

    [TestMethod]
    public async Task RejectedResultCanOpenReapplicationWithReturnRoute()
    {
        var navigation = new StatusNavigation();
        var vm = Create(new StatusService { Rows = new() { Application(3) } }, navigation);
        await vm.InitializeAsync();
        await vm.ApplyAgainCommand.ExecuteAsync(null);
        Assert.AreEqual("ShopApplication", navigation.Route);
        Assert.IsNotNull(navigation.Parameters);
        var returnToResults = (bool)navigation.Parameters["returnToResults"];
        Assert.IsTrue(returnToResults);
    }

    [TestMethod]
    public async Task FailedInitialQueryDoesNotTreatUnknownStatusAsNoApplication()
    {
        var navigation = new StatusNavigation();
        var vm = Create(new StatusService { Fail = true }, navigation);
        await vm.InitializeAsync();
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.HasLoaded);
        Assert.IsNull(navigation.Route);
        Assert.IsFalse(string.IsNullOrWhiteSpace(vm.Message));
    }

    [TestMethod]
    public async Task RefreshUpdatesApprovalAndProvisioningResults()
    {
        var application = Application(0);
        var service = new StatusService { Rows = new() { application } };
        var vm = Create(service, new StatusNavigation());
        await vm.InitializeAsync();
        service.Rows = new() { application with { Status = 2, ShopId = 12, DatabaseProvisioningStatus = 2, DatabaseName = "shop12" } };
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.AreEqual((byte)2, vm.Applications[0].Status);
        Assert.AreEqual("shop12", vm.Applications[0].DatabaseName);
        Assert.AreEqual("我的申请", vm.EntryTitle);
    }

    [TestMethod]
    public async Task SwitchingAccountClearsPreviousApplications()
    {
        var environment = new ApplicationStatusTestEnvironment();
        var service = new StatusService { Rows = new() { Application(0) } };
        var vm = new ShopApplicationStatusViewModel(service, environment, new StatusNavigation());
        await vm.InitializeAsync();
        environment.Identity.User = Guest();
        vm.ResetForUser(environment.Identity.User);
        Assert.IsEmpty(vm.Applications);
        Assert.AreEqual("申请自己的店铺", vm.EntryTitle);
        await vm.InitializeAsync();
        Assert.AreEqual(1, service.Queries);
    }

    [TestMethod]
    public async Task InFlightPreviousAccountResponseCannotRestoreItsHistory()
    {
        var response = new TaskCompletionSource<List<ShopApplicationSummary>>();
        var service = new StatusService { Handler = _ => response.Task };
        var environment = new ApplicationStatusTestEnvironment();
        var vm = new ShopApplicationStatusViewModel(service, environment, new StatusNavigation());
        var load = vm.InitializeAsync();
        environment.Identity.User = Guest();
        vm.ResetForUser(environment.Identity.User);
        response.SetResult(new() { Application(0) });
        await load;
        Assert.IsEmpty(vm.Applications);
        Assert.IsFalse(vm.IsWorking);
        Assert.AreEqual("申请自己的店铺", vm.EntryTitle);
    }

    private static ShopApplicationStatusViewModel Create(StatusService service, StatusNavigation navigation)
        => new(service, new ApplicationStatusTestEnvironment(), navigation);
    private static ShopApplicationSummary Application(byte state) => new(Guid.NewGuid(), "applicant", "测试店", "联系人", "123", "说明",
        state, null, null, null, DateTime.UtcNow, null, null, null);
    private static UserInfo Guest() => new() { UserId = "other-guest", IsGuest = true, Roles = new[] { "Guests" } };

    private sealed class StatusService : IShopApplicationService
    {
        public Task<ShopApplicationCheckResult> CheckApplicationAsync(ShopApplicationCheckRequest request,CancellationToken ct)=>Task.FromResult(new ShopApplicationCheckResult([]));
        public Task<ShopApplicationDraft> GetDraftAsync(CancellationToken ct) => Task.FromResult(new ShopApplicationDraft(0,null,null));
        public Task<ShopApplicationDraft> SaveDraftAsync(SaveShopApplicationDraftRequest request,CancellationToken ct) => throw new NotSupportedException();
        public Task<ShopApplicationFile> GetAgreementArchiveAsync(Guid id,string kind,CancellationToken ct) => throw new NotSupportedException();
        public Task<ShopApplicationImage> GetApplicationImageAsync(Guid id,string kind,CancellationToken ct) => throw new NotSupportedException();
        public Task<ShopApplicationOptions> GetOptionsAsync(CancellationToken ct) => Task.FromResult(new ShopApplicationOptions([],"template-v1","协议模板"));
        public string PublicUrl(string path) => throw new NotSupportedException();
        public Task<string> UploadAgreementAsync(UploadShopAgreementRequest request,CancellationToken ct) => throw new NotSupportedException();
        public List<ShopApplicationSummary> Rows { get; set; } = new();
        public bool Fail { get; init; }
        public int Queries { get; private set; }
        public Func<CancellationToken, Task<List<ShopApplicationSummary>>>? Handler { get; init; }
        public Task<List<ShopApplicationSummary>> GetApplicationsAsync(bool forReview, CancellationToken ct)
        {
            Assert.IsFalse(forReview);
            Queries++;
            if (Fail) throw new HttpRequestException("offline");
            return Handler?.Invoke(ct) ?? Task.FromResult(Rows);
        }
        public Task<ShopApplicationSummary> SubmitApplicationAsync(SubmitShopApplicationRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<ShopApplicationSummary> ReviewApplicationAsync(Guid id, ReviewShopApplicationRequest request, bool approve, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class StatusNavigation : INavigationService
    {
        public string? Route { get; private set; }
        public IDictionary<string, object>? Parameters { get; private set; }
        public Task InitializeAsync() => Task.CompletedTask;
        public void SetAuthenticationState(bool value) { }
        public Task PopAsync() => Task.CompletedTask;
        public Task NavigateToAsync(string route, IDictionary<string, object>? routeParameters = null)
        { Route = route; Parameters = routeParameters; return Task.CompletedTask; }
    }
}

internal sealed class ApplicationStatusTestEnvironment : IAppEnvironmentService
{
    public ApplicationStatusTestIdentity Identity { get; } = new();
    public IIdentityService IdentityService => Identity;
    public IBasketService BasketService => throw new NotSupportedException();
    public ICatalogService CatalogService => throw new NotSupportedException();
    public IOrderService OrderService => throw new NotSupportedException();
    public void UpdateDependencies(bool useMockServices) { }
}

internal sealed class ApplicationStatusTestIdentity : IIdentityService
{
    public UserInfo User { get; set; } = new() { UserId = "applicant", PreferredUsername = "applicant", Roles = new[] { "Registered" } };
    public bool HasRegisteredAccountForMachine => true;
    public void MarkRegisteredAccountForMachine() { }
    public Task<bool> SignInAsync() => Task.FromResult(true);
    public Task<bool> SignInAsync(string userName, string password) => SignInAsync();
    public Task<bool> SignOutAsync() => Task.FromResult(true);
    public Task<UserInfo> GetUserInfoAsync() => Task.FromResult(User);
    public Task RefreshSessionAsync() => Task.CompletedTask;
    public Task<string> GetAuthTokenAsync() => Task.FromResult("test");
    public Task<bool> SendHeartbeatAsync(string? errorReport = null, CancellationToken cancellationToken = default) => Task.FromResult(true);
}
