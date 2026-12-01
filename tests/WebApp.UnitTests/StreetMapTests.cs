using System.Net;
using System.Net.Http.Json;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class StreetMapTests
{
    [TestMethod]
    public async Task NearestPlatformCommunityIsPublicConvertsCoordinatesAndDoesNotSelectCustomerShop()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var result=await browser.GetAsync("/map/nearest-community?lat=30.25&lng=120.17");
        Assert.AreEqual(HttpStatusCode.OK,result.StatusCode);
        var district=await result.Content.ReadFromJsonAsync<WebNearestPlatformCommunity>();
        Assert.AreEqual("最近平台小区",district!.Name);
        var expected=EShop.Maui.Amap.CoordinateConverter.Wgs84ToGcj02(30.248,120.1675);
        Assert.AreEqual(expected.Latitude,district.Latitude,0.000001);
        Assert.IsTrue(host.Backend.Calls.Any(call=>call.StartsWith(":/api/community-captains/nearest/public?")));
        using var invalid=await browser.GetAsync("/map/nearest-community?lat=NaN&lng=120");Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
        using var login=await browser.GetAsync("/__test/signin/alice");
        Assert.IsNull((await browser.ContextAsync()).BrowseShop);
    }
    [TestMethod]
    public async Task ExplicitShopLinkUsesPublicShopLocationWithoutSettingCustomerShop()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var page=await browser.GetAsync("/map?shop=10");var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);Assert.Contains("data-focus-shop=\"10\"",html);Assert.Contains("示例街10号",html);
        using var login=await browser.GetAsync("/__test/signin/alice");using var focused=await browser.GetAsync("/map?shop=10");
        Assert.IsNull((await browser.ContextAsync()).BrowseShop);
    }
    [TestMethod]
    public async Task LocalDiscoveryAndKeywordSearchUseAnonymousBackendAndKeepShopScope()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var discovery=await browser.GetAsync("/map/shops/10/discovery");Assert.AreEqual(HttpStatusCode.OK,discovery.StatusCode);
        var result=(await discovery.Content.ReadFromJsonAsync<WebLocalShopDiscovery>())!;Assert.AreEqual("CNY",result.CurrencyCode);Assert.IsTrue(result.Items.Single().DailyDeal);
        using var search=await browser.GetAsync("/map/shops?lat=30&lng=120&radiusMeters=1000&q=%E7%BA%B8%E5%B7%BE&openOnly=true");Assert.AreEqual(HttpStatusCode.OK,search.StatusCode);
        Assert.IsTrue(host.Backend.Calls.Any(call=>call.StartsWith(":/api/shops/nearby/public?")&&call.Contains("openOnly=true")));
        using var invalid=await browser.GetAsync("/map/shops?lat=30&lng=120&radiusMeters=1000&openOnly=wrong");Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
        var state=await browser.ContextAsync();Assert.IsNull(state.BrowseShop);
    }
    [TestMethod]
    public async Task CaptainServicePointsArePublicAndDoNotForwardCustomerIdentity()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var response=await browser.GetAsync("/map/community-offices?lat=30.248&lng=120.1675&radiusMeters=1000");
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        var page=(await response.Content.ReadFromJsonAsync<WebCommunityMapOfficePage>())!;
        Assert.AreEqual("公开小区",page.Items.Single().DistrictName);
        Assert.IsTrue(host.Backend.Calls.Any(call=>call.StartsWith(":/api/community-captains/nearby/public?")));
        using var invalid=await browser.GetAsync("/map/community-offices?lat=NaN&lng=120&radiusMeters=1000");Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
    }
    [TestMethod]
    public async Task PublicPromotionAndImageUseOnlyAnonymousReadEndpoints()
    {
        await using var host=await WorkspaceTestHost.StartAsync(); using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var offer=await browser.GetAsync("/map/shops/10/promotion");
        Assert.AreEqual(HttpStatusCode.OK,offer.StatusCode);
        Assert.AreEqual(7,(await offer.Content.ReadFromJsonAsync<WebMapPromotion>())!.ProductId);
        using var image=await browser.GetAsync("/map/shops/10/promotion/image/7");
        Assert.AreEqual(HttpStatusCode.OK,image.StatusCode); Assert.AreEqual("image/png",image.Content.Headers.ContentType!.MediaType);
        using var empty=await browser.GetAsync("/map/shops/11/promotion"); Assert.AreEqual(HttpStatusCode.NoContent,empty.StatusCode);
        using var bad=await browser.GetAsync("/map/shops/0/promotion"); Assert.AreEqual(HttpStatusCode.BadRequest,bad.StatusCode);
        Assert.IsTrue(host.Backend.Calls.Where(call=>call.Contains("map-promotion")).All(call=>call.StartsWith(":/api/shops/")));
    }
    [TestMethod]
    public async Task AnonymousCanLoadMapAndPublicDirectoryWithoutSelectingShopOrSigningIn()
    {
        await using var host=await WorkspaceTestHost.StartAsync(); using var browser=host.Browser();
        using var page=await browser.GetAsync("/map");
        Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("street-map-canvas",html);Assert.Contains("当前位置",html);
        Assert.DoesNotContain("data-map-shop-filters",html);Assert.DoesNotContain("换个地点",html);Assert.DoesNotContain("data-map-radius",html);
        Assert.Contains("data-map-locate-shortcut",html);
        Assert.DoesNotContain("选择店铺</a>",html);Assert.DoesNotContain("后续接入",html);
        Assert.DoesNotContain("data-map-shop-form",html);
        using var config=await browser.GetAsync("/map/config");Assert.AreEqual(HttpStatusCode.OK,config.StatusCode);
        using var directory=await browser.GetAsync("/map/shops?lat=30.248&lng=120.1675&radiusMeters=1000");
        Assert.AreEqual(HttpStatusCode.OK,directory.StatusCode);
        var shops=(await directory.Content.ReadFromJsonAsync<WebMapShopPage>())!;
        Assert.AreEqual(1,shops.Items.Length);Assert.IsFalse(shops.Items[0].IsOpen);
        Assert.Contains("营业后处理",shops.Items[0].BusinessHoursMessage!);
        Assert.IsTrue(host.Backend.Calls.All(call=>!call.Contains("auth/context")));
        Assert.Contains("no-store",directory.Headers.CacheControl!.ToString());
    }
    [TestMethod]
    public async Task InvalidCoordinatesRadiusAndSortNeverReachBackend()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        foreach(var query in new[]{"lat=NaN&lng=120&radiusMeters=1000","lat=91&lng=120&radiusMeters=1000",
            "lat=30&lng=181&radiusMeters=1000","lat=30&lng=120&radiusMeters=999","lat=30&lng=120&radiusMeters=1000&sort=bad",
            "lat=30&lng=120&radiusMeters=1000&skip=-1"})
        {using var response=await browser.GetAsync("/map/shops?"+query);Assert.AreEqual(HttpStatusCode.BadRequest,response.StatusCode);}
        Assert.HasCount(0,host.Backend.Calls);
    }
    [TestMethod]
    public async Task MapReadDoesNotSwitchEitherAuthenticatedShopContextOrForwardUserToken()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var browse=await browser.SelectAsync("browse","20");using var operate=await browser.SelectAsync("operations","10");
        using var page=await browser.GetAsync("/map");
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());Assert.Contains("data-map-shop-form",html);
        Assert.DoesNotContain("shop-context-inner",html);
        using var result=await browser.GetAsync("/map/shops?lat=30.248&lng=120.1675&radiusMeters=1000");
        Assert.AreEqual(HttpStatusCode.OK,result.StatusCode);
        Assert.IsTrue(host.Backend.Calls.Any(call=>call.StartsWith(":/api/shops/nearby/public?")));
        var state=await browser.ContextAsync();Assert.AreEqual(20,state.BrowseShop!.Id);Assert.AreEqual(10,state.OperationShop!.Id);
    }
    [TestMethod]
    public async Task MissingProviderConfigurationAndUnavailableDirectoryReturnClearFailures()
    {
        await using var host=await WorkspaceTestHost.StartAsync();host.Backend.MapUnavailable=true;using var browser=host.Browser();
        using var config=await browser.GetAsync("/map/config");Assert.AreEqual(HttpStatusCode.ServiceUnavailable,config.StatusCode);
        using var shops=await browser.GetAsync("/map/shops?lat=30&lng=120&radiusMeters=1000");Assert.AreEqual(HttpStatusCode.ServiceUnavailable,shops.StatusCode);
    }
}
