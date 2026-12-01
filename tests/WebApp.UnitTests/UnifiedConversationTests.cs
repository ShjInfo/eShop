using System.Net;
using eShop.WebApp.Services.Commerce;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class UnifiedConversationTests
{
    [TestMethod]
    public async Task LetterDetailOpensVerifiedContactInSameConversationWithoutMarkingOrSending()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var thread = Guid.NewGuid();
        var older = Guid.NewGuid();
        host.Backend.Commerce.SeedInbox("alice",
            new WebPrivateMessage(Guid.NewGuid(), thread, "待核对配送", "<script>原信件</script>", "联系人", false, true, DateTime.UtcNow)
            { ContactId = CommerceBackend.TestContactId, Attachments = [new(Guid.NewGuid(), "合同.txt", 5)] },
            new WebPrivateMessage(Guid.NewGuid(), older, "上次约定", "历史内容", "联系人", true, true, DateTime.UtcNow.AddDays(-1))
            { ContactId = CommerceBackend.TestContactId });
        using var response = await browser.GetAsync($"/messages/{thread:D}");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("aria-label=\"统一会话\"", html);
        Assert.Contains($"data-contact=\"{CommerceBackend.TestContactId:D}\"", html);
        Assert.Contains($"data-focus-thread=\"{thread:D}\"", html);
        Assert.Contains("上次约定", html);
        Assert.Contains("合同.txt", html);
        Assert.Contains("private-chat/chat.mjs?v=", html);
        Assert.DoesNotContain("/messages/reply/", html);
        Assert.IsFalse(host.Backend.Commerce.Inbox("alice")[0].IsRead);
        Assert.AreEqual(0, host.Backend.Commerce.ChatWrites);
        Assert.IsEmpty(host.Backend.Commerce.MessageReplies);
    }

    [TestMethod]
    public async Task UnacceptedSenderAndSystemNoticeRemainReadableWithoutEncryptedSendToken()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        foreach (var system in new[] { false, true })
        {
            var thread = Guid.NewGuid();
            host.Backend.Commerce.SeedInbox("alice", new WebPrivateMessage(Guid.NewGuid(), thread, "来信", "正文", "发送人", false, true, DateTime.UtcNow) { IsSystem = system });
            using var response = await browser.GetAsync($"/messages/{thread:D}");
            var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("data-readonly=\"true\"", html);
            Assert.Contains(system ? "平台通知，仅供查看。" : "双方同意添加联系人并核对配对码后", html);
            Assert.DoesNotContain("/messages/reply/", html);
        }
        using var stranger = host.Browser();
        using var denied = await stranger.GetAsync($"/messages/{Guid.NewGuid():D}");
        Assert.AreEqual(HttpStatusCode.Redirect, denied.StatusCode);
    }
}
