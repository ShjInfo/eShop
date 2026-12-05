using System.Net;
using System.Text.RegularExpressions;
using eShop.StoreCommerce;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class RepeatPurchaseTests
{
    [TestMethod]
    public async Task ReviewIsReadOnlyAndStaleConfirmationCannotMergeOrCheckout()
    {
        var order = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var backend = new WorkspaceBackend();
        backend.Commerce.Orders("alice", 10).Add(new StoreOrder(order, "PILOT-52", 25, "CNY", 6, 2, now, "{}") { CanRepeatPurchase = true });
        backend.Commerce.RepeatFixture = new(order, "PILOT-52", 10, "试点店", "CNY", "CNY",
            "营业中", "营业时段 09:00–17:00", "配送", "old-confirmation",
            [
                new(1, "试点纸巾", 1, 10, 15, 12, "小包", "小包", null, null, null),
                new(2, "缺货商品", 2, 3, 4, 0, "常规规格", "常规规格", null, null, "库存不足。"),
                new(3, "下架商品", 1, 2, null, null, "常规规格", "", null, null, "商品已下架或删除。")
            ]);
        await using var host = await WorkspaceTestHost.StartAsync(sharedBackend: backend);
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var path = $"/user/orders/10/{order:D}";
        using var history = await browser.GetAsync(path);
        history.EnsureSuccessStatusCode();
        Assert.Contains("按上次清单选购", WebUtility.HtmlDecode(await history.Content.ReadAsStringAsync()));

        var reviewUrl = path + "/repeat-purchase";
        using var review = await browser.GetAsync(reviewUrl);
        review.EnsureSuccessStatusCode();
        Assert.IsTrue(review.Headers.CacheControl?.NoStore);
        var html = WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync());
        foreach (var message in new[] { "价格已变", "库存不足", "商品已下架", "09:00–17:00", "当前交付方式" })
            Assert.Contains(message, html);
        Assert.AreEqual(0, backend.Commerce.RepeatMerges);
        Assert.IsEmpty(backend.Commerce.Checkouts);

        Task<HttpResponseMessage> Submit(string text)
        {
            string Field(string name) => Regex.Match(text, $"name=\"{name}\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            var fields = new Dictionary<string, string>
            {
                ["_handler"] = Field("_handler"), ["__RequestVerificationToken"] = Field("__RequestVerificationToken"),
                ["formToken"] = Field("formToken"), ["confirmation"] = Field("confirmation")
            };
            Assert.AreEqual(4, fields.Count(field => field.Value.Length > 0));
            return browser.SendAsync(new(HttpMethod.Post, $"https://web.test{reviewUrl}") { Content = new FormUrlEncodedContent(fields) });
        }

        backend.Commerce.RepeatFixture = backend.Commerce.RepeatFixture with { Confirmation = "new-confirmation" };
        using var stale = await Submit(html);
        Assert.Contains("重新核对清单", WebUtility.HtmlDecode(await stale.Content.ReadAsStringAsync()));
        Assert.AreEqual(0, backend.Commerce.RepeatMerges);
        using var fresh = await browser.GetAsync(reviewUrl);
        using var merged = await Submit(WebUtility.HtmlDecode(await fresh.Content.ReadAsStringAsync()));
        Assert.AreEqual(HttpStatusCode.Redirect, merged.StatusCode);
        Assert.AreEqual("/store/10/cart?notice=added", merged.Headers.Location?.PathAndQuery);
        Assert.AreEqual(1, backend.Commerce.RepeatMerges);
        Assert.IsEmpty(backend.Commerce.Checkouts);
        using var cart = await browser.GetAsync("/store/10/cart?notice=added");
        Assert.Contains("试点纸巾", WebUtility.HtmlDecode(await cart.Content.ReadAsStringAsync()));
        Assert.Contains("核对并下单", WebUtility.HtmlDecode(await cart.Content.ReadAsStringAsync()));

        using var alternate = await browser.GetAsync("/__test/signin/bob");
        using var foreign = await browser.GetAsync(reviewUrl);
        Assert.DoesNotContain("试点纸巾", WebUtility.HtmlDecode(await foreign.Content.ReadAsStringAsync()));
    }
}
