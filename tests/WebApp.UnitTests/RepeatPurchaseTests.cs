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

    [TestMethod]
    public async Task RetentionJourneyConnectsCommunityReadyOrderAndExplicitSecondCheckout()
    {
        const string communityUrl = "/profile/community-service";
        const string checkoutUrl = "/checkout?shop=10";
        var district = Guid.NewGuid();
        var backend = new WorkspaceBackend
        {
            CustomerCommunity = new(district, "隔离试点", "隔离团长", new("团长办公室", "09:00—17:00", ""), [], [])
        };
        backend.Commerce.SetCart("alice", 10, new(1, "CNY", [
            new(9, Guid.NewGuid(), "试点纸巾", 15, 1, 12, true, false, true),
            new(12, Guid.NewGuid(), "将下架的试点商品", 4, 1, 5, true, false, true)
        ]) { Quote = "first-review" });
        await using var host = await WorkspaceTestHost.StartAsync(sharedBackend: backend);
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        Assert.Contains(communityUrl, await Read("/profile"));
        var workForm = Fields(await Read(communityUrl), "_handler", "__RequestVerificationToken", "accountSubject", "districtId");
        workForm["kind"] = "咨询";
        workForm["title"] = "串联走单隔离事项";
        workForm["detail"] = "合成咨询";
        using var workSubmit = await Post(communityUrl, workForm);
        Assert.AreEqual(HttpStatusCode.Redirect, workSubmit.StatusCode);
        Assert.Contains("待受理", await Read(communityUrl));
        var service = backend.CustomerCommunity!;
        var work = service.Work.Single();
        backend.CustomerCommunity = service with { Work = [work with { State = "办理中" }] };
        Assert.Contains("办理中", await Read(communityUrl));

        var firstUrl = await Checkout(0, 19);
        var orders = backend.Commerce.Orders("alice", 10);
        var first = orders.Single();
        Assert.Contains("待付款", await Read(firstUrl));
        first = first with { OrderNumber = "WK53-WEB-FIRST", OrderStatus = 2, PaymentStatus = 2, PickupStatus = "ready" };
        orders[0] = first;
        backend.TradeReminderItems = [new("pickup-ready", Guid.NewGuid(), 10, first.RequestId, first.OrderNumber, DateTime.UtcNow, null, null)];
        var reminders = await Read("/profile/trade-reminders");
        Assert.Contains(firstUrl, reminders);
        Assert.Contains("可自提", reminders);
        Assert.DoesNotContain("按上次清单选购", await Read(firstUrl));

        orders[0] = first with { OrderStatus = 6, PickupStatus = "completed", CanRepeatPurchase = true };
        backend.Commerce.RepeatFixture = new(first.RequestId, first.OrderNumber, 10, "隔离试点店", "CNY", "CNY", "营业中",
            "营业时段 09:00–17:00", "配送", "review-current",
            [new(9, "试点纸巾", 1, 15, 15, 12, "常规规格", "常规规格", null, null, null),
             new(12, "将下架的试点商品", 1, 4, null, null, "常规规格", "", null, null, "商品已下架。")]);
        Assert.Contains("按上次清单选购", await Read(firstUrl));
        var repeatUrl = firstUrl + "/repeat-purchase";
        var review = await Read(repeatUrl);
        Assert.Contains("商品已下架", review);
        Assert.HasCount(1, orders);
        using var merged = await Post(repeatUrl, Fields(review, "_handler", "__RequestVerificationToken", "formToken", "confirmation"));
        Assert.AreEqual("/store/10/cart?notice=added", merged.Headers.Location?.PathAndQuery);
        Assert.HasCount(1, orders);
        Assert.DoesNotContain("将下架的试点商品", await Read(merged.Headers.Location!.PathAndQuery));

        var secondUrl = await Checkout(1, 15);
        var second = orders.Single(order => order.RequestId != first.RequestId);
        Assert.HasCount(2, orders);
        Assert.AreNotEqual(firstUrl, secondUrl);
        Assert.Contains("待付款", await Read(secondUrl));
        using var switchAccount = await browser.GetAsync("/__test/signin/bob");
        Assert.DoesNotContain("串联走单隔离事项", await Read(communityUrl));
        Assert.DoesNotContain("WK53-WEB-FIRST", await Read("/profile/trade-reminders"));
        using var denied = await browser.GetAsync(secondUrl);
        Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
        Console.WriteLine($"RETENTION_WEB\t{work.Id}\t{first.RequestId}\t{second.RequestId}\t19.00\t15.00\tpending-payment");

        async Task<string> Read(string path)
        {
            using var response = await browser.GetAsync(path);
            response.EnsureSuccessStatusCode();
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }

        Task<HttpResponseMessage> Post(string path, Dictionary<string, string> fields) => browser.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, "https://web.test" + path) { Content = new FormUrlEncodedContent(fields) });

        async Task<string> Checkout(int previous, decimal expected)
        {
            var fields = Fields(await Read(checkoutUrl), "_handler", "__RequestVerificationToken", "Input.Token");
            fields["Input.Action"] = "review";
            fields["Input.Recipient"] = "隔离顾客";
            fields["Input.Phone"] = "1234567";
            fields["Input.Address"] = "隔离地址";
            using var checkoutReview = await Post(checkoutUrl, fields);
            var text = WebUtility.HtmlDecode(await checkoutReview.Content.ReadAsStringAsync());
            Assert.Contains("请确认本次订单", text);
            Assert.HasCount(previous, backend.Commerce.Checkouts);
            var submit = Fields(text, "_handler", "__RequestVerificationToken", "Input.Token", "Input.Confirmation");
            submit["Input.Action"] = "submit";
            using var placed = await Post(checkoutUrl, submit);
            Assert.AreEqual(HttpStatusCode.Redirect, placed.StatusCode);
            Assert.AreEqual(expected, backend.Commerce.Checkouts.Last().ExpectedTotal);
            return placed.Headers.Location!.PathAndQuery;
        }

        static Dictionary<string, string> Fields(string html, params string[] names) => names.ToDictionary(name => name, name =>
        {
            var value = Regex.Match(html, $"name=\"{Regex.Escape(name)}\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            Assert.IsFalse(string.IsNullOrWhiteSpace(value), "Missing form field " + name);
            return value;
        });
    }

}
