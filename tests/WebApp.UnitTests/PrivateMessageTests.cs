using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using eShop.WebApp.Services.Commerce;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed partial class PrivateMessageTests
{
    public TestContext TestContext { get; set; } = null!;
    private static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3];
    private async Task<string> Html(TestBrowser browser, string path)
    {
        using var response = await browser.GetAsync(path);
        var html=await response.Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.IsTrue(response.IsSuccessStatusCode,$"GET {path}: HTTP {(int)response.StatusCode}; {WebUtility.HtmlDecode(html)}");
        return html;
    }
    private static Dictionary<string, string> Form(string html, string action)
    {
        var form = Regex.Matches(html, "<form\\b[^>]*>.*?</form>", RegexOptions.Singleline).Select(m => m.Value).Single(m => m.Contains($"action=\"{action}\"", StringComparison.Ordinal));
        var values = new Dictionary<string, string>();
        foreach (Match input in Regex.Matches(form, "<input\\b[^>]*>"))
        {
            string Attr(string key) => WebUtility.HtmlDecode(Regex.Match(input.Value, key + "=\"([^\"]*)\"").Groups[1].Value);
            if (Attr("type") == "hidden") values[Attr("name")] = Attr("value");
        }
        return values;
    }
    private static Task<HttpResponseMessage> Post(TestBrowser browser, string action, Dictionary<string, string> fields) =>
        browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://web.test" + action) { Content = new FormUrlEncodedContent(fields) });
    private static Task<HttpResponseMessage> Upload(TestBrowser browser, Dictionary<string, string> fields, params WebMessageFile[] files)
    {
        var body = new MultipartFormDataContent();
        foreach (var field in fields) body.Add(new StringContent(field.Value), field.Key);
        foreach (var file in files) body.Add(new ByteArrayContent(file.Content), "Files", file.FileName);
        return browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://web.test/messages/prepare") { Content = body });
    }
    private async Task<string> Follow(TestBrowser browser, HttpResponseMessage redirect)
    {
        if (redirect.StatusCode != HttpStatusCode.Redirect)
        {
            var problem = await redirect.Content.ReadAsStringAsync(TestContext.CancellationToken);
            Assert.Fail("Expected redirect: " + string.Join("\n", problem.Split('\n').Take(8)));
        }
        return await Html(browser, redirect.Headers.Location!.OriginalString);
    }
    private async Task<Dictionary<string, string>> Draft(TestBrowser browser, string path = "/messages/compose", string recipients = "bob", string text = "测试正文")
    {
        var fields = Form(await Html(browser, path), "/messages/prepare");
        fields["Recipient"] = recipients; fields["Title"] = "网页测试私信"; fields["Text"] = text; return fields;
    }
    private static async Task Login(TestBrowser browser, string subject = "alice") { using var response = await browser.GetAsync("/__test/signin/" + subject); }

    [TestMethod]
    public async Task ComposePreviewsRecipientsAndFilesThenSendsOnceAndKeepsRecentThread()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await Login(browser);
        host.Backend.Commerce.MessageReadDelayMs = 20;
        var input = await Draft(browser, recipients: " bob， carol / BOB ");
        using var prepared = await Upload(browser, input, new WebMessageFile("图片.png", Png), new WebMessageFile("说明.txt", Encoding.UTF8.GetBytes("附件正文")));
        var review = await Follow(browser, prepared); Assert.Contains("确认发送", WebUtility.HtmlDecode(review)); Assert.HasCount(0, host.Backend.Commerce.MessageSends);
        var send = Form(review, "/messages/send");
        using var sent = await Post(browser, "/messages/send", send);
        var receipt = await Follow(browser, sent); Assert.Contains("正式信件已发送", WebUtility.HtmlDecode(receipt));
        using var duplicate = await Post(browser, "/messages/send", send); Assert.AreEqual(HttpStatusCode.Redirect, duplicate.StatusCode);
        var request = host.Backend.Commerce.MessageSends.Single().Request;
        Assert.AreEqual("bob,carol", request.RecipientUserName); Assert.HasCount(2, request.Attachments); CollectionAssert.AreEqual(Png, request.Attachments[0].Content);
        var recent = await Html(browser, "/messages/sent"); Assert.Contains("网页测试私信", WebUtility.HtmlDecode(recent));
        var thread = await Html(browser, "/messages/" + request.Id); Assert.Contains("查看附件", WebUtility.HtmlDecode(thread));
        Assert.IsFalse(host.Backend.Commerce.Calls.Any(c => c.Shop != 0));
    }

    [TestMethod]
    public async Task LostSendResponseRetriesSameImmutablePayloadAndBlocksEditing()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await Login(browser);
        using var prepared = await Upload(browser, await Draft(browser), new WebMessageFile("图.png", Png));
        var send = Form(await Follow(browser, prepared), "/messages/send"); host.Backend.Commerce.LoseNextMessageResponse = true;
        send["Text"] = "篡改正文"; send["Recipient"] = "mallory";
        using var failed = await Post(browser, "/messages/send", send); var uncertain = await Follow(browser, failed);
        Assert.Contains("发送结果尚未确认", WebUtility.HtmlDecode(uncertain)); Assert.DoesNotContain("action=\"/messages/edit\"", uncertain);
        using var edit = await Post(browser, "/messages/edit", Form(uncertain, "/messages/send")); Assert.AreEqual(HttpStatusCode.BadRequest, edit.StatusCode);
        using var retry = await Post(browser, "/messages/send", Form(uncertain, "/messages/send")); Assert.Contains("正式信件已发送", WebUtility.HtmlDecode(await Follow(browser, retry)));
        var attempts = host.Backend.Commerce.MessageSends; Assert.HasCount(2, attempts);
        Assert.AreEqual(JsonSerializer.Serialize(attempts[0].Request), JsonSerializer.Serialize(attempts[1].Request));
        Assert.AreEqual("测试正文", attempts[0].Request.Text); Assert.HasCount(1, host.Backend.Commerce.Thread("alice", attempts[0].Request.Id));
    }

    [TestMethod]
    public async Task UploadLimitsAndInvalidFilesPreserveTextWithoutSending()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await Login(browser);
        foreach (var file in new[] { new WebMessageFile("../路径.txt", [1]), new WebMessageFile("空文件.txt", []), new WebMessageFile("过大.txt", new byte[1048577]) })
        {
            using var prepared = await Upload(browser, await Draft(browser, text: "输入应保留"), file); var html = WebUtility.HtmlDecode(await Follow(browser, prepared));
            Assert.Contains("输入应保留", html); Assert.Contains("本次新选附件未暂存", html); Assert.DoesNotContain("action=\"/messages/send\"", html);
        }
        var tooLong = await Draft(browser); tooLong["Text"] = new string('字', 4001);
        using var longText = await Upload(browser, tooLong); Assert.Contains("4000", await Follow(browser, longText));
        Assert.HasCount(0, host.Backend.Commerce.MessageSends);
    }

    [TestMethod]
    public async Task PrepareAndSendEnforceAntiforgeryAccountAndReview()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await Login(browser);
        var fields = await Draft(browser);
        using var premature = await Post(browser, "/messages/send", fields); Assert.AreEqual(HttpStatusCode.BadRequest, premature.StatusCode);
        var csrf = fields["__RequestVerificationToken"]; fields.Remove("__RequestVerificationToken");
        using var missingCsrf = await Upload(browser, fields); Assert.AreEqual(HttpStatusCode.BadRequest, missingCsrf.StatusCode); fields["__RequestVerificationToken"] = csrf;
        await Login(browser, "bob"); var bobFields = await Draft(browser); fields["__RequestVerificationToken"] = bobFields["__RequestVerificationToken"];
        using var stale = await Upload(browser, fields); Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        fields["Token"] += "tampered"; using var tampered = await Upload(browser, fields); Assert.AreEqual(HttpStatusCode.BadRequest, tampered.StatusCode);
        Assert.HasCount(0, host.Backend.Commerce.MessageSends);
    }

    [TestMethod]
    public async Task InvalidRecipientFailureCanEditAndOldDraftCannotSend()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await Login(browser);
        using var prepared = await Upload(browser, await Draft(browser, recipients: "missing"), new WebMessageFile("图.png", Png));
        var review = await Follow(browser, prepared); var oldSend = Form(review, "/messages/send");
        using var rejected = await Post(browser, "/messages/send", oldSend); var error = await Follow(browser, rejected); Assert.Contains("收件人不存在", WebUtility.HtmlDecode(error));
        using var edited = await Post(browser, "/messages/edit", Form(error, "/messages/edit")); var editing = await Follow(browser, edited); Assert.Contains("图.png", WebUtility.HtmlDecode(editing));
        using var old = await Post(browser, "/messages/send", oldSend); Assert.AreEqual(HttpStatusCode.Conflict, old.StatusCode);
        var input = Form(editing, "/messages/prepare"); input["Recipient"] = "bob"; input["Title"] = "修改后标题"; input["Text"] = "修改后正文";
        using var fixedReview = await Upload(browser, input); using var sent = await Post(browser, "/messages/send", Form(await Follow(browser, fixedReview), "/messages/send"));
        Assert.Contains("正式信件已发送", WebUtility.HtmlDecode(await Follow(browser, sent)));
        var attempts = host.Backend.Commerce.MessageSends; Assert.HasCount(2, attempts); Assert.AreNotEqual(attempts[0].Request.Id, attempts[1].Request.Id); Assert.HasCount(1, attempts[1].Request.Attachments);
    }

    [TestMethod]
    public async Task ReplyUsesIncomingParentAndSameIdOnRetryAndGroupNoticeIsBlocked()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await Login(browser);
        var parent = host.Backend.Commerce.Inbox("alice").Single(); var path = $"/messages/reply/{parent.ThreadId}/{parent.Id}";
        var input = await Draft(browser, path, text: "回复正文"); using var prepared = await Upload(browser, input);
        var review = await Follow(browser, prepared); var send = Form(review, "/messages/send"); send["Parent"] = Guid.NewGuid().ToString(); host.Backend.Commerce.LoseNextReplyResponse = true;
        using var lost = await Post(browser, "/messages/send", send); var uncertain = await Follow(browser, lost);
        using var retry = await Post(browser, "/messages/send", Form(uncertain, "/messages/send")); Assert.Contains("正式信件已发送", WebUtility.HtmlDecode(await Follow(browser, retry)));
        Assert.HasCount(2, host.Backend.Commerce.MessageReplies); Assert.AreEqual(parent.Id, host.Backend.Commerce.MessageReplies[0].Parent);
        Assert.AreEqual(host.Backend.Commerce.MessageReplies[0].Request, host.Backend.Commerce.MessageReplies[1].Request);
        Assert.HasCount(2, host.Backend.Commerce.Thread("alice", parent.ThreadId));
        host.Backend.Commerce.GroupNotice("bob"); await Login(browser, "bob"); var notice = host.Backend.Commerce.Inbox("bob").Single();
        using var denied = await browser.GetAsync($"/messages/reply/{notice.ThreadId}/{notice.Id}"); Assert.AreEqual(HttpStatusCode.Conflict, denied.StatusCode);
        using var otherAccount = await browser.GetAsync(path); Assert.AreEqual(HttpStatusCode.NotFound, otherAccount.StatusCode);
    }

    [TestMethod]
    public async Task RemovingStagedAttachmentsPreservesCurrentUnsavedText()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await Login(browser);
        using var prepared = await Upload(browser, await Draft(browser), new WebMessageFile("图.png", Png));
        using var edit = await Post(browser, "/messages/edit", Form(await Follow(browser, prepared), "/messages/edit"));
        var input = Form(await Follow(browser, edit), "/messages/prepare");
        input["RemoveFiles"] = "true"; input["Recipient"] = "carol"; input["Title"] = "刚改的标题"; input["Text"] = "尚未核对的最新正文";
        using var removed = await Post(browser, "/messages/edit", input); var html = WebUtility.HtmlDecode(await Follow(browser, removed));
        Assert.Contains("刚改的标题", html); Assert.Contains("尚未核对的最新正文", html); Assert.Contains("carol", html); Assert.DoesNotContain("已暂存附件", html);
        Assert.HasCount(0, host.Backend.Commerce.MessageSends);
    }

    [TestMethod]
    public async Task AttachmentPreviewDownloadAndTokensRespectAccountAndFileIdentity()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await Login(browser);
        using var prepared = await Upload(browser, await Draft(browser), new WebMessageFile("图片.png", Png), new WebMessageFile("页面.html", Encoding.UTF8.GetBytes("<script>alert(1)</script>")));
        using var sent = await Post(browser, "/messages/send", Form(await Follow(browser, prepared), "/messages/send")); await Follow(browser, sent);
        var id = host.Backend.Commerce.MessageSends.Single().Request.Id; var html = await Html(browser, "/messages/" + id);
        var links = Regex.Matches(html, "href=\"(/messages/attachments/[^\"]+)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Where(s => !s.Contains("download=true", StringComparison.Ordinal)).ToArray();
        using var preview = await browser.GetAsync(links[0]); Assert.AreEqual("image/png", preview.Content.Headers.ContentType!.MediaType); Assert.IsNull(preview.Content.Headers.ContentDisposition);
        Assert.Contains("sandbox", string.Join("", preview.Headers.GetValues("Content-Security-Policy"))); CollectionAssert.AreEqual(Png, await preview.Content.ReadAsByteArrayAsync(TestContext.CancellationToken));
        using var download = await browser.GetAsync(links[0] + "&download=true"); Assert.AreEqual("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        using var unsafeHtml = await browser.GetAsync(links[1]); Assert.AreEqual("application/octet-stream", unsafeHtml.Content.Headers.ContentType!.MediaType); Assert.AreEqual("attachment", unsafeHtml.Content.Headers.ContentDisposition!.DispositionType);
        var swapped = Regex.Replace(links[0], "/attachments/[0-9a-f-]+", "/attachments/" + Guid.NewGuid()); using var otherFile = await browser.GetAsync(swapped); Assert.AreEqual(HttpStatusCode.BadRequest, otherFile.StatusCode);
        await Login(browser, "mallory"); using var crossAccount = await browser.GetAsync(links[0]); Assert.AreEqual(HttpStatusCode.Conflict, crossAccount.StatusCode);
        var recent = await Html(browser, "/messages/sent"); Assert.DoesNotContain("网页测试私信", WebUtility.HtmlDecode(recent));
    }

    [TestMethod]
    public async Task MarkReadIsAnAccountBoundPostAndPersonalPagesHideShopSwitcher()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await Login(browser);
        using var selected = await browser.SelectAsync("browse", "20", "/messages");
        var parent = host.Backend.Commerce.Inbox("alice").Single(); var html = await Html(browser, "/messages/" + parent.ThreadId);
        Assert.DoesNotContain("shop-context-bar", html); Assert.IsFalse(host.Backend.Commerce.Inbox("alice").Single().IsRead);
        using var read = await Post(browser, "/messages/read", Form(html, "/messages/read")); Assert.AreEqual(HttpStatusCode.Redirect, read.StatusCode); Assert.IsTrue(host.Backend.Commerce.Inbox("alice").Single().IsRead);
        foreach (var path in new[] { "/profile", "/profile/details", "/profile/addresses" }) Assert.DoesNotContain("shop-context-bar", await Html(browser, path));
        Assert.DoesNotContain("shop-context-bar", await Html(browser, "/"));
    }
}
