using System.Net;
using System.Net.Http.Json;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels;
using eShop.StoreCommerce;

namespace ClientApp.UnitTests.Services;
[TestClass]
public sealed class ProductFeedbackTests
{
    [TestMethod]
    public async Task GuestDetailsReadPublicReviewsWithoutIdentityAndCannotWrite()
    {
        using var handler=new Handler();using var http=new HttpClient(handler);
        var settings=new MockSettingsService{GatewayCatalogEndpointBase="https://gateway.test"};var customers=new CustomerContext(settings);
        var service=new ShopRegistrationService(http,settings,new IdentityMockService());
        var vm=new CatalogItemViewModel(null,new MockNavigationService(),customers,reviewService:service){CatalogItem=new CatalogItem{Id=7,ShopId=12,Name="茶"}};
        await vm.LoadReviewsAsync(0,true);
        Assert.AreEqual("/platform-admin-api/api/public/mall/shops/12/products/7/reviews",handler.Path);
        Assert.IsNull(handler.Authorization);Assert.HasCount(1,vm.ProductReviews);Assert.IsFalse(vm.CanWriteProductReview);Assert.IsTrue(vm.AllowsProductRatings);
        Assert.IsNull(customers.CurrentShop);
    }
    [TestMethod]
    public async Task AccountChangeDiscardsPendingReviewsAndClearsPreviousDraft()
    {
        var pending=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler=new Handler{Pending=pending.Task};using var http=new HttpClient(handler);
        var settings=new MockSettingsService{GatewayCatalogEndpointBase="https://gateway.test"};var customers=new CustomerContext(settings);
        var identity=new IdentityMockService();await identity.SignInAsync();
        var service=new ShopRegistrationService(http,settings,identity);
        var vm=new CatalogItemViewModel(null,new MockNavigationService(),customers,reviewService:service){CatalogItem=new CatalogItem{Id=7,ShopId=12,Name="茶"},ReviewComment="旧账号草稿"};
        var loading=vm.LoadReviewsAsync(0,true);
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="new-buyer",PreferredUsername="new-buyer"});
        pending.SetResult();await loading;
        Assert.IsEmpty(vm.ProductReviews);Assert.IsFalse(vm.CanWriteProductReview);
        handler.Pending=null;await vm.LoadReviewsAsync(0,true);
        Assert.AreEqual("",vm.ReviewComment);Assert.IsTrue(vm.CanWriteProductReview);
        Assert.AreEqual("/platform-admin-api/api/hosted-shops/12/commerce/products/7/reviews",handler.Path);
    }
    private sealed class Handler:HttpMessageHandler
    {
        internal Task? Pending;internal string? Path;internal string? Authorization;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Path=request.RequestUri!.AbsolutePath;Authorization=request.Headers.Authorization?.Scheme;
            if(Pending is not null)await Pending;
            return new(HttpStatusCode.OK){Content=JsonContent.Create(new StoreReviewPage([new(7,"茶","真实评价",4,DateTime.UtcNow)],false){AllowsComments=true,AllowsRatings=true,TotalCount=1,PageIndex=0})};
        }
    }
    [TestMethod]
    public void RatingSummaryFollowsReviewSwitchWithoutMutatingProductSelection()
    {
        var vm=new CatalogItemViewModel(null,new MockNavigationService()){CatalogItem=new CatalogItem{Id=7,ShopId=12,Name="茶"}};
        Assert.IsFalse(vm.ShowProductRatingSummary);
        vm.AllowsProductRatings=true;Assert.IsTrue(vm.ShowProductRatingSummary);
        vm.AllowsProductRatings=false;Assert.IsFalse(vm.ShowProductRatingSummary);
        vm.CatalogItem.ShopId=0;Assert.IsTrue(vm.ShowProductRatingSummary);
    }
    [TestMethod]
    public void LatestReviewPolicyOverridesCachedMallPolicyForStarsAndCaption()
    {
        var item=new CatalogItem{Id=7,ShopId=12,Name="茶",PublicDisplay=new(10,AverageRating:4,AllowsRatings:false)};
        var vm=new CatalogItemViewModel(null,new MockNavigationService()){CatalogItem=item};
        vm.AllowsProductRatings=true;
        Assert.AreEqual("★★★★",vm.DetailLitRatingStars);Assert.AreNotEqual("未开放评分",vm.DetailRatingDescription);
        vm.AllowsProductRatings=false;Assert.AreEqual("未开放评分",vm.DetailRatingDescription);Assert.AreEqual("",vm.DetailLitRatingStars);
        vm.AllowsProductRatings=true;Assert.AreEqual("★★★★",vm.DetailLitRatingStars);
        Assert.IsFalse(item.PublicDisplay.AllowsRatings);
    }
}
