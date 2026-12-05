using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using eShop.StoreCommerce;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class TradeReminderTests
{
    [TestMethod]
    public async Task ProfileRemindersOpenOwnedOrderAndStopPollingAfterAccountSwitch()
    {
        var order = Guid.NewGuid();
        var source = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var fixtures = new WorkspaceBackend
        {
            TradeReminderItems =
            [
                new("pickup-ready", Guid.NewGuid(), 10, order, "PILOT-51", now, null, null),
                new("booking-proposed", Guid.NewGuid(), 10, order, "PILOT-51", now, now.AddDays(1), now.AddDays(1).AddHours(1)),
                new("refund-processing", source, 10, order, "PILOT-51", now, null, null),
                new("refund-confirmed", source, 10, order, "PILOT-51", now, null, null)
            ]
        };
        fixtures.Commerce.Orders("alice", 10).Add(new StoreOrder(order, "PILOT-51", 10, "CNY", 2, 2, now, "{}"));
        await using var host = await WorkspaceTestHost.StartAsync(sharedBackend: fixtures);
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var profile = WebUtility.HtmlDecode(await (await browser.GetAsync("/profile")).Content.ReadAsStringAsync());
        StringAssert.Contains(profile, "href=\"/profile/trade-reminders\"");

        using var page = await browser.GetAsync("/profile/trade-reminders");
        page.EnsureSuccessStatusCode();
        Assert.IsTrue(page.Headers.CacheControl?.NoStore);
        var html = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        foreach (var expected in new[] { "可自提", "预约有变", "退款进度", "已确认退款处理成功", "data-notice-toggle" })
            StringAssert.Contains(html, expected);
        Assert.DoesNotContain("退款到账", html);
        using var owned = await browser.GetAsync($"/user/orders/10/{order:D}");
        owned.EnsureSuccessStatusCode();
        StringAssert.Contains(await owned.Content.ReadAsStringAsync(), "PILOT-51");

        Task<HttpResponseMessage> Live()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "https://web.test/trade-reminders/live");
            request.Headers.Add("X-Trade-Account", "alice");
            return browser.SendAsync(request);
        }

        using var live = await Live();
        Assert.IsTrue(live.Headers.CacheControl?.NoStore);
        var data = await live.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(4, data.GetProperty("keys").GetArrayLength());

        using var switchAccount = await browser.GetAsync("/__test/signin/bob");
        using var stalePoll = await Live();
        Assert.AreEqual(HttpStatusCode.Conflict, stalePoll.StatusCode);
        using var otherPage = await browser.GetAsync("/profile/trade-reminders");
        Assert.DoesNotContain("PILOT-51", await otherPage.Content.ReadAsStringAsync());
        using var invalid = await browser.GetAsync($"/user/orders/10/{order:D}");
        Assert.AreEqual(HttpStatusCode.NotFound, invalid.StatusCode);
    }
}
