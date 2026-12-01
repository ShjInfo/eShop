using System.Net;
using System.Text.RegularExpressions;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class CommunityMapPromotionTests
{
    [TestMethod]
    public async Task CaptainSetsOwnDistrictPolicyAndSupervisesWithBoundVersionAndCsrf()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/captain");
        using var activities=await browser.GetAsync("/maintenance/community/77777777-7777-7777-7777-777777777777/shops/10/promotions");
        Assert.Contains("本区优惠商品",WebUtility.HtmlDecode(await activities.Content.ReadAsStringAsync()));
        async Task<Dictionary<string,string>> Form(string action)
        {
            using var page=await browser.GetAsync("/maintenance/map-promotion-policy");
            var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
            var form=Regex.Matches(html,"<form\\b[^>]*>.*?</form>",RegexOptions.Singleline).Select(m=>m.Value).Single(f=>f.Contains($"action=\"{action}\""));
            return Regex.Matches(form,"name=\"([^\"]+)\"[^>]*value=\"([^\"]*)\"").ToDictionary(m=>m.Groups[1].Value,m=>m.Groups[2].Value);
        }
        var policy=await Form("/maintenance/map-promotion-policy/save");policy["DisplayDays"]="3";policy["IntervalDays"]="15";
        using var saved=await Post("/maintenance/map-promotion-policy/save",policy);Assert.AreEqual(HttpStatusCode.Redirect,saved.StatusCode,await saved.Content.ReadAsStringAsync());
        using var stale=await Post("/maintenance/map-promotion-policy/save",policy);Assert.AreEqual(HttpStatusCode.Conflict,stale.StatusCode);
        var supervision=await Form("/maintenance/map-promotion/supervise");supervision["Reason"]="优惠说明需核对";supervision["Action"]="hide";
        using var hidden=await Post("/maintenance/map-promotion/supervise",supervision);Assert.AreEqual(HttpStatusCode.Redirect,hidden.StatusCode,await hidden.Content.ReadAsStringAsync());
        Assert.IsTrue(host.Backend.Commerce.CommunitySuppressed);
        var restore=await Form("/maintenance/map-promotion/supervise");restore["Reason"]="整改后复核通过";restore["Action"]="restore";
        using var restored=await Post("/maintenance/map-promotion/supervise",restore);Assert.AreEqual(HttpStatusCode.Redirect,restored.StatusCode);
        Assert.IsFalse(host.Backend.Commerce.CommunitySuppressed);
        var office=await Form("/maintenance/community-office/save");office["Address"]="公开服务站";office["Hours"]="9:00–17:00";office["Contact"]="办公电话";office["Latitude"]="30.248";office["Longitude"]="120.1675";
        using var locationSaved=await Post("/maintenance/community-office/save",office);Assert.AreEqual(HttpStatusCode.Redirect,locationSaved.StatusCode);
        Assert.AreEqual("公开服务站",host.Backend.Commerce.CommunityOffice.Address);Assert.AreEqual(30.248,host.Backend.Commerce.CommunityOffice.Latitude);
        using var noCsrf=await Post("/maintenance/map-promotion-policy/save",new());Assert.AreEqual(HttpStatusCode.BadRequest,noCsrf.StatusCode);
        using var alice=await browser.GetAsync("/__test/signin/alice");
        using var denied=await browser.GetAsync("/maintenance/map-promotion-policy");Assert.DoesNotContain("action=\"/maintenance/map-promotion-policy/save\"",await denied.Content.ReadAsStringAsync());
        Task<HttpResponseMessage> Post(string url,Dictionary<string,string> values)=>browser.SendAsync(new(HttpMethod.Post,"https://web.test"+url){Content=new FormUrlEncodedContent(values)});
    }
}
