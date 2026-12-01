using System.Net;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class ShopLocationTests
{
    private static (ShopLocationViewModel VM, LocationService Service, CustomerContext Customer) Create(int shop = 12)
    {
        var customer = new CustomerContext(); customer.TrySetIdentity(customer.Current.Scope, new() { UserId = "owner", PreferredUsername = "owner" });
        var service = new LocationService();
        var vm = new ShopLocationViewModel(service, service, customer, new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = shop });
        return (vm, service, customer);
    }
    [TestMethod]
    public async Task SelectedPointAndAddressSaveWithLoadedShopAndRevision()
    {
        var (vm, service, _) = Create(); await vm.InitializeAsync();
        vm.SelectPoint(30.25, 120.16); vm.Location = "新店址";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(12, service.LastShop); Assert.AreEqual(3L, service.Saved!.Revision);
        Assert.AreEqual(30.25, service.Saved.Latitude); Assert.AreEqual("新店址", service.Saved.Location);
        Assert.IsFalse(vm.IsDirty); Assert.Contains("已保存", vm.Message); vm.Stop();
    }
    [TestMethod]
    public async Task ConcurrentChangeKeepsDraftAndBlocksRetryUntilReload()
    {
        var (vm, service, _) = Create(); await vm.InitializeAsync(); vm.Location = "尚未保存";
        service.Error = new ShopOperationsRequestException(HttpStatusCode.Conflict, "stale");
        await vm.SaveCommand.ExecuteAsync(null); Assert.IsTrue(vm.NeedsReload); Assert.AreEqual("尚未保存", vm.Location);
        await vm.SaveCommand.ExecuteAsync(null); Assert.AreEqual(1, service.SaveCalls); vm.Stop();
    }
    [TestMethod]
    public async Task AccountChangeRejectsLateLoadAndMapSelection()
    {
        var (vm, service, customer) = Create(); service.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading = vm.InitializeAsync(); var version = vm.SelectionVersion;
        customer.Clear(); service.Pending.SetResult(service.Settings); await loading;
        Assert.IsFalse(vm.Ready); Assert.IsNull(vm.CurrentShop); Assert.IsFalse(vm.CanAcceptSelection(version));
        await vm.SaveCommand.ExecuteAsync(null); Assert.AreEqual(0, service.SaveCalls); vm.Stop();
    }
    [TestMethod]
    public async Task ForeignShopAndRevokedOwnershipNeverWrite()
    {
        var (foreign, service, _) = Create(13); await foreign.InitializeAsync(); Assert.IsFalse(foreign.Ready); Assert.AreEqual(0, service.GetCalls); foreign.Stop();
        var (vm, revoked, _) = Create(); await vm.InitializeAsync(); revoked.Directory.Clear(); await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(0, revoked.SaveCalls); Assert.IsFalse(vm.Ready); vm.Stop();
    }
    [TestMethod]
    public void LocationMenuIsInOwnerDecorationAndHiddenForStaff()
    {
        var menu = new AdminNavigationViewModel(); menu.ConfigureAccess(false, true);
        Assert.AreEqual("ShopLocation", menu.Select("shop-location")!.Route);
        menu.ConfigureAccess(false, true, staffOnly: true); Assert.IsNull(menu.Select("shop-location"));
        menu.ConfigureAccess(false, false); Assert.IsNull(menu.Select("shop-location"));
    }
    private sealed class LocationService : IShopLocationService, IShopWorkspaceService
    {
        public ShopLocationSettings Settings = new(Guid.NewGuid(), "旧店址", 31.2, 121.4, 3);
        public ShopLocationSettings? Saved;
        public List<ShopDirectoryEntry> Directory = [new(12, "本店", "", "", true, Role: "Owner")];
        public TaskCompletionSource<ShopLocationSettings>? Pending;
        public Exception? Error;
        public int GetCalls, SaveCalls, LastShop;
        public Task<ShopLocationSettings> GetShopLocationAsync(int shop, CancellationToken ct) { GetCalls++; return Pending?.Task ?? Task.FromResult(Settings); }
        public Task<ShopLocationSettings> SaveShopLocationAsync(int shop, ShopLocationSettings input, CancellationToken ct)
        {
            SaveCalls++; LastShop = shop; Saved = input;
            if (Error is not null) throw Error;
            return Task.FromResult(Settings = input with { Revision = input.Revision + 1 });
        }
        public string LocationMapUrl(double? lat, double? lng) => "https://example.test/shop-location.html";
        public Task<List<ShopDirectoryEntry>> GetStoreDirectoryAsync(bool owned, CancellationToken ct) => Task.FromResult(Directory);
        public Task<ShopProductPage> GetStoreProductsAsync(int shop, bool management, int page, string search, CancellationToken ct) => throw new NotSupportedException();
        public Task<ShopProduct> SaveStoreProductAsync(int shop, ShopProduct product, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteStoreProductAsync(int shop, int product, CancellationToken ct) => throw new NotSupportedException();
    }
}
