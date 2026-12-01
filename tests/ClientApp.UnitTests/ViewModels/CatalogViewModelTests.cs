using ClientApp.UnitTests.Mocks;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Identity;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class CatalogViewModelTests
{
    private readonly INavigationService _navigationService;
    private readonly IAppEnvironmentService _appEnvironmentService;

    public CatalogViewModelTests()
    {
        _navigationService = new MockNavigationService();

        var mockBasketService = new BasketMockService();
        var mockCatalogService = new CatalogMockService();
        var mockOrderService = new OrderMockService();
        var mockIdentityService = new IdentityMockService();

        _appEnvironmentService =
            new AppEnvironmentService(
                mockBasketService, mockBasketService,
                mockCatalogService, mockCatalogService,
                mockOrderService, mockOrderService,
                mockIdentityService, mockIdentityService);

        _appEnvironmentService.UpdateDependencies(true);
    }
    
    [TestMethod]
    public async Task CatalogInitializationReusesPreloadedFirstPage()
    {
        var service = new StartupCatalogMock();
        var catalog = CreateStartupCatalog(service);

        Assert.IsTrue(await catalog.PreloadStartupAsync(CancellationToken.None));
        Assert.IsTrue(catalog.HasStartupHeader);
        Assert.IsTrue(catalog.CanUsePlatformCatalogSnapshot);
        await catalog.InitializeAsync();

        Assert.AreEqual(1, service.PageRequests);
        Assert.HasCount(5, catalog.Products);
    }

    [TestMethod]
    public async Task CancelledStartupCatalogRequestAllowsRetry()
    {
        var pending = new TaskCompletionSource<CatalogRoot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new StartupCatalogMock { PendingPage = pending.Task };
        var catalog = CreateStartupCatalog(service);
        using var cancellation = new CancellationTokenSource();

        var startup = catalog.PreloadFirstPageAsync(cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => startup);
        service.PendingPage = null;

        Assert.IsTrue(await catalog.PreloadFirstPageAsync(CancellationToken.None));
        pending.SetResult(new CatalogRoot { Data = [] });
        Assert.AreEqual(2, service.PageRequests);
        Assert.HasCount(5, catalog.Products);
    }

    private CatalogViewModel CreateStartupCatalog(ICatalogService service)
    {
        var basket = new BasketMockService();
        var orders = new OrderMockService();
        var identity = new IdentityMockService();
        var environment = new AppEnvironmentService(basket, basket, service, service, orders, orders, identity, identity);
        environment.UpdateDependencies(true);
        return new CatalogViewModel(environment, _navigationService);
    }

    private sealed class StartupCatalogMock : CatalogMockService, ICatalogService
    {
        public int PageRequests { get; private set; }
        public Task<CatalogRoot>? PendingPage { get; set; }

        Task<CatalogRoot> ICatalogService.GetCatalogPageAsync(
            string? search, string? searchField, int? brandId, int? typeId, int pageIndex, int pageSize, bool includeUnpublished)
        {
            PageRequests++;
            return PendingPage ?? GetCatalogPageAsync(search, searchField, brandId, typeId, pageIndex, pageSize, includeUnpublished);
        }
    }

    [TestMethod]
    public void FilterCommandIsNotNullTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        Assert.IsNotNull(catalogViewModel.FilterCommand);
    }

    [TestMethod]
    public void SearchCommandIsNotNullTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        Assert.IsNotNull(catalogViewModel.SearchCommand);
    }

    [TestMethod]
    public async Task SearchCommandFiltersProductsByInputTextTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        await catalogViewModel.InitializeAsync();

        catalogViewModel.BarcodeText = "轻羽";
        catalogViewModel.SearchCommand.Execute(null);

        Assert.HasCount(1, catalogViewModel.Products);
        Assert.AreEqual("轻羽骑行头盔", catalogViewModel.Products[0].Name);
    }

    [TestMethod]
    public async Task CatalogHeaderShowsPlatformBrandAndGuestName()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);

        await catalogViewModel.InitializeAsync();

        Assert.AreEqual("街商汇", catalogViewModel.PlatformName);
        Assert.AreEqual("", catalogViewModel.ShopName);
        Assert.IsTrue(catalogViewModel.IsPlatformMode);
        // MauiImage converts the source SVG to a PNG used by the runtime Image control.
        Assert.AreEqual("jieshanghui_catalog.png", catalogViewModel.ShopLogo);
        Assert.AreEqual(string.Empty, catalogViewModel.CustomerName);
        Assert.IsFalse(catalogViewModel.IsAuthenticated);
    }

    [TestMethod]
    public async Task CatalogHeaderShowsSignedInCustomerAfterIdentitySwitch()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        await catalogViewModel.InitializeAsync();
        await _appEnvironmentService.IdentityService.SignInAsync();

        await catalogViewModel.RefreshHeaderAsync();

        Assert.IsTrue(catalogViewModel.IsAuthenticated);
        Assert.AreEqual("Sample", catalogViewModel.CustomerName);
        Assert.AreEqual("退出登录", catalogViewModel.AccountActionText);
    }

    [TestMethod]
    public async Task CatalogHeaderReturnsToGuestAfterSignOut()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        await catalogViewModel.InitializeAsync();
        await _appEnvironmentService.IdentityService.SignInAsync();
        await catalogViewModel.RefreshHeaderAsync();

        await _appEnvironmentService.IdentityService.SignOutAsync();
        await catalogViewModel.RefreshHeaderAsync();

        Assert.IsFalse(catalogViewModel.IsAuthenticated);
        Assert.AreEqual(string.Empty, catalogViewModel.CustomerName);
        Assert.AreEqual("注册", catalogViewModel.AccountActionText);
    }

    [TestMethod]
    public async Task EmptySearchRestoresProductsTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        await catalogViewModel.InitializeAsync();
        var productCount = catalogViewModel.Products.Count;

        catalogViewModel.BarcodeText = "轻羽";
        catalogViewModel.SearchCommand.Execute(null);
        catalogViewModel.BarcodeText = string.Empty;

        Assert.HasCount(productCount, catalogViewModel.Products);
    }

    [TestMethod]
    public async Task NoResultsAreRestoredWhenCatalogAppearsAgainTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        await catalogViewModel.InitializeAsync();
        var originalProductCount = catalogViewModel.Products.Count;

        catalogViewModel.BarcodeText = "no matching product";
        catalogViewModel.SearchCommand.Execute(null);

        Assert.IsEmpty(catalogViewModel.Products);

        catalogViewModel.RestoreCatalogAfterNoResults();

        Assert.HasCount(originalProductCount, catalogViewModel.Products);
        Assert.AreEqual(string.Empty, catalogViewModel.BarcodeText);
    }

    [TestMethod]
    public async Task ClearingUnmatchedSearchRestoresProductsImmediatelyTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        await catalogViewModel.InitializeAsync();
        var originalProductCount = catalogViewModel.Products.Count;

        catalogViewModel.BarcodeText = "no matching product";
        catalogViewModel.SearchCommand.Execute(null);

        Assert.IsEmpty(catalogViewModel.Products);

        catalogViewModel.BarcodeText = string.Empty;

        Assert.HasCount(originalProductCount, catalogViewModel.Products);
    }

    [TestMethod]
    public void ClearFilterCommandIsNotNullTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        Assert.IsNotNull(catalogViewModel.ClearFilterCommand);
    }

    [TestMethod]
    public void ProductsPropertyIsEmptyWhenViewModelInstantiatedTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        Assert.IsEmpty(catalogViewModel.Products);
    }

    [TestMethod]
    public void BrandsPropertyIsEmptyWhenViewModelInstantiatedTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        Assert.IsEmpty(catalogViewModel.Brands);
    }

    [TestMethod]
    public void BrandPropertyIsNullWhenViewModelInstantiatedTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        Assert.IsNull(catalogViewModel.SelectedBrand);
    }

    [TestMethod]
    public void TypesPropertyIsEmptyWhenViewModelInstantiatedTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        Assert.IsEmpty(catalogViewModel.Types);
    }

    [TestMethod]
    public void TypePropertyIsNullWhenViewModelInstantiatedTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        Assert.IsNull(catalogViewModel.SelectedType);
    }

    [TestMethod]
    public void IsFilterPropertyIsFalseWhenViewModelInstantiatedTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        Assert.IsFalse(catalogViewModel.IsFiltering);
    }

    [TestMethod]
    public async Task ProductsPropertyIsNotNullAfterViewModelInitializationTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);

        await catalogViewModel.InitializeAsync();

        Assert.IsNotNull(catalogViewModel.Products);
    }

    [TestMethod]
    public async Task ProductsAreAvailableAfterAsyncInitialization()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);
        var productsChanged = false;
        catalogViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(CatalogViewModel.Products))
                productsChanged = true;
        };

        await catalogViewModel.InitializeAsync();

        Assert.IsTrue(productsChanged);
        Assert.HasCount(5, catalogViewModel.Products);
    }

    [TestMethod]
    public async Task BrandsPropertyIsNotNullAfterViewModelInitializationTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);

        await catalogViewModel.InitializeAsync();

        Assert.IsNotNull(catalogViewModel.Brands);
    }

    [TestMethod]
    public async Task TypesPropertyIsNotNullAfterViewModelInitializationTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);

        await catalogViewModel.InitializeAsync();

        Assert.IsNotNull(catalogViewModel.Types);
    }

    [TestMethod]
    public void SettingBadgeCountPropertyShouldRaisePropertyChanged()
    {
        bool invoked = false;

        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);

        catalogViewModel.PropertyChanged += (_, e) =>
        {
            if (e?.PropertyName?.Equals(nameof(CatalogViewModel.BadgeCount)) ?? false)
            {
                invoked = true;
            }
        };
        catalogViewModel.BadgeCount = 1;

        Assert.IsTrue(invoked);
    }

    [TestMethod]
    [DataRow(0, false, "0")]
    [DataRow(1, true, "1")]
    [DataRow(99, true, "99")]
    [DataRow(100, true, "...")]
    public void BasketBadgeFormatsCount(int count, bool isVisible, string expectedText)
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService)
        {
            BadgeCount = count
        };

        Assert.AreEqual(isVisible, catalogViewModel.HasBasketItems);
        Assert.AreEqual(expectedText, catalogViewModel.BasketBadgeText);
    }

    [TestMethod]
    [DoNotParallelize]
    public void NotificationCountMessageUpdatesCatalogHeaderBadge()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);

        WeakReferenceMessenger.Default.Send(new NotificationCountChangedMessage(3));

        Assert.AreEqual(3, catalogViewModel.NotificationCount);
    }

    [TestMethod]
    [DoNotParallelize]
    public void NotificationCountCannotBecomeNegative()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);

        WeakReferenceMessenger.Default.Send(new NotificationCountChangedMessage(-1));

        Assert.AreEqual(0, catalogViewModel.NotificationCount);
        Assert.IsFalse(catalogViewModel.HasNotifications);
        Assert.AreEqual("0", catalogViewModel.NotificationBadgeText);
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow(1, "1")]
    [DataRow(99, "99")]
    [DataRow(100, "...")]
    [DataRow(999, "...")]
    public void NotificationBadgeFormatsCount(int count, string expectedText)
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);

        WeakReferenceMessenger.Default.Send(new NotificationCountChangedMessage(count));

        Assert.IsTrue(catalogViewModel.HasNotifications);
        Assert.AreEqual(expectedText, catalogViewModel.NotificationBadgeText);
    }

    [TestMethod]
    public async Task ClearFilterCommandResetsPropertiesTest()
    {
        var catalogViewModel = new CatalogViewModel(_appEnvironmentService, _navigationService);

        await catalogViewModel.InitializeAsync();
        await catalogViewModel.ClearFilterCommand.ExecuteUntilComplete(null);

        Assert.IsNull(catalogViewModel.SelectedBrand);
        Assert.IsNull(catalogViewModel.SelectedType);
        Assert.IsNotNull(catalogViewModel.Products);
    }
}
