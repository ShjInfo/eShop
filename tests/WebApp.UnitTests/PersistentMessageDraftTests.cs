using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using eShop.WebApp.Services.Commerce;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace eShop.WebApp.UnitTests;

public sealed partial class PrivateMessageTests
{
    private sealed class DurableTestFolder : IDisposable
    {
        private readonly string allowed = Path.GetFullPath(Path.Combine(".codex", "validation", "web-draft-tests")) + Path.DirectorySeparatorChar;
        public string Root { get; } = Path.GetFullPath(Path.Combine(".codex", "validation", "web-draft-tests", Guid.NewGuid().ToString("N")));
        public void Dispose()
        {
            if (!Root.StartsWith(allowed, StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(Path.GetFileName(Root), "N", out _)) throw new InvalidOperationException("Invalid test cleanup path.");
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }
    private static Guid DraftId(string html) => Guid.Parse(Regex.Match(html, "data-draft-id=\"([^\"]+)\"").Groups[1].Value);
    private static Task<HttpResponseMessage> SaveDraft(TestBrowser browser, Dictionary<string, string> fields, params WebMessageFile[] files)
    {
        var body = new MultipartFormDataContent();
        foreach (var field in fields) body.Add(new StringContent(field.Value), field.Key);
        foreach (var file in files) body.Add(new ByteArrayContent(file.Content), "Files", file.FileName);
        return browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://web.test/messages/save") { Content = body });
    }

    [TestMethod]
    public async Task IncompleteDraftAndAttachmentSurviveNewHostWithoutExpiringAndAreEncrypted()
    {
        using var folder = new DurableTestFolder(); Guid id;
        await using (var first = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root))
        {
            using var browser = first.Browser(); await Login(browser);
            var input = await Draft(browser, text: "刷新和重启后仍需恢复的正文"); input["Recipient"] = "";
            using var saved = await SaveDraft(browser, input, new WebMessageFile("持久附件.png", Png));
            var html = await Follow(browser, saved); id = DraftId(html);
            Assert.Contains("刷新和重启后仍需恢复的正文", WebUtility.HtmlDecode(html));
            Assert.HasCount(0, first.Backend.Commerce.MessageSends);
        }
        foreach (var path in Directory.EnumerateFiles(folder.Root, "*.draft", SearchOption.AllDirectories))
        {
            var bytes = await File.ReadAllBytesAsync(path, TestContext.CancellationToken);
            Assert.DoesNotContain("刷新和重启后仍需恢复的正文", Encoding.UTF8.GetString(bytes));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-3));
        }
        await using var restarted = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root); using var after = restarted.Browser(); await Login(after);
        var restored = WebUtility.HtmlDecode(await Html(after, "/messages/compose"));
        Assert.AreEqual(id, DraftId(restored)); Assert.Contains("刷新和重启后仍需恢复的正文", restored); Assert.Contains("持久附件.png", restored);
        var listing = WebUtility.HtmlDecode(await Html(after, "/messages/drafts")); Assert.Contains(id.ToString(), listing);
        Assert.HasCount(0, restarted.Backend.Commerce.MessageSends);
    }

    [TestMethod]
    public async Task SavedDraftAndStateCannotBeReadOrOverwrittenByAnotherAccount()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await Login(browser);
        var input = await Draft(browser, text: "Alice专属草稿"); using var saved = await SaveDraft(browser, input); var html = await Follow(browser, saved); var id = DraftId(html);
        var oldForm = Form(html, "/messages/prepare");
        await Login(browser, "bob"); var bob = await Draft(browser); oldForm["__RequestVerificationToken"] = bob["__RequestVerificationToken"];
        using var page = await browser.GetAsync("/messages/compose?id=" + id); Assert.AreEqual(HttpStatusCode.NotFound, page.StatusCode);
        using var state = await browser.GetAsync("/messages/draft-state/" + id); Assert.AreEqual(HttpStatusCode.NotFound, state.StatusCode);
        using var write = await SaveDraft(browser, oldForm); Assert.AreEqual(HttpStatusCode.Conflict, write.StatusCode);
        Assert.DoesNotContain("Alice专属草稿", WebUtility.HtmlDecode(await Html(browser, "/messages/drafts")));
        await Login(browser); Assert.Contains("Alice专属草稿", WebUtility.HtmlDecode(await Html(browser, "/messages/compose?id=" + id)));
    }

    [TestMethod]
    public async Task TwoHostsRejectStaleWritesButNewestSameEditorBeaconCanWin()
    {
        using var folder = new DurableTestFolder();
        await using var first = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root); using var a = first.Browser(); await Login(a);
        var original = await Draft(a); var id = DraftId(await Html(a, "/messages/compose"));
        await using var second = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root); using var b = second.Browser(); await Login(b);
        var other = Form(await Html(b, "/messages/compose?id=" + id), "/messages/prepare");
        original["Editor"] = Guid.NewGuid().ToString(); original["Sequence"] = "2"; original["Text"] = "较新内容";
        using var newer = await SaveDraft(a, original); await Follow(a, newer);
        other["Text"] = "旧页面覆盖"; using var conflict = await SaveDraft(b, other); Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        original["Sequence"] = "3"; original["Text"] = "刷新前最后输入";
        using var beacon = await SaveDraft(a, original); var current = WebUtility.HtmlDecode(await Follow(a, beacon)); Assert.Contains("刷新前最后输入", current);
        original["Sequence"] = "1"; original["Text"] = "迟到旧请求";
        using var late = await SaveDraft(a, original); Assert.AreEqual(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Contains("刷新前最后输入", WebUtility.HtmlDecode(await Html(b, "/messages/compose?id=" + id)));
    }

    [TestMethod]
    public async Task InterruptedSendRestoresUncertainExactRequestAfterRestartAndDoesNotDuplicate()
    {
        using var folder = new DurableTestFolder(); var backend = new WorkspaceBackend(); Guid id;
        await using (var first = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root, sharedBackend: backend))
        {
            using var browser = first.Browser(); await Login(browser);
            using var prepared = await Upload(browser, await Draft(browser), new WebMessageFile("图.png", Png));
            var html = await Follow(browser, prepared); var send = Form(html, "/messages/send"); backend.Commerce.CrashAfterNextMessageCommit = true;
            using var interrupted = await Post(browser, "/messages/send", send); Assert.AreEqual(HttpStatusCode.InternalServerError, interrupted.StatusCode);
            id = backend.Commerce.MessageSends.Single().Request.Id;
        }
        await using var restarted = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root, sharedBackend: backend); using var after = restarted.Browser(); await Login(after);
        var recovered = WebUtility.HtmlDecode(await Html(after, "/messages/compose?id=" + id)); Assert.Contains("结果尚未确认", recovered); Assert.DoesNotContain("action=\"/messages/edit\"", recovered);
        using var retry = await Post(after, "/messages/send", Form(recovered, "/messages/send")); Assert.Contains("正式信件已发送", WebUtility.HtmlDecode(await Follow(after, retry)));
        Assert.HasCount(2, backend.Commerce.MessageSends);
        Assert.AreEqual(JsonSerializer.Serialize(backend.Commerce.MessageSends[0].Request), JsonSerializer.Serialize(backend.Commerce.MessageSends[1].Request));
        Assert.HasCount(1, backend.Commerce.Thread("alice", id));
    }

    [TestMethod]
    public async Task MissingSummaryRebuildsAndCorruptPayloadIsNeverReplacedWithBlankDraft()
    {
        using var folder = new DurableTestFolder(); Guid id;
        await using (var host = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root))
        {
            using var browser = host.Browser(); await Login(browser); using var saved = await SaveDraft(browser, await Draft(browser, text: "不可丢弃")); id = DraftId(await Follow(browser, saved));
        }
        var payload = Directory.EnumerateFiles(folder.Root, "*.draft", SearchOption.AllDirectories).Single(); File.Delete(payload + ".info");
        await using (var recovered = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root))
        {
            using var browser = recovered.Browser(); await Login(browser); Assert.Contains(id.ToString(), await Html(browser, "/messages/drafts")); Assert.IsTrue(File.Exists(payload + ".info"));
        }
        await File.WriteAllTextAsync(payload, "corrupt-test-data", TestContext.CancellationToken);
        await using var damaged = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root); using var after = damaged.Browser(); await Login(after);
        using var page = await after.GetAsync("/messages/compose?id=" + id); Assert.AreEqual(HttpStatusCode.Conflict, page.StatusCode);
        Assert.AreEqual("corrupt-test-data", await File.ReadAllTextAsync(payload, TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task InterruptedEditCanRecoverReplacementFromDraftList()
    {
        using var folder = new DurableTestFolder(); Guid replacement = Guid.NewGuid();
        await using (var host = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root))
        {
            using var browser = host.Browser(); await Login(browser); using var saved = await SaveDraft(browser, await Draft(browser, text: "修改过程中重启也保留")); var id = DraftId(await Follow(browser, saved));
            var store = host.App.Services.GetRequiredService<WebMessageDrafts>(); var entry = store.Get(id, "alice"); await entry.Gate.WaitAsync();
            try { entry.Draft = entry.Draft with { Superseded = true, ReplacementId = replacement }; store.Save(entry); } finally { entry.Gate.Release(); }
        }
        await using var restarted = await WorkspaceTestHost.StartAsync(draftRoot: folder.Root); using var after = restarted.Browser(); await Login(after);
        var restored = WebUtility.HtmlDecode(await Html(after, "/messages/compose")); Assert.AreEqual(replacement, DraftId(restored)); Assert.Contains("修改过程中重启也保留", restored);
    }
}
