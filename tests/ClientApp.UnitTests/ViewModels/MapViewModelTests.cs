using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.ViewModels;
using Microsoft.Maui.Devices.Sensors;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class MapViewModelTests
{
    [TestMethod]
    public void UsesDefaultStoreLocationWhenThereAreNoBranches()
    {
        var viewModel = new MapViewModel(new MockNavigationService());
        var defaultLocation = new Location(30.0, 120.0);

        viewModel.DefaultStoreLocation = defaultLocation;

        Assert.AreSame(defaultLocation, viewModel.MapCenter);
    }

    [TestMethod]
    public void UsesFirstBranchInsteadOfDefaultStoreLocation()
    {
        var viewModel = new MapViewModel(new MockNavigationService())
        {
            DefaultStoreLocation = new Location(30.0, 120.0)
        };
        var branchLocation = new Location(31.0, 121.0);

        viewModel.Stores =
        [
            new Store
            {
                Description = "分店",
                Location = branchLocation
            }
        ];

        Assert.AreSame(branchLocation, viewModel.MapCenter);
    }

    [TestMethod]
    public async Task LoadNearbyPopulatesShopsAndStores()
    {
        var nearby = new FakeNearbyShopService
        {
            Page = new NearbyShopPage(2, [Shop(1, 500), Shop(2, 200)])
        };
        var viewModel = new MapViewModel(new MockNavigationService(), nearby)
        {
            CurrentLocation = new Location(30.25, 120.16)
        };

        await viewModel.LoadNearbyCommand.ExecuteAsync(null);

        Assert.AreEqual(1, nearby.Calls);
        Assert.AreEqual(2, viewModel.Total);
        Assert.AreEqual(2, viewModel.NearbyShops.Count);
        Assert.AreEqual(2, viewModel.NearbyShops[0].Id);
        Assert.AreEqual(2, viewModel.Stores.Count());
        Assert.IsFalse(viewModel.IsLoading);
        Assert.IsFalse(viewModel.HasError);
        Assert.AreEqual(30.25, nearby.LastLatitude, 1e-9);
        Assert.AreEqual(120.16, nearby.LastLongitude, 1e-9);
        Assert.AreEqual(1000, nearby.LastRadius);
    }

    [TestMethod]
    public async Task NearbyMapUsesContextLocationWithOrWithoutASignedInCustomer()
    {
        var identity = new IdentityMockService();
        var context = new CustomerContext(new MockSettingsService())
        {
            Location = new CustomerContext.DeviceLocation(40.72, 120.86)
        };
        var nearby = new FakeNearbyShopService { Page = new NearbyShopPage(1, [Shop(1, 100)]) };
        var viewModel = new MapViewModel(new MockNavigationService(), nearby, identity, customers: context);

        await viewModel.InitializeAsync();
        Assert.AreEqual(1, nearby.Calls);
        Assert.IsTrue(nearby.LastPublicListing);
        Assert.IsFalse(viewModel.HasError);
        Assert.AreEqual(40.72, nearby.LastLatitude, 1e-9);
        Assert.AreEqual(120.86, viewModel.MapCenter!.Longitude, 1e-9);
        Assert.AreEqual(1000, context.Nearby!.RadiusMeters);
        Assert.AreEqual(1, context.Nearby.Total);
        Assert.HasCount(1, viewModel.NearbyShops);

        await identity.SignInAsync();
        context.TrySetIdentity(context.Current.Scope, await identity.GetUserInfoAsync());
        await viewModel.InitializeAsync();
        Assert.AreEqual(2, nearby.Calls);
        Assert.IsFalse(nearby.LastPublicListing);

        context.Clear();
        await viewModel.InitializeAsync();
        Assert.AreEqual(3, nearby.Calls);
        Assert.IsTrue(nearby.LastPublicListing);
        Assert.AreEqual(120.86, nearby.LastLongitude, 1e-9);
    }

    [TestMethod]
    public async Task RadiusChangeReloadsAroundSameCenter()
    {
        var nearby = new FakeNearbyShopService { Page = new NearbyShopPage(0, []) };
        var viewModel = new MapViewModel(new MockNavigationService(), nearby)
        {
            CurrentLocation = new Location(30.25, 120.16)
        };

        await viewModel.LoadNearbyCommand.ExecuteAsync(null);
        await viewModel.SetRadiusCommand.ExecuteAsync(200);

        Assert.AreEqual(2, nearby.Calls);
        Assert.AreEqual(200, nearby.LastRadius);
        Assert.AreEqual(30.25, nearby.LastLatitude, 1e-9);
        Assert.AreEqual(120.16, nearby.LastLongitude, 1e-9);
        Assert.AreEqual(200, viewModel.RadiusMeters);
    }

    [TestMethod]
    public async Task SortChangeReordersWithoutRequest()
    {
        var nearby = new FakeNearbyShopService
        {
            Page = new NearbyShopPage(2,
            [
                Shop(1, 500, rating: 4.0m),
                Shop(2, 200, rating: 4.9m)
            ])
        };
        var viewModel = new MapViewModel(new MockNavigationService(), nearby)
        {
            CurrentLocation = new Location(30.25, 120.16)
        };

        await viewModel.LoadNearbyCommand.ExecuteAsync(null);
        var callsBeforeSort = nearby.Calls;

        viewModel.SetSortCommand.Execute(NearbySort.Rating);

        Assert.AreEqual(callsBeforeSort, nearby.Calls);
        Assert.AreEqual(2, viewModel.NearbyShops[0].Id);
        Assert.AreEqual(2, viewModel.Stores.Count());
    }

    [TestMethod]
    public async Task FailureSetsErrorAndRetryRecovers()
    {
        var nearby = new FakeNearbyShopService
        {
            Fail = new InvalidOperationException("网络错误")
        };
        var viewModel = new MapViewModel(new MockNavigationService(), nearby)
        {
            CurrentLocation = new Location(30.25, 120.16)
        };

        await viewModel.LoadNearbyCommand.ExecuteAsync(null);

        Assert.IsTrue(viewModel.HasError);
        Assert.AreEqual("网络错误", viewModel.Error);

        nearby.Fail = null;
        nearby.Page = new NearbyShopPage(1, [Shop(1, 100)]);
        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.IsFalse(viewModel.HasError);
        Assert.AreEqual(1, viewModel.NearbyShops.Count);
    }

    [TestMethod]
    public async Task SelectShopSetsSelection()
    {
        var nearby = new FakeNearbyShopService
        {
            Page = new NearbyShopPage(2, [Shop(1, 500), Shop(2, 200)])
        };
        var viewModel = new MapViewModel(new MockNavigationService(), nearby)
        {
            CurrentLocation = new Location(30.25, 120.16)
        };

        await viewModel.LoadNearbyCommand.ExecuteAsync(null);
        var selected = viewModel.NearbyShops[1];
        viewModel.SelectShopCommand.Execute(selected);

        Assert.AreSame(selected, viewModel.SelectedShop);
    }

    [TestMethod]
    public void ManualRegionCommandRaisesEvent()
    {
        var viewModel = new MapViewModel(new MockNavigationService());
        var raised = false;
        viewModel.ManualRegionRequested += (_, _) => raised = true;

        viewModel.ChooseRegionManuallyCommand.Execute(null);

        Assert.IsTrue(raised);
    }

    [TestMethod]
    public async Task EmptyNearbyPageLeavesNoShopsOrError()
    {
        var viewModel = new MapViewModel(new MockNavigationService(), new FakeNearbyShopService());

        await viewModel.LoadNearbyCommand.ExecuteAsync(null);

        Assert.IsFalse(viewModel.HasShops);
        Assert.IsFalse(viewModel.IsLoading);
        Assert.IsFalse(viewModel.HasError);
    }

    [TestMethod]
    public async Task SupersededQueryCannotOverwriteNewerResults()
    {
        var pending = new TaskCompletionSource<NearbyShopPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstToken = CancellationToken.None;
        var nearby = new FakeNearbyShopService
        {
            OnRequest = (call, token) =>
            {
                if (call == 1)
                {
                    firstToken = token;
                    return pending.Task;
                }

                return Task.FromResult(new NearbyShopPage(1, [Shop(2, 200)]));
            }
        };
        var viewModel = new MapViewModel(new MockNavigationService(), nearby);

        var previous = viewModel.LoadNearbyCommand.ExecuteAsync(null);
        Assert.IsTrue(viewModel.IsLoading);
        await viewModel.SetRadiusCommand.ExecuteAsync(200);

        Assert.IsTrue(firstToken.IsCancellationRequested);
        pending.SetResult(new NearbyShopPage(1, [Shop(1, 100)]));
        await previous;

        Assert.HasCount(1, viewModel.NearbyShops);
        Assert.AreEqual(2, viewModel.NearbyShops[0].Id);
        Assert.IsFalse(viewModel.IsLoading);
        Assert.IsFalse(viewModel.HasError);
    }

    private static NearbyShop Shop(int id, int distanceMeters, decimal? rating = null)
        => new(id, $"店{id}", "分类", "地址", 30.25, 120.16, distanceMeters, rating,
            true, 3000, false, null);

    [TestMethod]
    public async Task TenPinSelectionsReusePreviewAndOpenProductWithBothRouteKeys()
    {
        var navigation = new PreviewNavigation();
        var nearby = new FakeNearbyShopService { Page = new NearbyShopPage(10, Enumerable.Range(1, 10).Select(id => Shop(id, id * 50)).ToArray()) };
        var featured = new PreviewProducts();
        var vm = new MapViewModel(navigation, nearby, featured: featured);
        await vm.InitializeAsync();
        for (var id = 1; id <= 10; id++)
        {
            Assert.IsNotNull(vm.SelectPin(id));
            Assert.AreEqual(id, vm.SelectedShop?.Id);
            Assert.IsTrue(vm.HasSelectedShop);
        }
        Assert.AreEqual(0, featured.Calls);
        Assert.AreEqual(1, nearby.Calls);
        await vm.OpenFeaturedCommand.ExecuteAsync(null);
        Assert.HasCount(6, vm.FeaturedRows);
        Assert.IsTrue(vm.FeaturedOpen);
        Assert.IsTrue(vm.HasFeaturedProducts);
        Assert.IsNull(navigation.Route);
        vm.CloseFeaturedCommand.Execute(null);
        Assert.IsFalse(vm.FeaturedOpen);
        Assert.IsTrue(vm.HasSelectedShop);
        await vm.OpenFeaturedCommand.ExecuteAsync(null);
        await vm.OpenFeaturedProductCommand.ExecuteAsync(vm.FeaturedRows[0]);
        Assert.AreEqual("//Main/Catalog", navigation.Route);
        Assert.AreEqual(10, navigation.Query!["shopId"]);
        Assert.AreEqual(1, navigation.Query["productId"]);
        vm.ClearShopCommand.Execute(null);
        Assert.IsFalse(vm.HasSelectedShop);
        Assert.IsFalse(vm.FeaturedOpen);
    }

    [TestMethod]
    public async Task EmptyAndFailedRecommendationsLeaveShopCardUsable()
    {
        var navigation = new PreviewNavigation();
        var featured = new PreviewProducts { Items = [] };
        var vm = new MapViewModel(navigation, featured: featured);
        vm.SelectShopCommand.Execute(Shop(1, 100));
        await vm.OpenFeaturedCommand.ExecuteAsync(null);
        Assert.AreEqual("暂无推荐。", vm.FeaturedStatus);
        Assert.IsTrue(vm.HasSelectedShop);

        vm.SelectShopCommand.Execute(Shop(2, 150));
        featured.Fail = new HttpRequestException("failed");
        await vm.OpenFeaturedCommand.ExecuteAsync(null);
        Assert.AreEqual("推荐商品暂不可用。", vm.FeaturedStatus);
        Assert.IsTrue(vm.HasSelectedShop);
        Assert.IsFalse(vm.HasFeaturedProducts);
        Assert.IsNull(navigation.Route);
        vm.ClearShopCommand.Execute(null);
        Assert.IsFalse(vm.FeaturedOpen);
        Assert.IsFalse(vm.HasSelectedShop);
    }

    [TestMethod]
    public async Task QuotaReplySuppressesAutomaticRequestsButPermitsOneExplicitRequest()
    {
        var nearby = new FakeNearbyShopService { Fail = new QuotaExceededException(DateTimeOffset.UtcNow.AddHours(1)) };
        var vm = new MapViewModel(new MockNavigationService(), nearby);
        await vm.InitializeAsync();
        Assert.AreEqual(QuotaService.UpgradeMessage, vm.Error);
        vm.SetVisible(false);
        vm.SetVisible(true);
        await vm.InitializeAsync();
        await vm.CameraIdleAsync(31, 121);
        await vm.SetRadiusCommand.ExecuteAsync(2000);
        Assert.AreEqual(1, nearby.Calls);
        Assert.AreEqual("", vm.QuotaHint);
        nearby.Fail = null;
        await vm.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(2, nearby.Calls);
        Assert.IsFalse(vm.HasError);
    }

    private sealed class PreviewNavigation : INavigationService
    {
        internal string? Route { get; private set; }
        internal IDictionary<string, object>? Query { get; private set; }
        public Task InitializeAsync() => Task.CompletedTask;
        public void SetAuthenticationState(bool isAuthenticated) { }
        public Task PopAsync() => Task.CompletedTask;
        public Task NavigateToAsync(string route, IDictionary<string, object>? routeParameters = null)
        {
            Route = route;
            Query = routeParameters;
            return Task.CompletedTask;
        }
    }

    private sealed class PreviewProducts : IFeaturedProductService
    {
        internal int Calls { get; private set; }
        internal Exception? Fail { get; set; }
        internal FeaturedProduct[] Items { get; set; } = Enumerable.Range(1, 8)
            .Select(id => new FeaturedProduct(id, $"推荐 {id}", id, "CNY", "")).ToArray();

        public Task<FeaturedProduct[]> GetFeaturedAsync(int shopId, CancellationToken ct)
        {
            Calls++;
            return Fail is { } error ? Task.FromException<FeaturedProduct[]>(error) : Task.FromResult(Items);
        }

        public Task<byte[]?> GetFeaturedPhotoAsync(int shopId, FeaturedProduct product, CancellationToken ct) =>
            Task.FromResult<byte[]?>(null);
    }

    [TestMethod]
    public async Task CameraBurstDebouncesAndReopensUseCachedFirstPage()
    {
        var nearby = new FakeNearbyShopService { Page = new NearbyShopPage(1, [Shop(1, 100)]) };
        var vm = new MapViewModel(new MockNavigationService(), nearby);
        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => vm.CameraIdleAsync(30.25, 120.10 + i * 0.001)));
        Assert.AreEqual(1, nearby.Calls);
        Assert.AreEqual(120.149, nearby.LastLongitude, 1e-9);

        for (var i = 0; i < 10; i++)
        {
            vm.SetVisible(false);
            await vm.InitializeAsync();
            vm.SetVisible(true);
            await vm.InitializeAsync();
        }
        Assert.AreEqual(1, nearby.Calls);
    }

    [TestMethod]
    public async Task SameKeyCoalescesAndNextPageAppends()
    {
        var first = new TaskCompletionSource<NearbyShopPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var nearby = new FakeNearbyShopService
        {
            OnRequest = (call, _) => call == 1 ? first.Task : Task.FromResult(new NearbyShopPage(21, [Shop(21, 210)]))
        };
        var vm = new MapViewModel(new MockNavigationService(), nearby);
        var loading = vm.InitializeAsync();
        await vm.InitializeAsync();
        Assert.AreEqual(1, nearby.Calls);
        first.SetResult(new NearbyShopPage(21, Enumerable.Range(1, 20).Select(i => Shop(i, i * 10)).ToArray()));
        await loading;
        Assert.AreEqual(20, vm.NearbyShops.Count);
        await vm.LoadMoreCommand.ExecuteAsync(null);
        Assert.AreEqual(20, nearby.LastSkip);
        Assert.AreEqual(21, vm.NearbyShops.Count);
    }

    private sealed class FakeNearbyShopService : INearbyShopService
    {
        public int Calls { get; private set; }

        public double LastLatitude { get; private set; }

        public double LastLongitude { get; private set; }

        public int LastRadius { get; private set; }
        public int LastSkip { get; private set; }
        public bool LastPublicListing { get; private set; }

        public NearbyShopPage Page { get; set; } = new(0, []);

        public Exception? Fail { get; set; }

        public Func<int, CancellationToken, Task<NearbyShopPage>>? OnRequest { get; init; }

        public Task<NearbyShopPage> GetNearbyAsync(double latitude, double longitude, int radiusMeters,
            string? category, NearbySort sort, int take, int skip, CancellationToken cancellationToken, bool publicListing = false)
        {
            Calls++;
            LastLatitude = latitude;
            LastLongitude = longitude;
            LastRadius = radiusMeters;
            LastSkip = skip;
            LastPublicListing = publicListing;
            if (Fail is not null)
            {
                throw Fail;
            }

            return OnRequest?.Invoke(Calls, cancellationToken) ?? Task.FromResult(Page);
        }
    }
}
