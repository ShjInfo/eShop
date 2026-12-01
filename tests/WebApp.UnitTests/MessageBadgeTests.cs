using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class MessageBadgeTests
{
    public TestContext TestContext { get; set; }=null!;

    [TestMethod]
    public async Task PreviewStaysReadOnlyAndOpensIndependentMessagesFromTheStore()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var entered = await browser.SelectAsync("browse", "10");
        using var storeProfile = await browser.GetAsync("/profile");
        var html = WebUtility.HtmlDecode(await storeProfile.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.Contains("data-message-preview", html);
        Assert.Contains("data-message-workspace-link", html);
        Assert.DoesNotContain("data-navigation-key=\"message-contacts\"", html);
        Assert.DoesNotContain("aria-label=\"站内私信\"", html);
        Assert.DoesNotContain("aria-label=\"购物车\" aria-current", html);
        using var preview = await browser.GetAsync("/messages/preview");
        Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode);
        Assert.IsTrue(preview.Headers.CacheControl!.NoStore);
        var result = await preview.Content.ReadFromJsonAsync<JsonElement>(TestContext.CancellationToken);
        Assert.AreEqual("alice", result.GetProperty("account").GetString());
        var rows = result.GetProperty("rows");
        Assert.AreEqual(host.Backend.Commerce.Inbox("alice").Select(row=>row.ThreadId).Distinct().Count(), rows.GetArrayLength());
        Assert.IsTrue(rows[0].GetProperty("url").GetString()!.StartsWith("/messages/", StringComparison.Ordinal));
        Assert.IsTrue(rows[0].TryGetProperty("readToken", out _));
        Assert.IsFalse(rows[0].TryGetProperty("attachments", out _));
        using var chats = await browser.GetAsync("/messages/chats");
        Assert.AreEqual(HttpStatusCode.OK, chats.StatusCode);
        var messaging = await chats.Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.DoesNotContain("profile-menu-drawer", messaging);
        Assert.Contains("message-contacts-drawer", messaging);
        Assert.AreEqual(10, (await browser.ContextAsync()).BrowseShop?.Id);
        using var left = await browser.SelectAsync("browse", "", "/profile");
        using var platformProfile = await browser.GetAsync("/profile");
        html = await platformProfile.Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.Contains("data-message-workspace-link", html);
        using var cart = await browser.GetAsync("/cart");
        Assert.AreEqual(HttpStatusCode.OK, cart.StatusCode);
        Assert.DoesNotContain("profile-menu-drawer", await cart.Content.ReadAsStringAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task NotificationsIncludeOlderItemsAndSortByTimeInsteadOfUnreadPriority()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var now = DateTime.UtcNow;
        host.Backend.Commerce.SeedInbox("alice", Enumerable.Range(0,6).Select(i =>
            new eShop.WebApp.Services.Commerce.WebPrivateMessage(Guid.NewGuid(), Guid.NewGuid(), $"通知{i}", "摘要", "同一发送人", i <= 2, true, now.AddMinutes(-i))).Reverse().ToArray());
        using var preview = await browser.GetAsync("/messages/preview");
        var result = await preview.Content.ReadFromJsonAsync<JsonElement>();
        var rows = result.GetProperty("rows").EnumerateArray().ToArray();
        Assert.HasCount(6, rows);
        Assert.IsTrue(rows.All(row=>row.GetProperty("name").GetString()=="同一发送人"));
        CollectionAssert.AreEqual(Enumerable.Range(0,6).Select(i=>$"通知{i} · 摘要").ToArray(), rows.Select(row=>row.GetProperty("preview").GetString()).ToArray());
        Assert.IsFalse(rows[0].GetProperty("unread").GetBoolean());
        Assert.IsTrue(rows.All(row=>row.GetProperty("id").GetString() is not null && long.TryParse(row.GetProperty("stamp").GetString(),out _)));
        using var guest = host.Browser(); using var denied = await guest.GetAsync("/messages/preview");
        Assert.AreEqual(HttpStatusCode.Redirect, denied.StatusCode);
    }

    [TestMethod]
    public async Task NotificationReadRequiresCsrfAndCapturedAccount()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        host.Backend.Commerce.SeedUnread("alice", 2);
        var thread = host.Backend.Commerce.Inbox("alice")[0].ThreadId;
        using var scope = host.App.Services.CreateScope();
        var forms = scope.ServiceProvider.GetRequiredService<eShop.WebApp.Services.Commerce.WebStoreForms>();
        var token = forms.Protect(new("alice", 0, "个人资料"), "notification-read", order: thread);
        async Task<HttpResponseMessage> Mark(bool csrf)
        {
            var fields = new Dictionary<string, string> { ["Token"] = token };
            if (csrf)
            {
                using var anti = await browser.GetAsync("/__test/token");
                fields["__RequestVerificationToken"] = (await anti.Content.ReadFromJsonAsync<string>())!;
            }
            return await browser.SendAsync(new(HttpMethod.Post, "https://web.test/messages/notifications/read")
            { Content = new FormUrlEncodedContent(fields) });
        }
        using var rejected = await Mark(false);
        Assert.AreEqual(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.IsFalse(host.Backend.Commerce.Inbox("alice")[0].IsRead);
        using var accepted = await Mark(true);
        Assert.AreEqual(HttpStatusCode.OK, accepted.StatusCode);
        Assert.AreEqual(1, (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("count").GetInt32());
        using var repeated = await Mark(true);
        Assert.AreEqual(1, (await repeated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("count").GetInt32());
        using var other = await browser.GetAsync("/__test/signin/bob");
        using var stale = await Mark(true);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [TestMethod]
    public async Task BadgeUsesCurrentAccountCapsAtEllipsisAndCountingDoesNotMarkRead()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        host.Backend.Commerce.SeedUnread("alice",105);
        host.Backend.Commerce.SeedUnread("bob",3);
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var page=await browser.GetAsync("/profile");
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.Contains("105条未读",html);Assert.Contains("data-message-account=\"alice\"",html);
        var badge=Regex.Match(html,"<span[^>]*data-message-badge[^>]*>.*?</span>").Value;
        Assert.Contains("...",badge);Assert.DoesNotContain("99+",badge);Assert.DoesNotContain("hidden",badge.Replace("aria-hidden", "aria-concealed"));
        using var count=await browser.GetAsync("/messages/unread-count");
        Assert.IsTrue(count.Headers.CacheControl!.NoStore);
        var value=await count.Content.ReadFromJsonAsync<JsonElement>(TestContext.CancellationToken);
        Assert.AreEqual("alice",value.GetProperty("account").GetString());Assert.AreEqual(105,value.GetProperty("count").GetInt32());
        Assert.IsTrue(host.Backend.Commerce.Inbox("alice").All(m=>!m.IsRead));
        using var switchAccount=await browser.GetAsync("/__test/signin/bob");
        using var bob=await browser.GetAsync("/messages/unread-count");
        value=await bob.Content.ReadFromJsonAsync<JsonElement>(TestContext.CancellationToken);
        Assert.AreEqual("bob",value.GetProperty("account").GetString());Assert.AreEqual(3,value.GetProperty("count").GetInt32());
        host.Backend.Commerce.SeedUnread("bob",0);
        using var empty=await browser.GetAsync("/profile");
        html=await empty.Content.ReadAsStringAsync(TestContext.CancellationToken);
        badge=Regex.Match(html,"<span[^>]*data-message-badge[^>]*>.*?</span>").Value;
        Assert.Contains("hidden",badge);
        using var anonymous=host.Browser();using var denied=await anonymous.GetAsync("/messages/unread-count");
        Assert.AreEqual(HttpStatusCode.Redirect,denied.StatusCode);
        using var publicPage=await anonymous.GetAsync("/");
        Assert.DoesNotContain("data-message-badge-link",await publicPage.Content.ReadAsStringAsync(TestContext.CancellationToken));
    }
}
