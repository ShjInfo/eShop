using System.Net;
using System.Net.Http.Json;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;
namespace ClientApp.UnitTests.Services;
[TestClass]
public sealed class PublicShopCatalogTests
{
    [TestMethod]
    public async Task MallUsesAnonymousPublicEndpointAndPreservesShopIdentityAndCursor()
    {
        using var handler = new MallHandler();
        using var client = new HttpClient(handler);
        var service = new ShopRegistrationService(client, new MockSettingsService { GatewayCatalogEndpointBase = "https://gateway.test" }, new IdentityMockService());
        var page = await service.GetPublicMallProductsAsync(12, 7, "头盔", "日用", CancellationToken.None);
        Assert.AreEqual(12, page.Items.Single().ShopId);
        Assert.AreEqual(9, page.Items.Single().ProductId);
        Assert.AreEqual(12, page.NextShopId);
        Assert.IsTrue(page.Partial);
    }

    private sealed class MallHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.IsNull(request.Headers.Authorization);
            Assert.AreEqual("/platform-admin-api/api/public/mall/products", request.RequestUri!.AbsolutePath);
            StringAssert.Contains(request.RequestUri.Query, "afterShop=12&afterProduct=7");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new PublicMallPage([new(12, 9, "头盔", 10, "CNY", false)], 12, 9, true)) });
        }
    }
    [TestMethod]
    public async Task GuestCanEnterSwitchAndLeaveWithoutNearbyCacheOrLogin()
    {
        using var handler=new PublicCardHandler();using var client=new HttpClient(handler);
        var settings=new MockSettingsService{GatewayCatalogEndpointBase="https://gateway.test"};
        var customers=new CustomerContext(settings);
        var service=new ShopRegistrationService(client,settings,new IdentityMockService());
        var shops=new ShopContext(service,customers);
        Assert.IsNull(customers.Nearby);
        await shops.SetShopAsync(12);
        Assert.AreEqual(12,shops.CurrentShopId);
        Assert.IsFalse(shops.CurrentShop!.CanManage);
        Assert.IsFalse(shops.CurrentShop.IsStaff);
        Assert.IsNull(shops.CurrentShop.Role);
        await shops.SetShopAsync(13);
        Assert.AreEqual(13,shops.CurrentShopId);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>shops.SetShopAsync(99));
        Assert.AreEqual(13,shops.CurrentShopId);
        shops.ClearShop();
        Assert.IsNull(shops.CurrentShopId);
        Assert.IsFalse(customers.Current.Scope.IsAuthenticated);
        Assert.AreEqual(3,handler.Calls);
    }

    [TestMethod]
    public async Task PublicSelectionRejectsResultAfterAccountChanges()
    {
        var response=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler=new PublicCardHandler{Pending=response.Task};using var client=new HttpClient(handler);
        var settings=new MockSettingsService{GatewayCatalogEndpointBase="https://gateway.test"};
        var customers=new CustomerContext(settings);
        var shops=new ShopContext(new ShopRegistrationService(client,settings,new IdentityMockService()),customers);
        var pending=shops.SetShopAsync(12);
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="buyer",PreferredUsername="buyer"});
        response.SetResult();await pending;
        Assert.IsNull(shops.CurrentShop);
        Assert.AreEqual("buyer",customers.Current.Scope.UserId);
    }

    private sealed class PublicCardHandler:HttpMessageHandler
    {
        internal int Calls;
        internal Task? Pending;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;Assert.IsNull(request.Headers.Authorization);
            Assert.IsTrue(request.RequestUri!.AbsolutePath.StartsWith("/platform-admin-api/api/public/cards/shops/"));
            if(Pending is not null)await Pending;
            var id=int.Parse(request.RequestUri.Segments.Last());
            if(id==99)return new(HttpStatusCode.NotFound);
            // Public data must never grant staff capabilities even if extra fields appear.
            return new(HttpStatusCode.OK){Content=JsonContent.Create(new ShopDirectoryEntry(id,$"公开店铺{id}","分类","地址",true,IsStaff:true,Role:"Owner"))};
        }
    }

    [TestMethod]
    public async Task GuestCatalogAndBundlesDoNotRequestPrivateIdentity()
    {
        using var handler=new Handler();using var client=new HttpClient(handler);
        var service=new ShopRegistrationService(client,new MockSettingsService{GatewayCatalogEndpointBase="https://gateway.test"},new IdentityMockService());
        var page=await service.GetStoreProductsAsync(12,false,0,null,CancellationToken.None,null,null,null,null,99);
        Assert.AreEqual(99,page.Data.Single().Id);
        Assert.HasCount(0,await service.GetStoreBundleOptionsAsync(12,CancellationToken.None));
        CollectionAssert.AreEqual(new[]{"本店分类"},(await service.GetPublicShopNavigationAsync(12,CancellationToken.None)).Categories);
        Assert.AreEqual(3,handler.Calls);
    }
    private sealed class Handler:HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            Calls++;Assert.IsNull(request.Headers.Authorization);
            Assert.IsTrue(request.RequestUri!.AbsolutePath.StartsWith("/platform-admin-api/api/public/mall/shops/12/"));
            object body=request.RequestUri.AbsolutePath.EndsWith("/bundles")?Array.Empty<StoreBundleOption>():request.RequestUri.AbsolutePath.EndsWith("/navigation")?new ShopPublicNavigation(["本店分类"],[]):new ShopProductPage(0,20,1,[new(){Id=99,Name="本店商品",Published=true}]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(body)});
        }
    }
}
