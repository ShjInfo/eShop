using System.Net;
using System.Text.RegularExpressions;
using eShop.StoreCommerce;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class PickupRescheduleTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BuyerReviewsOriginalAndNewSlotThenConfirmsOnlyTheirOrder(bool food)
    {
        var request = Guid.NewGuid();
        var change = Guid.NewGuid();
        var start = new DateTime(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);
        var next = start.AddDays(1);
        var number = food ? "WK54-WEB-FOOD" : "WK54-WEB-STORE";
        var route = $"/user/orders/10/{request:D}";
        var notice = new TradeReminder("pickup-reschedule-proposed", change, 10, request, number, DateTime.UtcNow, next, next.AddHours(1));
        var backend = new WorkspaceBackend { TradeReminderItems = [notice] };
        backend.Commerce.Orders("alice", 10).Add(new StoreOrder(request, number, 30, "CNY", 2, 2, DateTime.UtcNow, "{}")
        {
            PickupStatus = food ? null : "ready",
            PickupSchedule = new(number, food, start, start.AddHours(1), "Asia/Shanghai", false, true,
                [new(change, start, start.AddHours(1), next, next.AddHours(1), null)])
        });
        await using var host = await WorkspaceTestHost.StartAsync(sharedBackend: backend);
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var feed = await Read("/profile/trade-reminders");
        Assert.Contains("自提改期", feed);
        Assert.Contains(route, feed);
        var initial = await Read(route);
        Assert.Contains("当前安排 2026-12-07 09:00", initial);
        Assert.Contains("原时段", initial);
        Assert.Contains("新时段", initial);
        Assert.Contains("2026-12-08 09:00", initial);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = Field("_handler"), ["__RequestVerificationToken"] = Field("__RequestVerificationToken"),
            ["pickupToken"] = Field("pickupToken"), ["pickupChange"] = Field("pickupChange"), ["pickupDecision"] = "accept"
        };
        Assert.AreEqual("store-pickup-reschedule", fields["_handler"]);
        Assert.AreEqual(change, Guid.Parse(fields["pickupChange"]));
        Assert.IsNull(backend.Commerce.Orders("alice", 10).Single().PickupSchedule!.Changes.Single().Accepted);
        using var alternate = host.Browser();
        using var switchAccount = await alternate.GetAsync("/__test/signin/bob");
        using var foreign = await alternate.GetAsync(route);
        Assert.AreEqual(HttpStatusCode.NotFound, foreign.StatusCode);
        using var submitted = await browser.SendAsync(new(HttpMethod.Post, "https://web.test" + route)
        { Content = new FormUrlEncodedContent(fields) });
        submitted.EnsureSuccessStatusCode();
        var html = WebUtility.HtmlDecode(await submitted.Content.ReadAsStringAsync());
        Assert.Contains("已确认改期", html);
        Assert.Contains("当前安排 2026-12-08 09:00", html);
        Assert.Contains("2026-12-07 09:00", html);
        Assert.DoesNotContain("name=\"pickupDecision\"", html);
        Assert.AreEqual(request, backend.Commerce.Orders("alice", 10).Single().RequestId);
        backend.TradeReminderItems = [notice, notice with { Kind = "pickup-reschedule-confirmed" }];
        Assert.Contains("自提改期已确认", await Read("/profile/trade-reminders"));
        Console.WriteLine($"PICKUP_WEB {number} {request:D} {change:D}");

        async Task<string> Read(string path)
        {
            using var response = await browser.GetAsync(path);
            response.EnsureSuccessStatusCode();
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }
        string Field(string name) => Regex.Match(initial, $"name=\"{name}\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    }

    [TestMethod]
    public async Task MerchantProposesUsingTheSelectedShopAndItsTimeZone()
    {
        var order = Guid.NewGuid();
        var start = new DateTime(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);
        var backend = new WorkspaceBackend();
        backend.Commerce.MerchantPickupFixture = (order, new("WK54-MERCHANT", false, start, start.AddHours(1),
            "Asia/Shanghai", true, false, []));
        await using var host = await WorkspaceTestHost.StartAsync(sharedBackend: backend,
            settings: new Dictionary<string, string?> { ["PickupReschedule:Enabled"] = "true" });
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var selection = await browser.SelectAsync("operations", "10");
        Assert.AreEqual(HttpStatusCode.Redirect, selection.StatusCode);
        var route = $"/operations/pickup-reschedule?shop=10&order=S{order:N}";
        using var page = await browser.GetAsync(route);
        page.EnsureSuccessStatusCode();
        var html = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("WK54-MERCHANT", html);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = Field("_handler"), ["__RequestVerificationToken"] = Field("__RequestVerificationToken"),
            ["token"] = Field("token"), ["changeKey"] = Field("changeKey"),
            ["starts"] = "2026-12-08T09:00", ["ends"] = "2026-12-08T10:00"
        };
        using var submitted = await browser.SendAsync(new(HttpMethod.Post, "https://web.test" + route)
        { Content = new FormUrlEncodedContent(fields) });
        submitted.EnsureSuccessStatusCode();
        Assert.Contains("已提交给顾客确认", WebUtility.HtmlDecode(await submitted.Content.ReadAsStringAsync()));
        var schedule = backend.Commerce.MerchantPickupFixture!.Value.Schedule;
        Assert.AreEqual(start, schedule.StartsAt);
        Assert.AreEqual(start.AddDays(1), schedule.Changes.Single().StartsAt);
        Assert.IsNull(schedule.Changes.Single().Accepted);

        string Field(string name) => Regex.Match(html, $"name=\"{name}\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    }
}
