using System.Net;
using System.Text.RegularExpressions;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class MapPromotionSettingsTests
{
    [TestMethod]
    public async Task OwnerExplicitlyConfiguresTimedMapAdvertisingWithAccountShopAndCsrfBinding()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");using var select=await browser.SelectAsync("operations","10");
        using var page=await browser.GetAsync("/operations/map-promotion");
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("默认展示3天、间隔超过15天",html);Assert.Contains("datetime-local",html);
        var form=Regex.Matches(html,"<form\\b[^>]*>.*?</form>",RegexOptions.Singleline).Select(m=>m.Value).Single(f=>f.Contains("action=\"/operations/map-promotion/save\""));
        string Field(string name)=>Regex.Match(form,"name=\""+name+"\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        var fields=new Dictionary<string,string>{{"Token",Field("Token")},{"__RequestVerificationToken",Field("__RequestVerificationToken")},
            {"Enabled","true"},{"ProductId","7"},{"Title","青茶活动"},{"Description","详见商品规则"},{"StartsAt","2026-11-25T09:00"},{"EndsAt","2026-11-26T18:00"}};
        using var noCsrf=await Post(new());Assert.AreEqual(HttpStatusCode.BadRequest,noCsrf.StatusCode);
        using var saved=await Post(fields);Assert.AreEqual(HttpStatusCode.Redirect,saved.StatusCode,await saved.Content.ReadAsStringAsync());
        Assert.IsTrue(host.Backend.Commerce.MapPromotion.Enabled);Assert.AreEqual("青茶活动",host.Backend.Commerce.MapPromotion.Title);
        Assert.AreEqual(TimeSpan.FromHours(8),host.Backend.Commerce.MapPromotion.StartsAt.Offset);
        using var conflict=await Post(fields);Assert.AreEqual(HttpStatusCode.Conflict,conflict.StatusCode);
        using var bob=await browser.GetAsync("/__test/signin/bob");using var other=await browser.SelectAsync("operations","20");
        using var denied=await browser.GetAsync("/operations/map-promotion");Assert.DoesNotContain("action=\"/operations/map-promotion/save\"",await denied.Content.ReadAsStringAsync());
        Task<HttpResponseMessage> Post(Dictionary<string,string> values)=>browser.SendAsync(new(HttpMethod.Post,"https://web.test/operations/map-promotion/save"){Content=new FormUrlEncodedContent(values)});
    }
}
