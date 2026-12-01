using System.Reflection;
using ClientApp.UnitTests.Mocks;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class CatalogShopModeTests
{
    [TestMethod]
    public async Task GuestMapEntryFocusesProductWithoutPrivateCartRefresh()
    {
        var customers=new CustomerContext();var (vm,shops,_,carts)=Create(customers:customers,bindShopToCustomer:true);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{["shopId"]=21,["productId"]=99,["browseShop"]=true});await vm.InitializeAsync();
        Assert.AreEqual(21,shops.CurrentShopId);Assert.AreEqual(99,vm.FocusedProduct?.Id);Assert.HasCount(0,carts);Assert.AreEqual("退店",vm.AccountActionText);
    }
    [TestMethod]
    public async Task MapEntryShowsOnlyShopProductsAndShopFiltersWithoutAutomaticPos()
    {
        var (vm,context,calls,_)=Create();
        vm.ApplyQueryAttributes(new Dictionary<string,object>{["shopId"]=21,["productId"]=99,["browseShop"]=true});
        await vm.InitializeAsync();
        Assert.AreEqual(21,context.CurrentShopId);Assert.AreEqual("店铺 21",vm.ShopName);
        Assert.IsTrue(vm.CanOpenPos);Assert.IsFalse(vm.IsCashierMode);
        Assert.AreEqual("退店",vm.AccountActionText);
        Assert.AreEqual(99,vm.FocusedProduct?.Id);
        Assert.IsTrue(vm.Products.All(p=>p.ShopId==21));
        CollectionAssert.AreEqual(new[]{"本店分类"},vm.Types.Select(x=>x.Value.Type).ToArray());
        CollectionAssert.AreEqual(new[]{"本店品牌"},vm.Brands.Select(x=>x.Value.Brand).ToArray());
        Assert.HasCount(0,vm.FilterGroups);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{["shopId"]=22,["browseShop"]=true});await vm.InitializeAsync();
        Assert.HasCount(0,vm.Types);Assert.HasCount(0,vm.Products);Assert.IsNull(vm.FocusedProduct);
    }
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InShopFeaturedProductOpensDetailsWithoutAnotherEnterShopStep(bool signedIn)
    {
        var routes = new List<(string Route, int Shop)>();
        var queries = new List<IDictionary<string, object>>();
        var customers=new CustomerContext();
        if(signedIn)customers.TrySetIdentity(customers.Current.Scope,new(){UserId="buyer",PreferredUsername="buyer"});
        var (vm, shops, _, carts) = Create(routes, detailQueries: queries,customers:customers,bindShopToCustomer:true);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 });
        await vm.InitializeAsync();
        await vm.OpenFeaturedCommand.ExecuteAsync(new StorefrontProduct(99, "焦点商品", 10));
        Assert.AreEqual(21, shops.CurrentShopId);
        Assert.AreEqual(("ShopCatalogItem", 21), routes.Last());
        Assert.IsFalse(queries.Last().ContainsKey("IsPreview"));
        Assert.IsFalse(queries.Last().ContainsKey("EnterShopAction"));
        if(!signedIn)Assert.HasCount(0,carts);
        Assert.AreEqual(99, ((eShop.ClientApp.Models.Catalog.CatalogItem)queries.Last()["CatalogItem"]).Id);
    }

    [TestMethod]
    public async Task IntroductionExpansionAndMessageScopeResetWhenChangingShopOrCustomer()
    {
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "storefront-customer", PreferredUsername = "customer" });
        var (vm, shops, _, _) = Create(customers: customers, bindShopToCustomer: true);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 });
        await vm.InitializeAsync();
        Assert.AreEqual("搜索本店商品", vm.SearchPlaceholder);
        Assert.AreEqual(2, vm.ShopIntroductionMaxLines);
        var original = vm.StorefrontCustomerScope;
        Assert.IsTrue(vm.MatchesStorefrontScope(21, original));
        vm.ToggleShopIntroductionCommand.Execute(null);
        Assert.AreEqual(-1, vm.ShopIntroductionMaxLines);
        Assert.AreEqual("收起", vm.ShopIntroductionToggleText);
        await shops.SetShopAsync(22); await vm.InitializeAsync();
        Assert.IsFalse(vm.IsShopIntroductionExpanded);
        Assert.AreEqual(2, vm.ShopIntroductionMaxLines);
        Assert.IsFalse(vm.MatchesStorefrontScope(21, original));
        Assert.IsTrue(vm.MatchesStorefrontScope(22, original));
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "other-customer", PreferredUsername = "other" });
        Assert.IsFalse(vm.MatchesStorefrontScope(22, original));
        await vm.ReturnToPlatformCommand.ExecuteAsync(null);
        Assert.AreEqual("搜索商品、品牌或店铺", vm.SearchPlaceholder);
    }

    [TestMethod]
    public async Task ShopIntroductionComesFromSelectedShopAndDoesNotReuseAnnouncementOrLeakToPlatform()
    {
        var (vm,shops,_,_)=Create();
        vm.ApplyQueryAttributes(new Dictionary<string,object> { ["shopId"]=21 });await vm.InitializeAsync();
        Assert.IsTrue(vm.HasShopIntroduction);Assert.AreEqual("申请时的店铺21介绍",vm.ShopIntroduction);
        Assert.AreNotEqual(vm.ShopAnnouncement,vm.ShopIntroduction);
        await shops.SetShopAsync(22);await vm.InitializeAsync();
        Assert.AreEqual("申请时的店铺22介绍",vm.ShopIntroduction);
        await vm.ReturnToPlatformCommand.ExecuteAsync(null);
        Assert.AreEqual("",vm.ShopIntroduction);Assert.IsFalse(vm.HasShopIntroduction);
    }
    [TestMethod]
    public async Task DetailCloseKeepsOriginShopAndHeaderExitClearsShopWithoutSigningOut()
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
        Assert.HasCount(1, routes);
        Assert.AreEqual(("ViewCatalogItem", 21), routes.Last());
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
    public async Task ShopOfferReachesProductCardsWithoutLeakingToPlatformProducts()
    {
        var now = DateTimeOffset.UtcNow;
        var offer = new ShopProductOffer(true, 20, now.AddMinutes(-1), now.AddHours(1));
        var (vm, _, _, _) = Create(sample: new ShopProduct
        {
            Id = 1, Name = "活动商品", Price = 100, Variants = new([], [], Offer: offer)
        });
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21 });
        await vm.InitializeAsync();
        var item = vm.Products.Single();
        Assert.AreEqual(80m, item.DisplayPrice);
        Assert.AreSame(offer, item.Variants.Offer);
        Assert.Contains("限时8折", item.PromotionText);
        await vm.ReturnToPlatformCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.Products.All(product => !product.HasActiveOffer));
    }

    [TestMethod]
    public async Task ShopLinkLoadsHeaderAndScopeAndReturnRestoresPlatform()
    {
        var routes = new List<(string Route, int Shop)>();
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "shop-cart-customer", PreferredUsername = "customer" });
        var (vm, context, calls, cartCalls) = Create(routes, customers: customers, bindShopToCustomer: true);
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
        Assert.AreEqual(3, vm.BadgeCount);
        Assert.IsTrue(vm.Products.All(row => row.ShopId != 21));
        Assert.IsTrue(cartCalls.Contains(21)&&cartCalls.Contains(22));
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
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "shop-cart-customer", PreferredUsername = "customer" });
        var (vm, context, _, cartCalls) = Create(customers: customers, bindShopToCustomer: true);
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
        Assert.AreEqual(("CustomerCart", 0), routes.Last()); Assert.AreEqual(21,context.CurrentShopId);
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

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task DetailsKeepOriginAndHeaderEntryOpensShopCatalogWithoutPos(bool signedIn, bool bundle)
    {
        var customers = new CustomerContext();
        if (signedIn) customers.TrySetIdentity(customers.Current.Scope,
            new() { UserId = "preview-user", PreferredUsername = "preview-user" });
        var routes = new List<(string Route, int Shop)>();
        var queries = new List<IDictionary<string, object>>();
        var (catalog, shops, _, carts) = Create(routes, detailQueries: queries, customers: customers, bindShopToCustomer: true);
        await shops.SetShopAsync(22);
        carts.Clear();
        var item = new eShop.ClientApp.Models.Catalog.CatalogItem { Id = 77, ShopId = 21, Name = "预览商品",
            Bundle = bundle ? new StoreBundleOption(9, "组合", 20, 5, [new(77, "商品", 1)]) : null };
        await catalog.PreviewCatalogItemCommand.ExecuteAsync(item);
        Assert.AreEqual(22, shops.CurrentShopId);
        Assert.IsEmpty(carts);
        Assert.AreEqual(("ViewCatalogItem", 21), routes.Single());
        var preview = queries.Single();
        Assert.AreEqual(true, preview["IsPreview"]);
        Assert.AreEqual("店铺 21", ((eShop.ClientApp.Models.Catalog.CatalogDetailHeader)preview["ShopHeader"]).Name);
        Assert.AreSame(item, queries.Last()["CatalogItem"]);
        await ((Func<Task>)preview["EnterShopAction"])();
        Assert.AreEqual(("//Main/Catalog", 21), routes.Last());
        Assert.AreEqual(true, queries.Last()["browseShop"]);
        catalog.ApplyQueryAttributes(queries.Last());
        await catalog.InitializeAsync();
        Assert.IsFalse(catalog.IsCashierMode);
        Assert.AreEqual(21, shops.CurrentShopId);
        Assert.IsFalse(routes.Any(route => route.Route == "ShopPos"));
    }

    [TestMethod]
    [DataRow("shop")]
    [DataRow("account")]
    [DataRow("same-account-new-session")]
    public async Task OldDetailsCannotEnterTheirShopAfterScopeChanges(string change)
    {
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "preview-user", PreferredUsername = "preview-user" });
        var routes = new List<(string Route, int Shop)>();
        var queries = new List<IDictionary<string, object>>();
        var (catalog, shops, _, _) = Create(routes, detailQueries: queries, customers: customers, bindShopToCustomer: true);
        await shops.SetShopAsync(21);
        await catalog.PreviewCatalogItemCommand.ExecuteAsync(new() { Id = 5, ShopId = 22 });
        var preview = queries.Single();
        if (change == "shop") await shops.SetShopAsync(22);
        else
        {
            customers.Clear();
            customers.TrySetIdentity(customers.Current.Scope, new()
            {
                UserId = change == "account" ? "other-preview-user" : "preview-user", PreferredUsername = "客户"
            });
            await shops.SetShopAsync(21);
        }
        var selected = shops.CurrentShopId;
        Assert.IsFalse(((Func<bool>)preview["CanEnterShop"])());
        await ((Func<Task>)preview["EnterShopAction"])();
        Assert.AreEqual(selected, shops.CurrentShopId);
        Assert.HasCount(1, routes);
    }

    [TestMethod]
    public async Task ProductWithoutShopCannotOpenConsumerDetails()
    {
        var routes = new List<(string Route, int Shop)>();
        var queries = new List<IDictionary<string, object>>();
        var (catalog, shops, _, _) = Create(routes, detailQueries: queries);
        await shops.SetShopAsync(22);
        await catalog.PreviewCatalogItemCommand.ExecuteAsync(new() { Id = 3, ShopId = 0 });
        Assert.AreEqual(22, shops.CurrentShopId);
        await catalog.ViewCatalogDetailsCommand.ExecuteAsync(new() { Id = 3, ShopId = 0 });
        Assert.HasCount(0, queries);
        Assert.HasCount(0, routes);
        Assert.AreEqual(22, shops.CurrentShopId);
    }

    [TestMethod]
    public async Task MallUsesPublishedShopProductsAndKeepsIdenticalProductIdsInDifferentShops()
    {
        var (catalog, shops, _, _) = Create(mallPage: after => after is null
            ? new([new(0, 3, "无归属旧示例", 1, "CNY", false), new(21, 99, "店21商品", 10, "CNY", false)], 21, 99)
            : new([new(22, 99, "店22商品", 20, "CNY", false)], null, null));
        await catalog.InitializeAsync();
        Assert.IsNull(shops.CurrentShopId);
        Assert.HasCount(1, catalog.Products);
        Assert.AreEqual(21, catalog.Products[0].ShopId);
        Assert.IsTrue(catalog.HasMoreItems);
        await catalog.LoadMoreCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { 21, 22 }, catalog.Products.Select(item => item.ShopId).ToArray());
        Assert.IsFalse(catalog.HasMoreItems);
    }

    [TestMethod]
    public async Task EmptyPublicMallDoesNotFallBackToUnownedPlatformSamples()
    {
        var (catalog, _, _, _) = Create();
        await catalog.InitializeAsync();
        Assert.HasCount(0, catalog.Products);
    }

    [TestMethod]
    public async Task MallPreviewReadsTheSelectedShopsFullProductWithoutChangingShop()
    {
        var routes = new List<(string Route, int Shop)>();
        var queries = new List<IDictionary<string, object>>();
        var (catalog, shops, calls, _) = Create(routes, detailQueries: queries,
            mallPage: _ => new([new(21, 99, "列表摘要", 10, "CNY", false)], null, null));
        await catalog.InitializeAsync();
        await catalog.PreviewCatalogItemCommand.ExecuteAsync(catalog.Products.Single());
        var detail = (eShop.ClientApp.Models.Catalog.CatalogItem)queries.Single()["CatalogItem"];
        Assert.AreEqual(21, detail.ShopId);
        Assert.AreEqual(99, detail.Id);
        Assert.AreEqual("焦点商品", detail.Name);
        Assert.IsFalse(detail.IsPublicMallSummary);
        Assert.IsNull(shops.CurrentShopId);
        Assert.IsTrue(calls.Any(call => call.Item1 == 21 && call.Item3 == 99));
    }

    [TestMethod]
    public async Task ClosingInShopDetailsOnlyPopsWithoutChangingShopOrRedirectingToPos()
    {
        var routes = new List<(string Route, int Shop)>();
        var queries = new List<IDictionary<string, object>>();
        var (catalog, shops, _, _) = Create(routes, detailQueries: queries);
        catalog.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 21, ["browseShop"] = true });
        await catalog.InitializeAsync();
        await catalog.PreviewCatalogItemCommand.ExecuteAsync(catalog.Products.First());
        await ((Func<Task>)queries.Single()["DismissAction"])();
        Assert.HasCount(1, routes);
        Assert.AreEqual(21, shops.CurrentShopId);
        Assert.IsFalse(catalog.IsCashierMode);
    }

    [TestMethod]
    public async Task AddFromOtherShopsDetailsUsesProductShopWithoutEnteringIt()
    {
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "buyer", PreferredUsername = "buyer" });
        var routes = new List<(string Route, int Shop)>();
        var queries = new List<IDictionary<string, object>>();
        var writes = new List<int>();
        var (catalog, shops, _, _) = Create(routes, detailQueries: queries, customers: customers, bindShopToCustomer: true, addShops: writes);
        await shops.SetShopAsync(22);
        await catalog.PreviewCatalogItemCommand.ExecuteAsync(new() { Id = 7, ShopId = 21, Name = "商品", Price = 10 });
        var detail = new CatalogItemViewModel(null!, new MockNavigationService(), customers);
        var closed = 0;
        var query = queries.Single();
        query["DismissAction"] = (Func<Task>)(() => { closed++; return Task.CompletedTask; });
        detail.ApplyQueryAttributes(query);
        Assert.IsTrue(detail.CanAddToCart);
        await detail.AddCatalogItemCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { 21 }, writes);
        Assert.AreEqual(22, shops.CurrentShopId);
        Assert.AreEqual(1, closed);
        Assert.HasCount(1, routes);
    }

    private static (CatalogViewModel Vm, ShopContext Context, List<(int, string?, int?)> Calls, List<int> CartCalls)
        Create(List<(string Route, int Shop)>? routes = null, ShopProduct? sample = null,
            StoreBundleOption[]? bundles = null, int pageSize = 20, int productTotal = 24,
            List<IDictionary<string, object>>? detailQueries = null, CustomerContext? customers = null,
            bool bindShopToCustomer = false, Func<int?, PublicMallPage>? mallPage = null, List<int>? addShops = null)
    {
        var calls = new List<(int, string?, int?)>();
        var cartCalls = new List<int>();
        var directory = Substitution<IShopWorkspaceService>((method, args) =>
        {
            if (method.Name == nameof(IShopWorkspaceService.GetPublicMallProductsAsync))
                return Task.FromResult(mallPage?.Invoke((int?)args[0]) ?? new PublicMallPage([], null, null));
            if(method.Name==nameof(IShopWorkspaceService.GetPublicShopNavigationAsync))return Task.FromResult((int)args[0]! == 21?new ShopPublicNavigation(["本店分类"],["本店品牌"]):new ShopPublicNavigation([],[]));
            if (method.Name is nameof(IShopWorkspaceService.GetStoreDirectoryEntryAsync) or nameof(IShopWorkspaceService.GetPublicStoreDirectoryEntryAsync))
                return Task.FromResult<ShopDirectoryEntry?>((int)args[0]! == 21
                    ? new(21, "店铺 21", "", "", false, CoverImageUrl: "https://localhost/cover", Announcement: "本周公告", IsStaff: true, Introduction:" 申请时的店铺21介绍 ")
                    : new(22, "店铺 22", "", "", false, Introduction:"申请时的店铺22介绍"));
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
            if(method.Name==nameof(IStoreCommerceService.GetCheckoutStoresAsync))return Task.FromResult(new List<ShopDirectoryEntry>{new(21,"店铺 21","","",false),new(22,"店铺 22","","",false)});
            if (method.Name == nameof(IStoreCommerceService.ChangeStoreCartAsync))
            {
                addShops?.Add((int)args[0]!);
                return Task.FromResult(new StoreCart(1, "CNY", [new(7, Guid.Empty, "商品", 10, 1, 10, true, false, true)]));
            }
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
