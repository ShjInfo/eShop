using ClientApp.UnitTests.Mocks;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Identity;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class CatalogItemViewModelTests
{
    private readonly INavigationService _navigationService;
    private readonly IAppEnvironmentService _appEnvironmentService;

    public CatalogItemViewModelTests()
    {
        _navigationService = new MockNavigationService();
        var mockCatalogService = new CatalogMockService();
        var mockOrderService = new OrderMockService();
        var mockIdentityService = new IdentityMockService();
        var mockBasketService = new BasketMockService();

        _appEnvironmentService =
            new AppEnvironmentService(
                mockBasketService, mockBasketService,
                mockCatalogService, mockCatalogService,
                mockOrderService, mockOrderService,
                mockIdentityService, mockIdentityService);

        _appEnvironmentService.UpdateDependencies(true);
    }

    [TestMethod]
    public void AddCatalogItemCommandIsNotNullTest()
    {
        var CatalogItemViewModel = new CatalogItemViewModel(_appEnvironmentService, _navigationService);
        Assert.IsNotNull(CatalogItemViewModel.AddCatalogItemCommand);
    }
    
    [TestMethod]
    public async Task AddCatalogItemCommandSendsAddProductMessageTest()
    {
        bool messageReceived = false;

        var catalogItemViewModel = new CatalogItemViewModel(_appEnvironmentService, _navigationService);

        catalogItemViewModel.CatalogItem = new CatalogItem {Id = 123, Name = "test", Price = 1.23m,};
        
        WeakReferenceMessenger.Default
            .Register<CatalogItemViewModelTests, ProductCountChangedMessage>(
                this,
                (_, message) =>
                {
                    messageReceived = true;
                });
        
        await catalogItemViewModel.AddCatalogItemCommand.ExecuteUntilComplete();

        Assert.IsTrue(messageReceived);
    }

    [TestMethod]
    public async Task ShopDetailsUseOriginatingCatalogAddActionInsteadOfPlatformBasket()
    {
        var vm = new CatalogItemViewModel(_appEnvironmentService, _navigationService);
        var calls = 0;
        vm.ApplyQueryAttributes(new Dictionary<string, object>
        {
            ["CatalogItem"] = new CatalogItem { Id = 0, ShopId = 21, Price = 299 },
            ["AddAction"] = (Func<Task>)(() => { calls++; return Task.CompletedTask; })
        });
        await vm.AddCatalogItemCommand.ExecuteAsync(null);
        Assert.AreEqual(1, calls);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["CatalogItem"] = new CatalogItem { ShopId = 22 } });
        await vm.AddCatalogItemCommand.ExecuteAsync(null);
        Assert.AreEqual(1, calls);
        Assert.Contains("所属店铺", vm.Message);
    }

    [TestMethod]
    public void ActivityDetailsRefreshAtOfferBoundaryAndStopObservingAfterDismissal()
    {
        var vm = new CatalogItemViewModel(_appEnvironmentService, _navigationService);
        var now = DateTimeOffset.UtcNow;
        var item = new CatalogItem { Price = 100, Variants = new([], [], Offer: new(true, 20, now.AddSeconds(1), now.AddHours(1))) };
        vm.CatalogItem = item;
        var changes = 0;
        vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(vm.PromotionDetails)) changes++; };
        item.RefreshPromotion(now.AddSeconds(2));
        Assert.IsTrue(vm.PromotionDetails.Any(row => row.Title.Contains("进行中")));
        Assert.IsTrue(changes > 0);
        vm.DeactivateDetails(); changes = 0;
        item.RefreshPromotion(now.AddHours(2));
        Assert.AreEqual(0, changes);
    }

    [TestMethod]
    public async Task ShopHeaderPinsBrandAndRefreshesOnlyItsOwnCartCount()
    {
        var vm = new CatalogItemViewModel(_appEnvironmentService, _navigationService);
        var logo = ImageSource.FromFile("shop21.png");
        var count = 3; var current = true; var opened = 0;
        vm.ApplyQueryAttributes(new Dictionary<string, object>
        {
            ["CatalogItem"] = new CatalogItem { Id = 1, ShopId = 21 },
            ["ShopHeader"] = new CatalogDetailHeader(21, "店铺21", logo, Colors.Teal),
            ["CanEditShopCart"] = (Func<bool>)(() => current),
            ["ReadShopCartCount"] = (Func<int>)(() => count),
            ["ShopCartAction"] = (Func<Task>)(() => { opened++; return Task.CompletedTask; }),
            ["AddAction"] = (Func<Task>)(() => { count++; return Task.CompletedTask; })
        });
        Assert.AreEqual("店铺21", vm.HeaderName); Assert.AreSame(logo, vm.HeaderLogo);
        Assert.IsFalse(vm.UseHeaderInitial); Assert.IsTrue(vm.CanEditShopCart); Assert.AreEqual(3, vm.ShopCartCount);
        await vm.AddCatalogItemCommand.ExecuteAsync(null);
        Assert.AreEqual(4, vm.ShopCartCount);
        await vm.ViewShopCartCommand.ExecuteAsync(null); Assert.AreEqual(1, opened);
        current = false; vm.ActivateDetails();
        Assert.AreEqual("店铺21", vm.HeaderName); Assert.AreSame(logo, vm.HeaderLogo);
        Assert.IsFalse(vm.CanEditShopCart); Assert.AreEqual(0, vm.ShopCartCount);
        await vm.ViewShopCartCommand.ExecuteAsync(null); Assert.AreEqual(1, opened);
    }

    [TestMethod]
    public void OtherShopBrandCannotEnableThisProductsCart()
    {
        var vm = new CatalogItemViewModel(_appEnvironmentService, _navigationService);
        vm.ApplyQueryAttributes(new Dictionary<string, object>
        {
            ["CatalogItem"] = new CatalogItem { ShopId = 21 },
            ["ShopHeader"] = new CatalogDetailHeader(22, "其他店", null!, Colors.Teal),
            ["CanEditShopCart"] = (Func<bool>)(() => true),
            ["ShopCartAction"] = (Func<Task>)(() => Task.CompletedTask)
        });
        Assert.AreEqual("店铺 21", vm.HeaderName);
        Assert.IsTrue(vm.UseHeaderInitial); Assert.IsFalse(vm.CanEditShopCart);
    }

}
