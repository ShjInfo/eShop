using System.Net;
using System.Text;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class ShopContextTests
{
    [TestMethod]
    public async Task DeepLinkSwitchesBothViewsAndStoreCartMutationsStayInTheirShop()
    {
        using var handler = new ShopHandler();
        using var client = new HttpClient(handler);
        var settings = new MockSettingsService { GatewayCatalogEndpointBase = "https://gateway.example/" };
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        var service = new ShopRegistrationService(client, settings, identity);
        var context = new ShopContext(service);
        var fakeBasket = new BasketMockService();
        var fakeCatalog = new CatalogMockService();
        var fakeOrder = new OrderMockService();
        var environment = new AppEnvironmentService(fakeBasket, fakeBasket, fakeCatalog, fakeCatalog,
            fakeOrder, fakeOrder, identity, identity);
        environment.UpdateDependencies(true);
        var navigation = new MockNavigationService();
        var catalog = new CatalogViewModel(environment, settings, navigation, shopContext: context, shopDirectory: service);
        var basket = new BasketViewModel(environment, navigation, settings, null!, context, service);
        var events = new List<int?>();
        context.ShopChanged += (_, _) => events.Add(context.CurrentShopId);

        await catalog.InitializeAsync();
        Assert.IsNotEmpty(catalog.Products);
        Assert.IsTrue(catalog.Products.All(item => item.ShopId > 0));
        Assert.AreEqual("/platform-admin-api/api/public/mall/products", handler.Paths.Single());
        handler.Paths.Clear();

        catalog.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = "12" });
        await catalog.InitializeAsync();
        Assert.AreEqual("A", catalog.Products.Single().Name);
        var previousLine = basket.BasketItems.Single();
        Assert.AreEqual(12, previousLine.ShopId);
        Assert.AreEqual(2, previousLine.Quantity);

        basket.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 13 });
        await basket.InitializeAsync();
        Assert.AreEqual("B", catalog.Products.Single().Name);
        Assert.AreEqual(13, basket.BasketItems.Single().ShopId);
        await basket.DeleteCommand.ExecuteAsync(previousLine);
        Assert.IsEmpty(handler.Writes);
        await basket.DeleteCommand.ExecuteAsync(basket.BasketItems.Single());
        Assert.AreEqual(13, handler.Writes.Single());
        Assert.IsEmpty(basket.BasketItems);

        var workspace = new ShopWorkspaceViewModel(service, null!, navigation, shopContext: context);
        workspace.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = "12" });
        await workspace.InitializeAsync();
        Assert.AreEqual(12, workspace.CurrentShop.Id);
        await context.SetShopAsync(12);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => context.SetShopAsync(99));
        Assert.AreEqual(12, context.CurrentShopId);
        Assert.AreEqual(2, basket.BasketItems.Single().Quantity);
        CollectionAssert.AreEqual(new int?[] { 12, 13, 12 }, events);
    }

    [TestMethod]
    public async Task OlderDirectoryResponseCannotUndoNewerSelection()
    {
        var firstResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ShopHandler { FirstDirectoryResponse = firstResponse.Task };
        using var client = new HttpClient(handler);
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        var context = new ShopContext(new ShopRegistrationService(client,
            new MockSettingsService { GatewayCatalogEndpointBase = "https://gateway.example/" }, identity));
        var events = new List<int?>();
        context.ShopChanged += (_, _) => events.Add(context.CurrentShopId);

        var older = context.SetShopAsync(12);
        await context.SetShopAsync(13);
        firstResponse.SetResult();
        await older;

        Assert.AreEqual(13, context.CurrentShopId);
        CollectionAssert.AreEqual(new int?[] { 13 }, events);
    }

    [TestMethod]
    public async Task CustomerChangeClearsSelectedShopAndDiscardsPendingDirectoryResponse()
    {
        var firstResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ShopHandler { FirstDirectoryResponse = firstResponse.Task };
        using var client = new HttpClient(handler);
        var settings = new MockSettingsService { GatewayCatalogEndpointBase = "https://gateway.example/" };
        var customers = new CustomerContext(settings);
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        customers.TrySetIdentity(customers.Current.Scope, await identity.GetUserInfoAsync());
        var context = new ShopContext(new ShopRegistrationService(client, settings, identity), customers);

        var pending = context.SetShopAsync(12);
        customers.Clear();
        firstResponse.SetResult();
        await pending;
        Assert.IsNull(context.CurrentShop);
        Assert.IsNull(customers.CurrentShop);

        customers.TrySetIdentity(customers.Current.Scope, await identity.GetUserInfoAsync());
        await context.SetShopAsync(13);
        Assert.AreSame(context.CurrentShop, customers.CurrentShop);
        Assert.AreEqual(13, customers.CurrentShop?.Id);
        customers.Clear();
        Assert.IsNull(context.CurrentShop);
        Assert.IsNull(customers.CurrentShop);
    }

    [TestMethod]
    [DataRow("Owner", true)]
    [DataRow("Cashier", true)]
    [DataRow("Accountant", false)]
    [DataRow("Viewer", false)]
    public async Task OnlyTheSelectedShopsOwnerOrCashierUsesTheCashDesk(string role, bool expected)
    {
        using var handler = new ShopHandler { Role = role };
        using var client = new HttpClient(handler);
        var settings = new MockSettingsService { GatewayCatalogEndpointBase = "https://gateway.example/" };
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        var service = new ShopRegistrationService(client, settings, identity);
        var context = new ShopContext(service);
        var basket = new BasketMockService();
        var products = new CatalogMockService();
        var orders = new OrderMockService();
        var environment = new AppEnvironmentService(basket, basket, products, products, orders, orders, identity, identity);
        environment.UpdateDependencies(true);
        var catalog = new CatalogViewModel(environment, settings, new MockNavigationService(),
            shopContext: context, shopDirectory: service);

        await context.SetShopAsync(12);
        Assert.AreEqual(role, context.CurrentShop?.Role);
        Assert.AreEqual(expected, catalog.IsCashierMode);
        context.ClearShop();
        Assert.IsFalse(catalog.IsCashierMode);
    }

    [TestMethod]
    public async Task SwitchingShopsKeepsTheNewStoresCartWhenThePreviousCartReturnsLate()
    {
        var firstCart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ShopHandler { FirstShopCartResponse = firstCart.Task };
        using var client = new HttpClient(handler);
        var settings = new MockSettingsService { GatewayCatalogEndpointBase = "https://gateway.example/" };
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        var service = new ShopRegistrationService(client, settings, identity);
        var context = new ShopContext(service);
        await context.SetShopAsync(12);
        var basketService = new BasketMockService();
        var products = new CatalogMockService();
        var orders = new OrderMockService();
        var environment = new AppEnvironmentService(basketService, basketService, products, products,
            orders, orders, identity, identity);
        environment.UpdateDependencies(true);
        var basket = new BasketViewModel(environment, new MockNavigationService(), settings, null!, context, service);

        var pending = basket.InitializeAsync();
        await context.SetShopAsync(13);
        await basket.InitializeAsync();
        Assert.AreEqual("B · 购物车", basket.BasketTitle);
        Assert.IsTrue(basket.BasketItems.All(item => item.ShopId == 13));
        Assert.AreEqual(2, basket.BadgeCount);
        firstCart.SetResult();
        await pending;
        Assert.AreEqual(13, basket.BasketItems.Single().ShopId);
        Assert.AreEqual("B", basket.BasketItems.Single().ProductName);
    }

    private sealed class ShopHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public List<int> Writes { get; } = [];
        private int _directoryRequests;
        public Task? FirstDirectoryResponse { get; init; }
        public string? Role { get; init; }
        public Task? FirstShopCartResponse { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            if (path.EndsWith("/directory", StringComparison.Ordinal) &&
                Interlocked.Increment(ref _directoryRequests) == 1 && FirstDirectoryResponse is not null)
                await FirstDirectoryResponse;
            if (path.Contains("/12/", StringComparison.Ordinal) && path.EndsWith("/cart", StringComparison.Ordinal)
                && FirstShopCartResponse is not null)
                await FirstShopCartResponse;
            var shopId = path.Contains("/12/", StringComparison.Ordinal) ? 12 : 13;
            var title = shopId == 12 ? "A" : "B";
            if (request.Method != HttpMethod.Get) Writes.Add(shopId);
            var body = path == "/platform-admin-api/api/public/mall/products"
                ? """{"items":[{"shopId":12,"productId":7,"name":"A","price":10,"currencyCode":"CNY","hasImage":false}],"nextShopId":null,"nextProductId":null}"""
                : path.EndsWith("/directory", StringComparison.Ordinal)
                ? $$"""[{"id":12,"name":"A","isStaff":{{(Role is null ? "false" : "true")}},"role":{{System.Text.Json.JsonSerializer.Serialize(Role)}}},{"id":13,"name":"B"}]"""
                : path.Contains("/api/public/mall/") && path.EndsWith("/navigation") ? "{\"categories\":[],\"brands\":[]}"
                : path.Contains("/api/public/mall/") && path.EndsWith("/bundles") ? "[]"
                : path.Contains("/api/public/mall/") && path.EndsWith("/catalog")
                    ? $$"""{"pageIndex":0,"pageSize":20,"count":1,"data":[{"id":7,"name":"{{title}}","published":true}]}"""
                : path.EndsWith("/commerce/bundles", StringComparison.Ordinal) ? "[]"
                : path.EndsWith("/items", StringComparison.Ordinal) && request.Method == HttpMethod.Get && path.Contains("/catalog/")
                    ? $$"""{"pageIndex":0,"pageSize":20,"count":1,"data":[{"id":7,"name":"{{title}}"}]}"""
                    : $$"""{"revision":4,"currencyCode":"CNY","items":[{{(Writes.Contains(shopId) ? "" : $$"""{"productId":7,"name":"{{title}}","unitPrice":10,"quantity":2}""")}}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }
}
