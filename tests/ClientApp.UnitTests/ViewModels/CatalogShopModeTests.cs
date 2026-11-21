using System.Reflection;
using CommunityToolkit.Mvvm.Messaging;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class CatalogShopModeTests
{
    [TestMethod]
    public async Task DetailCloseReturnsToShopAndHeaderExitClearsShopWithoutSigningOut()
    {
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "shop-navigation", PreferredUsername = "customer" });
        var routes = new List<(string Route, int Shop)>(); var queries = new List<IDictionary<string, object>>();
        var (vm, shops, _, _) = Create(routes, detailQueries: queries, customers: customers, bindShopToCustomer: true);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 });
        await vm.InitializeAsync();
        Assert.AreEqual("退店", vm.AccountActionText);
        await vm.ViewCatalogDetailsCommand.ExecuteAsync(vm.Products.First());
        await ((Func<Task>)queries.Last()["DismissAction"])();
        Assert.AreEqual(("//Main/Catalog", 21), routes.Last());
        Assert.AreEqual(21, shops.CurrentShopId); Assert.AreEqual(21, customers.CurrentShop?.Id);
        await vm.SwitchAccountCommand.ExecuteAsync(null);
        Assert.IsNull(shops.CurrentShopId); Assert.IsNull(customers.CurrentShop);
        Assert.IsTrue(customers.Current.Scope.IsAuthenticated);
        Assert.AreEqual("shop-navigation", customers.Current.Scope.UserId);
        Assert.IsTrue(vm.IsPlatformMode); Assert.AreEqual("退出登录", vm.AccountActionText);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OldDetailCloseOrExitCannotRestoreOrClearAnotherShop(bool exit)
    {
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "shop-navigation", PreferredUsername = "customer" });
        var routes = new List<(string Route, int Shop)>(); var queries = new List<IDictionary<string, object>>();
        var (vm, shops, _, _) = Create(routes, detailQueries: queries, customers: customers, bindShopToCustomer: true);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 }); await vm.InitializeAsync();
        await vm.ViewCatalogDetailsCommand.ExecuteAsync(vm.Products.First());
        var old = queries.Last();
        await shops.SetShopAsync(22);
        var count = routes.Count;
        await ((Func<Task>)old[exit ? "ExitShopAction" : "DismissAction"])();
        Assert.AreEqual(22, shops.CurrentShopId); Assert.AreEqual(22, customers.CurrentShop?.Id);
        Assert.HasCount(count, routes);
    }

    [TestMethod]
    public async Task DetailExitReturnsToPlatformWithNoCurrentShopAndKeepsCustomerIdentity()
    {
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "shop-navigation", PreferredUsername = "customer" });
        var routes = new List<(string Route, int Shop)>(); var queries = new List<IDictionary<string, object>>();
        var (vm, shops, _, _) = Create(routes, detailQueries: queries, customers: customers, bindShopToCustomer: true);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 }); await vm.InitializeAsync();
        await vm.ViewCatalogDetailsCommand.ExecuteAsync(vm.Products.First());
        await ((Func<Task>)queries.Last()["ExitShopAction"])();
        Assert.IsNull(shops.CurrentShopId); Assert.IsNull(customers.CurrentShop);
        Assert.AreEqual("shop-navigation", customers.Current.Scope.UserId);
        Assert.AreEqual(("//Main/Catalog", 0), routes.Last());
        Assert.IsTrue(vm.IsPlatformMode);
    }
    [TestMethod]
    public async Task ShopLinkLoadsHeaderAndScopeAndReturnRestoresPlatform()
    {
        var routes = new List<(string Route, int Shop)>();
        var (vm, context, calls, cartCalls) = Create(routes);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = "21" });
        await vm.InitializeAsync();
        Assert.IsTrue(vm.IsShopMode);
        Assert.AreEqual("店铺 21", vm.ShopName);
        Assert.AreEqual("https://localhost/cover", vm.ShopCover);
        Assert.AreEqual("本周公告", vm.ShopAnnouncement);
        Assert.IsTrue(vm.HasShopAnnouncement);
        Assert.IsTrue(vm.CanOpenPos);
        await vm.OpenPosCommand.ExecuteAsync(null);
        Assert.AreEqual(("ShopPos", 21), routes.Single());
        Assert.IsTrue(vm.Products.All(row => row.ShopId == 21));
        Assert.AreEqual(3, vm.BadgeCount);

        vm.BarcodeText = "本店";
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.AreEqual((21, "本店", (int?)null), calls.Last());

        await vm.ReturnToPlatformCommand.ExecuteAsync(null);
        Assert.IsNull(context.CurrentShopId);
        Assert.IsTrue(vm.IsPlatformMode);
        Assert.IsFalse(vm.CanOpenPos);
        await vm.OpenPosCommand.ExecuteAsync(null);
        Assert.HasCount(1, routes);
        Assert.AreEqual("", vm.ShopName);
        Assert.IsFalse(vm.HasShopAnnouncement);
        Assert.AreEqual("", vm.BarcodeText);
        Assert.AreNotEqual(3, vm.BadgeCount);
        Assert.IsTrue(vm.Products.All(row => row.ShopId != 21));
        Assert.IsTrue(cartCalls.All(id => id == 21));
    }

    [TestMethod]
    public async Task ProductOutsideFirstPageIsAddedAndFocusedWithoutReplacingTheList()
    {
        var (vm, _, calls, _) = Create();
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21, ["productId"] = "99" });
        await vm.InitializeAsync();
        Assert.HasCount(2, vm.Products);
        Assert.AreEqual(99, vm.FocusedProduct?.Id);
        Assert.IsTrue(vm.FocusedProduct?.IsRouteFocused);
        Assert.AreEqual((21, (string?)null, (int?)99), calls.Last());
        Assert.IsTrue(vm.HasMoreItems);

        await vm.ReturnToPlatformCommand.ExecuteAsync(null);
        Assert.IsNull(vm.FocusedProduct);
    }

    [TestMethod]
    public async Task MissingProductAndEmptyShopKeepCatalogAndSwitchCart()
    {
        var (vm, context, _, cartCalls) = Create();
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21, ["productId"] = 10 });
        await vm.InitializeAsync();
        Assert.AreEqual("商品可能已下架。", vm.FocusMessage);
        Assert.HasCount(1, vm.Products);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 22 });
        await vm.InitializeAsync();
        Assert.AreEqual(22, context.CurrentShopId);
        Assert.IsFalse(vm.CanOpenPos);
        Assert.HasCount(0, vm.Products);
        Assert.AreEqual("本店暂无商品。", vm.EmptyCatalogText);
        Assert.IsFalse(vm.HasShopAnnouncement);
        CollectionAssert.AreEqual(new[] { 21, 22 }, cartCalls);
    }

    [TestMethod]
    public async Task ClearShopInvalidatesAnUnfinishedDirectoryLookup()
    {
        var gate = new TaskCompletionSource<ShopDirectoryEntry?>();
        var services = Substitution<IShopWorkspaceService>((method, args) => gate.Task);
        var context = new ShopContext(services);
        var pending = context.SetShopAsync(21);
        context.ClearShop();
        gate.SetResult(new(21, "迟到店铺", "", "", false));
        await pending;
        Assert.IsNull(context.CurrentShopId);
    }

    [TestMethod]
    public async Task RealShopBundlesKeepSeparateIdentityAndDoNotConsumeProductPagination()
    {
        var bundle = new StoreBundleOption(1, "本店组合", 299, 10, [new(1, "头盔", 1), new(2, "冰爪", 2)]);
        var (vm, _, _, _) = Create(bundles: [bundle], pageSize: 1, productTotal: 2);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 });
        await vm.InitializeAsync();
        Assert.HasCount(2, vm.Products);
        Assert.AreEqual(1, vm.Products.Single(item => item.Bundle is null).Id);
        var card = vm.Products.Single(item => item.Bundle is not null);
        Assert.AreEqual(0, card.Id);
        Assert.AreSame(bundle, card.Bundle);
        Assert.AreEqual(299m, card.Price);
        Assert.IsTrue(vm.HasMoreItems);
        Assert.AreEqual("http://localhost/platform-admin-api/share/shops/21/bundles/1",
            eShop.ClientApp.Services.Catalog.ProductShareLinks.Create("http://localhost", card));
        await vm.LoadMoreCommand.ExecuteAsync(null);
        Assert.HasCount(3, vm.Products);
        Assert.HasCount(1, vm.Products.Where(item => item.Bundle is not null));
        Assert.IsFalse(vm.HasMoreItems);
    }

    [TestMethod, DoNotParallelize]
    public async Task SavedShopPromotionInvalidatesOnlyThatShopsCachedCards()
    {
        var (vm, _, calls, _) = Create();
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 });
        await vm.InitializeAsync();
        var loaded = calls.Count;
        CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send<eShop.ClientApp.Messages.ShopCatalogChangedMessage>(new(22));
        await vm.InitializeAsync();
        Assert.AreEqual(loaded, calls.Count);
        CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send<eShop.ClientApp.Messages.ShopCatalogChangedMessage>(new(21));
        await vm.InitializeAsync();
        Assert.AreEqual(loaded + 1, calls.Count);
    }

    [TestMethod]
    public async Task DetailsNavigationOpensSameShopProductOrBundleInsteadOfWorkspace()
    {
        var routes = new List<(string Route, int Shop)>();
        var (vm, _, _, _) = Create(routes, bundles: [new(1, "组合", 299, 5, [new(1, "头盔", 1), new(2, "冰爪", 2)])]);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 });
        await vm.InitializeAsync();
        foreach (var item in vm.Products) await vm.ViewCatalogDetailsCommand.ExecuteAsync(item);
        Assert.HasCount(2, routes);
        Assert.IsTrue(routes.All(route => route == ("ViewCatalogItem", 21)));
    }

    [TestMethod]
    public async Task DetailCartActionUsesCapturedShopAndRejectsLaterShopChanges()
    {
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "detail-cart-user", PreferredUsername = "detail-cart-user", Name = "客户" });
        var routes = new List<(string Route, int Shop)>();
        var queries = new List<IDictionary<string, object>>();
        var (vm, context, _, _) = Create(routes, detailQueries: queries, customers: customers);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 });
        await vm.InitializeAsync();
        await vm.ViewCatalogDetailsCommand.ExecuteAsync(vm.Products[0]);
        var detail = queries.Single();
        var header = (eShop.ClientApp.Models.Catalog.CatalogDetailHeader)detail["ShopHeader"];
        Assert.AreEqual(21, header.ShopId); Assert.AreEqual("店铺 21", header.Name);
        Assert.IsTrue(((Func<bool>)detail["CanEditShopCart"])());
        await ((Func<Task>)detail["ShopCartAction"])();
        Assert.AreEqual(("StoreCheckout", 21), routes.Last()); Assert.AreEqual(true, queries.Last()["lockShop"]);
        await context.SetShopAsync(22);
        var navigations = routes.Count;
        await ((Func<Task>)detail["ShopCartAction"])();
        Assert.AreEqual(navigations, routes.Count);
        Assert.IsFalse(((Func<bool>)detail["CanEditShopCart"])());
    }

    [TestMethod]
    public async Task BundleSearchDoesNotLeakUnmatchedOrUnavailableCombinations()
    {
        var (vm, _, _, _) = Create(bundles: [
            new(1, "本店组合", 299, 10, [new(1, "头盔", 1), new(2, "冰爪", 2)]),
            new(2, "缺货组合", 20, 0, [new(1, "头盔", 1), new(2, "冰爪", 1)])]);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 });
        await vm.InitializeAsync();
        Assert.HasCount(1, vm.Products.Where(item => item.Bundle is not null));
        vm.BarcodeText = "不匹配";
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.HasCount(0, vm.Products.Where(item => item.Bundle is not null));
        await vm.ReturnToPlatformCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.Products.All(item => item.Bundle is null));
    }

    [TestMethod]
    [DataRow("shop")]
    [DataRow("signout")]
    [DataRow("other-account")]
    [DataRow("same-account-new-session")]
    public async Task OpenDetailInvalidatesThroughCustomerEventsAndRejectsBothOldActions(string change)
    {
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "detail-owner", PreferredUsername = "detail-owner", Name = "原客户" });
        var routes = new List<(string Route, int Shop)>();
        var queries = new List<IDictionary<string, object>>();
        var (catalog, shops, _, cartCalls) = Create(routes, detailQueries: queries,
            customers: customers, bindShopToCustomer: true);
        catalog.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 });
        await catalog.InitializeAsync();
        Assert.IsTrue(customers.Current.Scope.IsAuthenticated, "Fixture customer must remain authenticated after initialization.");
        Assert.AreEqual(21, shops.CurrentShopId, "Fixture must remain in its original shop.");
        Assert.AreEqual(21, catalog.Products[0].ShopId);
        customers.TrySetBasketCount(customers.Current.Scope, 21, 3);
        await catalog.ViewCatalogDetailsCommand.ExecuteAsync(catalog.Products[0]);
        var query = queries.Single();
        var originalHeader = (eShop.ClientApp.Models.Catalog.CatalogDetailHeader)query["ShopHeader"];
        var logo = Microsoft.Maui.Controls.ImageSource.FromFile("original-shop-logo.png");
        query["ShopHeader"] = originalHeader with { Logo = logo };
        var detail = new CatalogItemViewModel(null!, new MockNavigationService(), customers);
        detail.ApplyQueryAttributes(query);
        detail.ActivateDetails();
        try
        {
            Assert.IsTrue(detail.CanEditShopCart);
            Assert.AreEqual(3, detail.ShopCartCount);
            Assert.AreEqual("原客户", detail.DetailCustomerName);

            if (change == "shop")
                await shops.SetShopAsync(22);
            else
            {
                customers.Clear();
                if (change != "signout")
                {
                    customers.TrySetIdentity(customers.Current.Scope, new()
                    {
                        UserId = change == "other-account" ? "other-customer" : "detail-owner",
                        PreferredUsername = change == "other-account" ? "other-customer" : "detail-owner",
                        Name = "新会话客户"
                    });
                    await shops.SetShopAsync(21);
                }
            }
            // A nonzero count belonging to the new scope must not appear on the old detail.
            customers.TrySetBasketCount(customers.Current.Scope, shops.CurrentShopId ?? 21, 17);
            Assert.AreEqual(originalHeader.Name, detail.HeaderName);
            Assert.AreSame(logo, detail.HeaderLogo);
            Assert.IsFalse(detail.CanEditShopCart);
            Assert.IsFalse(detail.HasShopCartItems);
            Assert.AreEqual(0, detail.ShopCartCount);
            Assert.AreEqual("", detail.DetailCustomerName);
            Assert.AreEqual(0, ((Func<int>)query["ReadShopCartCount"])());

            var navigations = routes.Count;
            var requests = cartCalls.Count;
            await detail.ViewShopCartCommand.ExecuteAsync(null);
            await ((Func<Task>)query["ShopCartAction"])();
            await detail.AddCatalogItemCommand.ExecuteAsync(null);
            Assert.AreEqual(navigations, routes.Count);
            Assert.AreEqual(requests, cartCalls.Count);
            Assert.AreEqual(17, customers.GetBasketCount(shops.CurrentShopId ?? 21));
        }
        finally { detail.DeactivateDetails(); }
    }

    private static (CatalogViewModel Vm, ShopContext Context, List<(int, string?, int?)> Calls, List<int> CartCalls)
        Create(List<(string Route, int Shop)>? routes = null, ShopProduct? sample = null,
            StoreBundleOption[]? bundles = null, int pageSize = 20, int productTotal = 24,
            List<IDictionary<string, object>>? detailQueries = null, CustomerContext? customers = null,
            bool bindShopToCustomer = false)
    {
        var calls = new List<(int, string?, int?)>();
        var cartCalls = new List<int>();
        var directory = Substitution<IShopWorkspaceService>((method, args) =>
        {
            if (method.Name == nameof(IShopWorkspaceService.GetStoreDirectoryEntryAsync))
                return Task.FromResult<ShopDirectoryEntry?>((int)args[0]! == 21
                    ? new(21, "店铺 21", "", "", false, CoverImageUrl: "https://localhost/cover", Announcement: "本周公告", IsStaff: true)
                    : new(22, "店铺 22", "", "", false));
            if (method.Name != nameof(IShopWorkspaceService.GetStoreProductsAsync))
                throw new NotSupportedException(method.Name);

            var id = (int)args[0]!;
            var product = (int?)args[9];
            calls.Add((id, args[3] as string, product));
            var data = id != 21 ? [] : product switch
            {
                null => new List<ShopProduct> {sample ?? new() {Id = (int)args[2]! + 1, Name = "本店"}},
                99 => new List<ShopProduct> {new() {Id = 99, Name = "焦点商品"}},
                _ => []
            };
            return Task.FromResult(new ShopProductPage((int)args[2]!, pageSize, product is null && id == 21 ? productTotal : data.Count, data));
        });
        var commerce = Substitution<IStoreCommerceService>((method, args) =>
        {
            if (method.Name == nameof(IStoreCommerceService.GetStoreBundleOptionsAsync))
                return Task.FromResult((int)args[0]! == 21 ? bundles ?? [] : Array.Empty<StoreBundleOption>());
            if (method.Name != nameof(IStoreCommerceService.GetStoreCartAsync))
                throw new NotSupportedException(method.Name);
            var id = (int)args[0]!;
            cartCalls.Add(id);
            return Task.FromResult(new StoreCart(0, "CNY", id == 21
                ? [new(1, Guid.Empty, "本店", 1m, 3, 10, true, false, true)]
                : []));
        });
        var basket = new BasketMockService();
        var catalog = new CatalogMockService();
        var order = new OrderMockService();
        IIdentityService identity = bindShopToCustomer ? Substitution<IIdentityService>((method, _) =>
        {
            if (method.Name == nameof(IIdentityService.GetUserInfoAsync))
            {
                var current = customers!.Current;
                return Task.FromResult(current.Scope.IsAuthenticated
                    ? new eShop.ClientApp.Models.User.UserInfo { UserId = current.Scope.UserId, PreferredUsername = current.Scope.UserId, Name = current.Name }
                    : eShop.ClientApp.Models.User.UserInfo.Default);
            }
            throw new NotSupportedException(method.Name);
        }) : new IdentityMockService();
        var environment = new AppEnvironmentService(basket, basket, catalog, catalog, order, order, identity, identity);
        environment.UpdateDependencies(true);
        var context = new ShopContext(directory, bindShopToCustomer ? customers : null);
        var navigation = routes is null ? new MockNavigationService() : Substitution<INavigationService>((method, args) =>
        {
            if (method.Name == nameof(INavigationService.NavigateToAsync))
            {
                var query = args[1] as IDictionary<string, object>;
                routes.Add(((string)args[0]!, query?.TryGetValue("shopId", out var shop) == true ? (int)shop : 0));
                if (query is not null) detailQueries?.Add(query);
            }
            return Task.CompletedTask;
        });
        return (new CatalogViewModel(environment, null!, navigation, shopContext: context,
            shopDirectory: directory, storeCommerce: commerce, customerContext: customers), context, calls, cartCalls);
    }

    private static T Substitution<T>(Func<MethodInfo, object?[], object?> invoke) where T : class
    {
        var service = DispatchProxy.Create<T, ServiceDouble>();
        ((ServiceDouble)(object)service).Call = invoke;
        return service;
    }

    public class ServiceDouble : DispatchProxy
    {
        internal Func<MethodInfo, object?[], object?> Call { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args ?? []);
    }
}
