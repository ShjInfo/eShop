using System.Net;
using System.Text.Json;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class ServiceCardTests
{
    [TestMethod]
    public async Task PublicShopHasServerRenderedFactsCrawlableLinksAndSafeStructuredData()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var page=await browser.GetAsync("/shops/10");Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);
        var raw=await page.Content.ReadAsStringAsync();var html=WebUtility.HtmlDecode(raw);
        Assert.Contains("示例街10号",html);Assert.Contains("本店简介",html);Assert.Contains("application/ld+json",html);Assert.Contains("LocalBusiness",html);
        Assert.Contains("私信留言 · 平台推荐",html);Assert.Contains("href=\"/messages/contact/shop/10\"",html);
        Assert.Contains("rel=\"canonical\"",html);Assert.DoesNotContain("<script>店铺名",raw);
        var payload=System.Text.RegularExpressions.Regex.Matches(raw,"<script\\b([^>]*)>(.*?)</script>",System.Text.RegularExpressions.RegexOptions.Singleline)
            .Single(match=>WebUtility.HtmlDecode(match.Groups[1].Value).Contains("application/ld+json")).Groups[2].Value;
        using var document=JsonDocument.Parse(payload);Assert.AreEqual("公开店铺 <script>",document.RootElement.GetProperty("name").GetString());
        Assert.IsTrue(host.Backend.Calls.Where(call=>call.Contains("/api/public/cards")).All(call=>call.StartsWith(":")));
        using var missing=await browser.GetAsync("/shops/999");Assert.AreEqual(HttpStatusCode.NotFound,missing.StatusCode);
    }
    [TestMethod]
    public async Task DirectorySitemapAndCommunityCardArePublicAndDiscoverable()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var directory=await browser.GetAsync("/discover");Assert.Contains("href=\"/shops/10\"",await directory.Content.ReadAsStringAsync());
        using var sitemap=await browser.GetAsync("/sitemap.xml");Assert.AreEqual(HttpStatusCode.OK,sitemap.StatusCode);Assert.Contains("https://web.test/discover",await sitemap.Content.ReadAsStringAsync());
        using var robots=await browser.GetAsync("/robots.txt");Assert.Contains("Sitemap: https://web.test/sitemap.xml",await robots.Content.ReadAsStringAsync());
        using var office=await browser.GetAsync("/community/77777777-7777-7777-7777-777777777777");
        Assert.AreEqual(HttpStatusCode.OK,office.StatusCode);var html=WebUtility.HtmlDecode(await office.Content.ReadAsStringAsync());
        Assert.Contains("服务地址",html);Assert.Contains("href=\"/messages/contact/community/77777777-7777-7777-7777-777777777777\"",html);
    }
}
