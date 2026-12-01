using System.Net;
using System.Text.RegularExpressions;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class ShopLocationTests
{
    [TestMethod]
    public async Task OwnerLocationFormSavesRealContractAndRejectsStalePageAndCrossAccount()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice"); using var select = await browser.SelectAsync("operations", "10");
        using var page = await browser.GetAsync("/operations/location"); Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
        var html = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("店铺装修", html); Assert.Contains("data-location-map", html);
        var form = Regex.Matches(html, "<form\\b[^>]*>.*?</form>", RegexOptions.Singleline).Select(m => m.Value).Single(f => f.Contains("action=\"/operations/location/save\""));
        string Field(string name) => Regex.Match(form, "name=\"" + name + "\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        var fields = new Dictionary<string, string> { ["Token"] = Field("Token"), ["__RequestVerificationToken"] = Field("__RequestVerificationToken"),
            ["ApplicationId"] = Field("ApplicationId"), ["Location"] = "新店址18号", ["Latitude"] = "30.25", ["Longitude"] = "120.16" };
        using var missingCsrf = await Post(new()); Assert.AreEqual(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        using var saved = await Post(fields); Assert.AreEqual(HttpStatusCode.Redirect, saved.StatusCode, await saved.Content.ReadAsStringAsync());
        Assert.AreEqual("新店址18号", host.Backend.Commerce.ShopLocation.Location); Assert.AreEqual(30.25, host.Backend.Commerce.ShopLocation.Latitude);
        using var stale = await Post(fields); Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        using var bob = await browser.GetAsync("/__test/signin/bob"); using var shop = await browser.SelectAsync("operations", "20");
        using var denied = await browser.GetAsync("/operations/location");
        Assert.DoesNotContain("data-location-editor", await denied.Content.ReadAsStringAsync());
        Task<HttpResponseMessage> Post(Dictionary<string, string> values) => browser.SendAsync(new(HttpMethod.Post, "https://web.test/operations/location/save") { Content = new FormUrlEncodedContent(values) });
    }
}
