using System.Reflection;
using ClientApp.UnitTests.Mocks;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class CatalogItemViewModelTests
{
    [TestMethod]
    [DataRow(true,false)]
    [DataRow(false,false)]
    [DataRow(true,true)]
    [DataRow(false,true)]
    public async Task DetailsCloseOnlyAfterConfirmedCartSuccess(bool acknowledged,bool bundle)
    {
        var customers=new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="buyer",PreferredUsername="buyer"});
        customers.TrySetShop(customers.Current.Scope,new(21,"店铺","","",false));
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed=0;
        var item=new CatalogItem{Id=bundle?0:1,ShopId=21,Price=20};
        if(bundle)item.Bundle=new eShop.StoreCommerce.StoreBundleOption(9,"成套商品",20,4,[new(1,"衣服",2)]);
        var vm=new CatalogItemViewModel(_appEnvironmentService,_navigationService,customers);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{["CatalogItem"]=item,
            ["TryAddAction"]=(Func<Task<bool>>)(()=>completion.Task),
            ["DismissAction"]=(Func<Task>)(()=>{closed++;return Task.CompletedTask;})});
        var pending=vm.AddCatalogItemCommand.ExecuteAsync(null);
        Assert.AreEqual(0,closed);
        completion.SetResult(acknowledged);await pending;
        Assert.AreEqual(acknowledged?1:0,closed);
        Assert.AreEqual(21,customers.CurrentShop?.Id);
        Assert.IsTrue(customers.Current.Scope.IsAuthenticated);
        Assert.AreEqual(bundle?"整套加入购物车":"加入购物车",vm.AddCartCaption);
    }

    [TestMethod]
    public async Task GuestAddDoesNotCloseDetailOrAttemptPrivateMutation()
    {
        var customers=new CustomerContext();customers.TrySetShop(customers.Current.Scope,new(21,"店铺","","",false));
        var calls=0;var closed=0;
        var vm=new CatalogItemViewModel(_appEnvironmentService,_navigationService,customers);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{["CatalogItem"]=new CatalogItem{Id=1,ShopId=21,Price=10},
            ["TryAddAction"]=(Func<Task<bool>>)(()=>{calls++;return Task.FromResult(true);}),
            ["DismissAction"]=(Func<Task>)(()=>{closed++;return Task.CompletedTask;})});
        await vm.AddCatalogItemCommand.ExecuteAsync(null);
        Assert.AreEqual(0,calls);Assert.AreEqual(0,closed);Assert.Contains("登录",vm.Message);
    }

    [TestMethod]
    public async Task ShopDetailShowsCurrentCustomerAndPrivateMessageBadgeWithoutDependingOnCartEditing()
    {
        var customers=new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope,new() {UserId="customer-a",PreferredUsername="alice"});
        customers.TrySetShop(customers.Current.Scope,new(7,"店铺A","","",false));
        customers.TrySetUnreadCount(customers.Current.Scope,4);
        var navigation=new MessageNavigation();
        var vm=new CatalogItemViewModel(_appEnvironmentService,navigation,customers);
        vm.ApplyQueryAttributes(new Dictionary<string,object> { ["CatalogItem"]=new CatalogItem {Id=1,ShopId=7,Name="测试商品",Price=10} });
        vm.ActivateDetails();
        Assert.IsFalse(vm.CanEditShopCart);Assert.AreEqual("alice",vm.DetailCustomerName);
        Assert.IsTrue(vm.CanOpenPrivateMessages);Assert.AreEqual("4",vm.DetailUnreadBadgeText);
        customers.TrySetUnreadCount(customers.Current.Scope,99);Assert.AreEqual("99",vm.DetailUnreadBadgeText);
        customers.TrySetUnreadCount(customers.Current.Scope,100);Assert.AreEqual("...",vm.DetailUnreadBadgeText);
        await vm.ViewPrivateMessagesCommand.ExecuteAsync(null);Assert.AreEqual("Notifications",navigation.Route);Assert.AreEqual(1,navigation.Calls);
        customers.TrySetUnreadCount(customers.Current.Scope,0);Assert.IsFalse(vm.HasDetailUnreadMessages);
        customers.TrySetShop(customers.Current.Scope,new(8,"店铺B","","",false));
        Assert.AreEqual("",vm.DetailCustomerName);Assert.IsFalse(vm.CanOpenPrivateMessages);
        await vm.ViewPrivateMessagesCommand.ExecuteAsync(null);Assert.AreEqual(1,navigation.Calls);
        customers.TrySetShop(customers.Current.Scope,new(7,"店铺A","","",false));
        customers.TrySetIdentity(customers.Current.Scope,new() {UserId="customer-b",PreferredUsername="bob"});
        customers.TrySetUnreadCount(customers.Current.Scope,8);
        Assert.AreEqual("",vm.DetailCustomerName);Assert.AreEqual(0,vm.DetailUnreadCount);
        await vm.ViewPrivateMessagesCommand.ExecuteAsync(null);Assert.AreEqual(1,navigation.Calls);
        vm.DeactivateDetails();
    }
    private sealed class MessageNavigation : INavigationService
    {
        public string? Route;public int Calls;
        public Task InitializeAsync()=>Task.CompletedTask;
        public void SetAuthenticationState(bool value) { }
        public Task PopAsync()=>Task.CompletedTask;
        public Task NavigateToAsync(string route,IDictionary<string,object>? parameters=null) { Route=route;Calls++;return Task.CompletedTask; }
    }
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

    [TestMethod]
    public async Task PreviewHasSeparateEnterActionAndCannotAddOrEditCart()
    {
        var entered = 0; var added = 0; var valid = true;
        var vm = new CatalogItemViewModel(_appEnvironmentService, _navigationService);
        vm.ApplyQueryAttributes(new Dictionary<string, object>
        {
            ["CatalogItem"] = new CatalogItem { Id = 1, ShopId = 21 }, ["IsPreview"] = true,
            ["EnterShopAction"] = (Func<Task>)(() => { entered++; return Task.CompletedTask; }),
            ["CanEnterShop"] = (Func<bool>)(() => valid),
            ["AddAction"] = (Func<Task>)(() => { added++; return Task.CompletedTask; })
        });
        Assert.IsTrue(vm.CanEnterShop); Assert.IsFalse(vm.CanAddToCart); Assert.IsFalse(vm.CanEditShopCart);
        await vm.AddCatalogItemCommand.ExecuteAsync(null);
        Assert.AreEqual(0, added);
        await vm.EnterShopCommand.ExecuteAsync(null);
        Assert.AreEqual(1, entered);
        valid = false;
        await vm.EnterShopCommand.ExecuteAsync(null);
        Assert.AreEqual(1, entered);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["CatalogItem"] = new CatalogItem { Id = 2 } });
        Assert.IsFalse(vm.IsPreview); Assert.IsTrue(vm.CanAddToCart); Assert.IsFalse(vm.CanEnterShop);
    }

    [TestMethod]
    public async Task PreviewModelThumbnailAndOptionSelectionNeverEnterShopAndSelectionSurvivesExplicitEntry()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var entered = 0;
        var selection = new CatalogDetailSelection();
        var item = new CatalogItem { Id = 1, ShopId = 21, Price = 100,
            Variants = new([new(a, "型号", "基础款", 0, Required: true), new(b, "型号", "升级款", 20, Required: true)], []) };
        var vm = new CatalogItemViewModel(_appEnvironmentService, _navigationService);
        vm.ApplyQueryAttributes(new Dictionary<string, object> {
            ["CatalogItem"] = item, ["IsPreview"] = true, ["DetailSelection"] = selection,
            ["CanEnterShop"] = (Func<bool>)(() => true),
            ["EnterShopAction"] = (Func<Task>)(() => { entered++; return Task.CompletedTask; }) });
        Assert.IsNull(vm.SelectedUnitPrice);
        vm.SelectPhotoCommand.Execute(vm.PhotoChoices.Single(photo => photo.ValueId == b));
        Assert.AreEqual(120m, vm.SelectedUnitPrice);
        Assert.Contains("暂无专属图", vm.PhotoCaption);
        vm.OptionRows[0].Selected = vm.OptionRows[0].Options.Single(option => option.Id == a);
        vm.OptionRows[0].Selected = null!; // Native picker initialization must not erase a saved choice.
        Assert.AreEqual(a, vm.OptionRows[0].Selected.Id);
        vm.NextPhotoCommand.Execute(null); vm.PreviousPhotoCommand.Execute(null);
        Assert.AreEqual(0, entered);
        Assert.AreEqual(100m, item.Price);
        Assert.IsFalse(vm.CanAddToCart);
        await vm.EnterShopCommand.ExecuteAsync(null);
        Assert.AreEqual(1, entered);

        Guid[]? added = null;
        var details = new CatalogItemViewModel(_appEnvironmentService, _navigationService);
        details.ApplyQueryAttributes(new Dictionary<string, object> {
            ["CatalogItem"] = item, ["DetailSelection"] = selection,
            ["AddSelectionAction"] = (Func<Guid[], Task>)(ids => { added = ids; return Task.CompletedTask; }) });
        Assert.AreEqual(a, details.OptionRows[0].Selected.Id);
        details.ApplyQueryAttributes(new Dictionary<string, object>());
        Assert.AreSame(item, details.CatalogItem);
        Assert.AreEqual(a, details.OptionRows[0].Selected.Id);
        Assert.AreEqual(100m, details.SelectedUnitPrice);
        await details.AddCatalogItemCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { a }, added);
    }

    [TestMethod]
    public async Task LateGalleryFromPreviousProductCannotReplaceNewProductsPhotos()
    {
        var oldResult = new TaskCompletionSource<List<ProductGalleryImage>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldKey = Guid.NewGuid(); var newKey = Guid.NewGuid(); var reads = new List<int>();
        var service = DispatchProxy.Create<IShopWorkspaceService, GalleryDouble>();
        ((GalleryDouble)(object)service).Call = (method, args) => method.Name switch {
            nameof(IShopWorkspaceService.GetPublishedProductGalleryAsync) => (int)args[1]! == 1
                ? oldResult.Task : Task.FromResult(new List<ProductGalleryImage> { new(newKey, true, 0) }),
            nameof(IShopWorkspaceService.GetPublishedProductGalleryPhotoAsync) => Read(),
            _ => throw new NotSupportedException(method.Name)
        };
        Task<byte[]> Read() { reads.Add(2); return Task.FromResult(new byte[] { 1, 2, 3 }); }
        var vm = new CatalogItemViewModel(_appEnvironmentService, _navigationService, galleryService: service);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["CatalogItem"] = new CatalogItem { Id = 1, ShopId = 21 } });
        var oldLoad = vm.InitializeAsync();
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["CatalogItem"] = new CatalogItem { Id = 2, ShopId = 22 } });
        await vm.InitializeAsync();
        oldResult.SetResult([new(oldKey, true, 0)]); await oldLoad;
        Assert.HasCount(1, reads);
        Assert.AreEqual(newKey, vm.PhotoChoices.Single().Key);
    }

    [TestMethod]
    public async Task GalleryArrowsRotatePhotosWithoutEnteringShopOrChangingPrice()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var entered = 0;
        var service = DispatchProxy.Create<IShopWorkspaceService, GalleryDouble>();
        ((GalleryDouble)(object)service).Call = (method, args) => method.Name switch {
            nameof(IShopWorkspaceService.GetPublishedProductGalleryAsync) => Task.FromResult(new List<ProductGalleryImage> { new(first, true, 0), new(second, false, 1) }),
            nameof(IShopWorkspaceService.GetPublishedProductGalleryPhotoAsync) => Task.FromResult(new byte[] { 1, 2, 3 }),
            _ => throw new NotSupportedException(method.Name)
        };
        var vm = new CatalogItemViewModel(_appEnvironmentService, _navigationService, galleryService: service);
        vm.ApplyQueryAttributes(new Dictionary<string, object> {
            ["CatalogItem"] = new CatalogItem { Id = 1, ShopId = 21, Price = 100 }, ["IsPreview"] = true,
            ["CanEnterShop"] = (Func<bool>)(() => true),
            ["EnterShopAction"] = (Func<Task>)(() => { entered++; return Task.CompletedTask; }) });
        await vm.InitializeAsync(); var initial = vm.SelectedPhoto;
        Assert.IsTrue(vm.HasSeveralPhotos);
        vm.NextPhotoCommand.Execute(null); Assert.AreNotSame(initial, vm.SelectedPhoto);
        vm.PreviousPhotoCommand.Execute(null); Assert.AreSame(initial, vm.SelectedPhoto);
        Assert.AreEqual(0, entered); Assert.AreEqual(100m, vm.SelectedUnitPrice);
    }

    public class GalleryDouble : DispatchProxy
    {
        internal Func<MethodInfo, object?[], object?> Call { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args ?? []);
    }

}
