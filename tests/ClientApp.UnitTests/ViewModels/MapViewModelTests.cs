using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels;
using Microsoft.Maui.Devices.Sensors;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class MapViewModelTests
{
    [TestMethod]
    public async Task ExplicitCommunityChoiceMovesMapAndShopsPreservesGpsAndBeatsLateAutomaticCommunity()
    {
        var gate=new TaskCompletionSource<MapPlatformCommunity?>();var customers=new CustomerContext();customers.Location=new(31.23,121.47);
        var nearby=new FakeNearbyShopService();var vm=new MapViewModel(new MockNavigationService(),nearby,customers:customers,discovery:new WorkspaceDiscovery{Community=()=>gate.Task});
        var loading=vm.InitializeAsync();var choice=new MapPlatformCommunity(Guid.NewGuid(),"客户选择的小区",37.12,122.13,1000);
        await vm.SelectCommunityAsync(choice);gate.SetResult(new(Guid.NewGuid(),"迟到的自动小区",36,121,10));await loading;
        Assert.AreEqual(choice.Id,vm.CurrentCommunityId);Assert.AreEqual(choice.Name,vm.CommunityName);Assert.AreEqual(37.12,vm.MapCenter!.Latitude,1e-6);
        Assert.AreEqual(37.12,nearby.LastLatitude,1e-6);Assert.AreEqual(31.23,customers.Location.Latitude,1e-6);Assert.IsNull(customers.CurrentShop);
    }
    [TestMethod]
    public async Task ExplicitWebLocationRechecksCommunityWithoutEnteringShop()
    {
        var customers=new CustomerContext();var nearby=new FakeNearbyShopService();var calls=0;
        var discovery=new WorkspaceDiscovery{Community=()=>Task.FromResult<MapPlatformCommunity?>(
            new(Guid.NewGuid(),++calls==1?"小区甲":"小区乙",calls==1?36.85:37.1,121.74,100))};
        var vm=new MapViewModel(new MockNavigationService(),nearby,customers:customers,discovery:discovery);
        await vm.ResolveRequestedNativeLocationAsync(new Location(31.23,121.47));
        Assert.AreEqual("小区甲",vm.CommunityName);
        await vm.ResolveRequestedNativeLocationAsync(new Location(32.1,121.5));
        Assert.AreEqual(2,calls);Assert.AreEqual("小区乙",vm.CommunityName);
        Assert.AreEqual(37.1,vm.MapCenter!.Latitude,1e-6);
        Assert.AreEqual(37.1,nearby.LastLatitude,1e-6);
        Assert.AreEqual(32.1,customers.Location!.Latitude,1e-6);
        Assert.IsNull(customers.CurrentShop);
    }
    [TestMethod]
    public async Task PlatformCommunityCentersMapAndNearbyWithoutChangingCustomerShop()
    {
        var customers=new CustomerContext();customers.Location=new(31.23,121.47);
        var nearby=new FakeNearbyShopService{Page=new(1,[Shop(1,20)])};
        var discovery=new WorkspaceDiscovery();var vm=new MapViewModel(new MockNavigationService(),nearby,customers:customers,discovery:discovery);
        await vm.InitializeAsync();
        Assert.AreEqual("乳山银滩",vm.CommunityName);Assert.AreEqual(36.85,vm.MapCenter!.Latitude,1e-6);
        Assert.AreEqual(121.74,nearby.LastLongitude,1e-6);Assert.AreEqual(31.23,customers.Location.Latitude,1e-6);
        Assert.IsNull(customers.CurrentShop);
        vm.SearchText="头盔";await vm.SearchNearbyCommand.ExecuteAsync(null);
        Assert.AreEqual("头盔",discovery.Search);Assert.AreEqual(2,vm.Stores.Single().ShopId);
        vm.SearchText="";await vm.SearchNearbyCommand.ExecuteAsync(null);Assert.AreEqual(1,vm.Stores.Single().ShopId);
    }
    [TestMethod]
    public async Task LateCommunityReplyCannotMoveMapAfterPageIsHidden()
    {
        var gate=new TaskCompletionSource<MapPlatformCommunity?>();var customers=new CustomerContext();customers.Location=new(31.23,121.47);
        var vm=new MapViewModel(new MockNavigationService(),new FakeNearbyShopService(),customers:customers,discovery:new WorkspaceDiscovery{Community=()=>gate.Task});
        var loading=vm.InitializeAsync();vm.SetVisible(false);gate.SetResult(new(Guid.NewGuid(),"迟到小区",36.85,121.74,100));await loading;
        Assert.AreNotEqual("迟到小区",vm.CommunityName);Assert.AreEqual(31.23,vm.MapCenter!.Latitude,1e-6);
    }
    [TestMethod]
    public async Task PendingDefaultCameraCannotOverwriteResolvedPlatformCommunity()
    {
        var nearby=new FakeNearbyShopService();var vm=new MapViewModel(new MockNavigationService(),nearby,discovery:new WorkspaceDiscovery());
        var idle=vm.CameraIdleAsync(31.23,121.47);
        vm.UpdateNativeLocation(new Location(31.23,121.47),true);await vm.InitializeAsync();await idle;
        Assert.AreEqual("乳山银滩",vm.CommunityName);Assert.AreEqual(36.85,nearby.LastLatitude,1e-6);
        Assert.AreEqual(121.74,nearby.LastLongitude,1e-6);
    }
    [TestMethod]
    public async Task FailedCommunityCanRetryAndNeverPretendsDefaultMapIsTheCommunity()
    {
        var fail=true;var customers=new CustomerContext();customers.Location=new(31.23,121.47);
        var discovery=new WorkspaceDiscovery{Community=()=>fail?Task.FromException<MapPlatformCommunity?>(new HttpRequestException()):Task.FromResult<MapPlatformCommunity?>(new(Guid.NewGuid(),"乳山银滩",36.85,121.74,1))};
        var vm=new MapViewModel(new MockNavigationService(),new FakeNearbyShopService(),customers:customers,discovery:discovery);
        await vm.InitializeAsync();Assert.AreEqual("平台小区暂不可用",vm.CommunityName);Assert.IsTrue(vm.HasMapNotice);
        fail=false;await vm.RetryCommand.ExecuteAsync(null);Assert.AreEqual("乳山银滩",vm.CommunityName);
    }
    private sealed class WorkspaceDiscovery:IMapDiscoveryService
    {
        public Func<Task<MapPlatformCommunity?>> Community{get;init;}=()=>Task.FromResult<MapPlatformCommunity?>(new(Guid.NewGuid(),"乳山银滩",36.85,121.74,100));
        public string Search{get;private set;}="";
        public Task<MapPlatformCommunity?> GetNearestCommunityAsync(double latitude,double longitude,CancellationToken ct)=>Community();
        public Task<NearbyShopPage?> SearchMapShopsAsync(double latitude,double longitude,int radius,string search,int take,int skip,CancellationToken ct){Search=search;return Task.FromResult<NearbyShopPage?>(new(1,[Shop(2,30)]));}
        public Task<MapShopDiscovery> GetMapDiscoveryAsync(int shop,CancellationToken ct)=>Task.FromResult(new MapShopDiscovery([]));
    }
    [TestMethod]
    public async Task MapSceneFiltersUseRealDiscoveryFlagsAndToggleBackToAll()
    {
        var nearby=new FakeNearbyShopService{Page=new(3,[Shop(1,10) with{OpenedOnUtc=DateTime.UtcNow.AddDays(-2)},Shop(2,20),Shop(3,30)])};
        var discovery=new FakeDiscovery{Read=(id,ct)=>Task.FromResult(new MapShopDiscovery(id switch{
            1=>[new(true,false,false)],2=>[new(false,true,false)],_=>[new(false,false,true)]}))};
        var vm=new MapViewModel(new MockNavigationService(),nearby,discovery:discovery);
        await vm.InitializeAsync();
        await vm.SetSceneCommand.ExecuteAsync("new-shops");CollectionAssert.AreEqual(new[]{1},vm.Stores.Select(s=>s.ShopId).ToArray());
        await vm.SetSceneCommand.ExecuteAsync("daily");CollectionAssert.AreEqual(new[]{1},vm.Stores.Select(s=>s.ShopId).ToArray());
        await vm.SetSceneCommand.ExecuteAsync("lottery");CollectionAssert.AreEqual(new[]{2},vm.Stores.Select(s=>s.ShopId).ToArray());
        await vm.SetSceneCommand.ExecuteAsync("special");CollectionAssert.AreEqual(new[]{3},vm.Stores.Select(s=>s.ShopId).ToArray());
        await vm.SetSceneCommand.ExecuteAsync("special");Assert.AreEqual("all",vm.Scene);Assert.HasCount(3,vm.Stores.ToArray());
        Assert.HasCount(3,vm.NearbyShops);
    }
    [TestMethod]
    public async Task LateMapDiscoveryCannotOverrideChangedFilterOrHiddenPage()
    {
        var pending=new TaskCompletionSource<MapShopDiscovery>();
        var discovery=new FakeDiscovery{Read=(id,ct)=>pending.Task};
        var vm=new MapViewModel(new MockNavigationService(),new FakeNearbyShopService{Page=new(1,[Shop(1,10)])},discovery:discovery);
        await vm.InitializeAsync();var loading=vm.SetSceneCommand.ExecuteAsync("daily");
        await vm.SetSceneCommand.ExecuteAsync("daily");Assert.AreEqual("all",vm.Scene);
        vm.SetVisible(false);pending.SetResult(new([new(true,false,false)]));await loading;
        Assert.AreEqual("all",vm.Scene);Assert.HasCount(1,vm.Stores.ToArray());Assert.AreEqual("",vm.SceneStatus);
    }
    private sealed class FakeDiscovery:IMapDiscoveryService
    {
        public required Func<int,CancellationToken,Task<MapShopDiscovery>> Read{get;init;}
        public Task<MapShopDiscovery> GetMapDiscoveryAsync(int shop,CancellationToken ct)=>Read(shop,ct);
    }
    [TestMethod]
    public async Task NativeLocationUpdatesCustomerWithoutResettingBrowsedRegion()
    {
        var settings = new MockSettingsService { AllowGpsLocation = true, UseFakeLocation = false };
        var context = new CustomerContext(settings);
        var nearby = new FakeNearbyShopService();
        var vm = new MapViewModel(new MockNavigationService(), nearby, customers: context, settings: settings);
        vm.UpdateNativeLocation(new Location(30.25, 120.16));
        var firstCenter = vm.MapCenter;
        await vm.CameraIdleAsync(30.30, 120.20);
        var calls = nearby.Calls;

        vm.UpdateNativeLocation(new Location(30.251, 120.161));

        Assert.AreEqual(30.251, context.Location!.Latitude, 1e-9);
        Assert.AreEqual(120.161, vm.CurrentLocation!.Longitude, 1e-9);
        Assert.AreSame(firstCenter, vm.MapCenter);
        Assert.AreEqual(calls, nearby.Calls);
        Assert.AreEqual(30.30, nearby.LastLatitude, 1e-9);
        vm.SetVisible(false);
        vm.UpdateNativeLocation(new Location(31, 121));
        Assert.AreEqual(30.251, context.Location.Latitude, 1e-9);
    }

    [TestMethod]
    public void NativeLocationRespectsGpsSettingAndRejectsInvalidCoordinates()
    {
        var settings = new MockSettingsService { AllowGpsLocation = false, UseFakeLocation = false };
        var context = new CustomerContext(settings);
        var vm = new MapViewModel(new MockNavigationService(), customers: context, settings: settings);
        vm.UpdateNativeLocation(new Location(30, 120));
        Assert.IsNull(context.Location);
        settings.AllowGpsLocation = true;
        settings.UseFakeLocation = true;
        vm.UpdateNativeLocation(new Location(30, 120));
        Assert.IsNull(context.Location);
        settings.UseFakeLocation = false;
        vm.UpdateNativeLocation(new Location { Latitude = double.NaN, Longitude = 120 });
        Assert.IsNull(context.Location);
    }

    [TestMethod]
    public void ExplicitNativeLocationCanUpdateWhenAutomaticGpsIsDisabled()
    {
        var settings = new MockSettingsService { AllowGpsLocation = false };
        var context = new CustomerContext(settings);
        var vm = new MapViewModel(new MockNavigationService(), customers: context, settings: settings);
        vm.UpdateNativeLocation(new Location(30, 120), userRequested: true);
        Assert.AreEqual(30, context.Location!.Latitude, 1e-9);
        vm.SetVisible(false);
        vm.UpdateNativeLocation(new Location(31, 121), userRequested: true);
        Assert.AreEqual(30, context.Location.Latitude, 1e-9);
    }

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
        Assert.AreEqual(10, featured.Calls);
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
        vm.CurrentFeatured=vm.FeaturedRows[1];
        await vm.OpenSelectedShopCommand.ExecuteAsync(null);
        Assert.AreEqual("//Main/Catalog", navigation.Route);
        Assert.AreEqual(10, navigation.Query!["shopId"]);
        Assert.AreEqual(2, navigation.Query["productId"]);
        Assert.AreEqual(true,navigation.Query["browseShop"]);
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

        featured.Fail = new HttpRequestException("failed");
        vm.SelectShopCommand.Execute(Shop(2, 150));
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
    public async Task SeveralPhotosOfOneProductStaySeparateAndEnterTheSameProduct()
    {
        var navigation=new PreviewNavigation();
        var keys=new[]{Guid.NewGuid(),Guid.NewGuid()};
        var featured=new PreviewProducts{Items=keys.Select(key=>new FeaturedProduct(7,"同一商品",10,"CNY",$"image/7/{key}",key)).ToArray()};
        var vm=new MapViewModel(navigation,featured:featured);
        vm.SelectShopCommand.Execute(Shop(1,100));
        await vm.OpenFeaturedCommand.ExecuteAsync(null);
        Assert.HasCount(2,vm.FeaturedRows);
        CollectionAssert.AreEqual(keys,vm.FeaturedRows.Select(x=>x.Product.ImageKey!.Value).ToArray());
        vm.CurrentFeatured=vm.FeaturedRows[1];
        await vm.OpenSelectedShopCommand.ExecuteAsync(null);
        Assert.AreEqual(1,navigation.Query!["shopId"]);
        Assert.AreEqual(7,navigation.Query["productId"]);
        Assert.AreEqual(true,navigation.Query["browseShop"]);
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
