using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class ShopRegistrationViewModelTests
{
    [TestMethod]
    public async Task InvalidRegistrationDoesNotCallServer()
    {
        var service = new FakeRegistrationService();
        var vm = Create(service);
        vm.OwnerGlobalPersonId = "invalid";
        await vm.RegisterCommand.ExecuteAsync(null);
        Assert.AreEqual(0, service.Registrations);
        Assert.IsFalse(string.IsNullOrEmpty(vm.ErrorMessage));
        Assert.IsTrue(vm.CanEdit);
    }

    [TestMethod]
    public async Task RegistrationLocksFormAndWaitsForExplicitProvision()
    {
        var service = new FakeRegistrationService();
        var vm = Create(service);
        await vm.RegisterCommand.ExecuteAsync(null);
        Assert.AreEqual(1, service.Registrations);
        Assert.AreEqual(0, service.Provisions);
        Assert.AreEqual(12, vm.CurrentShop.Id);
        Assert.IsFalse(vm.CanRegister);
        Assert.IsTrue(vm.CanProvision);
        Assert.AreSame(vm.CurrentShop, vm.SelectedShop);
    }

    [TestMethod]
    public async Task ProvisionQueriesUntilReadyAndCannotBeRepeated()
    {
        var service = new FakeRegistrationService();
        var vm = Create(service);
        await vm.RegisterCommand.ExecuteAsync(null);
        service.Reads.Enqueue(Shop(0)); // preflight
        service.Reads.Enqueue(Shop(2, "wjzc_shop_0000000012"));
        await vm.ProvisionCommand.ExecuteAsync(null);
        Assert.AreEqual(1, service.Provisions);
        Assert.IsTrue(vm.CurrentShop.IsReady);
        Assert.IsFalse(vm.CanProvision);
        Assert.IsFalse(vm.IsWatching);
        Assert.IsFalse(vm.IsWorking);
    }

    [TestMethod]
    public async Task FailedInitializationCanRetrySameShopWithoutRegisteringAgain()
    {
        var service = new FakeRegistrationService();
        var vm = Create(service);
        service.Shops.Add(Shop(3));
        await vm.InitializeAsync();
        vm.SelectedShop = vm.Shops[0];
        service.Reads.Enqueue(Shop(3));
        await vm.LoadShopCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.CanProvision);
        service.Reads.Enqueue(Shop(3));
        service.Reads.Enqueue(Shop(2, "wjzc_shop_0000000012"));
        await vm.ProvisionCommand.ExecuteAsync(null);
        Assert.AreEqual(0, service.Registrations);
        Assert.AreEqual(1, service.Provisions);
        Assert.AreEqual(12, vm.CurrentShop.Id);
        Assert.IsTrue(vm.CurrentShop.IsReady);
    }

    [TestMethod]
    public async Task PreflightPreventsProvisionIfAnotherAdminAlreadyCompletedIt()
    {
        var service = new FakeRegistrationService();
        var vm = Create(service);
        await vm.RegisterCommand.ExecuteAsync(null);
        service.Reads.Enqueue(Shop(2, "wjzc_shop_0000000012"));
        await vm.ProvisionCommand.ExecuteAsync(null);
        Assert.AreEqual(0, service.Provisions);
        Assert.IsTrue(vm.CurrentShop.IsReady);
    }

    [TestMethod]
    public async Task ProvisionRequestFailureKeepsRegisteredShopForRecovery()
    {
        var service = new FakeRegistrationService { FailProvision = true };
        var vm = Create(service);
        await vm.RegisterCommand.ExecuteAsync(null);
        await vm.ProvisionCommand.ExecuteAsync(null);
        Assert.AreEqual(12, vm.CurrentShop.Id);
        Assert.AreEqual(1, service.Registrations);
        Assert.IsFalse(vm.CanRegister);
        Assert.IsTrue(vm.CanQuery);
        Assert.IsFalse(string.IsNullOrEmpty(vm.ErrorMessage));
    }

    [TestMethod]
    public async Task LeavingPageCancelsPollingWhileStatusIsStillZero()
    {
        var service = new FakeRegistrationService();
        var vm = Create(service);
        await vm.RegisterCommand.ExecuteAsync(null);
        var provisioning = vm.ProvisionCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsWatching);
        vm.Stop();
        await provisioning;
        Assert.IsFalse(vm.IsWatching);
        Assert.IsFalse(vm.IsWorking);
        Assert.AreEqual(12, vm.CurrentShop.Id);
        Assert.AreEqual(1, service.Provisions);
    }

    [TestMethod]
    public void CompletedStatusWithoutDatabaseIsNotReady()
    {
        var shop = Shop(2);
        Assert.IsFalse(shop.IsReady);
        Assert.AreEqual("初始化结果不完整，请联系平台管理员", shop.StatusText);
    }

    private static ShopRegistrationViewModel Create(FakeRegistrationService service) => new(service, new MockNavigationService())
    {
        Name = "测试分店", OwnerGlobalPersonId = Guid.NewGuid().ToString(),
        ShopCategoryId = "1", StorageId = "1", AddressId = "1", Url = "test-shop"
    };

    private static PlatformShopSummary Shop(byte status, string? database = null)
        => new(12, "测试分店", 1, Guid.Empty, database, status, true);

    private sealed class FakeRegistrationService : IShopRegistrationService
    {
        public int Registrations { get; private set; }
        public int Provisions { get; private set; }
        public bool FailProvision { get; init; }
        public List<PlatformShopSummary> Shops { get; } = new();
        public Queue<PlatformShopSummary> Reads { get; } = new();
        public Task<List<PlatformShopSummary>> GetShopsAsync(CancellationToken cancellationToken) => Task.FromResult(Shops);
        public Task<PlatformShopSummary> RegisterAsync(RegisterShopRequest request, CancellationToken cancellationToken)
        {
            Registrations++;
            return Task.FromResult(Shop(0));
        }
        public Task<PlatformShopSummary> GetShopAsync(int id, CancellationToken cancellationToken)
            => Task.FromResult(Reads.Count > 0 ? Reads.Dequeue() : Shop(0));
        public Task<ShopProvisioningStart> ProvisionAsync(int id, CancellationToken cancellationToken)
        {
            Provisions++;
            if (FailProvision) throw new HttpRequestException("connection interrupted");
            return Task.FromResult(new ShopProvisioningStart(id, 0, true, "已启动"));
        }
    }
}
