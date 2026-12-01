using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using eShop.WebApp.Services.Commerce;

namespace eShop.WebApp.UnitTests;

public sealed partial class CommerceBackend
{
    public long AttachmentLimit { get; set; } = 1048576;
    public int MessageReadDelayMs { get; set; }
    public bool LoseNextMessageResponse { get; set; }
    public bool LoseNextReplyResponse { get; set; }
    public bool CrashAfterNextMessageCommit { get; set; }
    public List<(string Owner, WebSendMessage Request)> MessageSends { get; } = [];
    public List<(string Owner, Guid Parent, WebReplyMessage Request)> MessageReplies { get; } = [];
    private readonly Dictionary<(string, Guid), string> sentBatches = [];
    private readonly Dictionary<(string, Guid), WebPrivateMessage[]> conversations = [];
    private readonly Dictionary<(string, Guid), WebMessageFile> messageFiles = [];
    public WebPrivateMessage[] Thread(string owner, Guid thread) => conversations.TryGetValue((owner, thread), out var list) ? list : Inbox(owner).Where(m => m.ThreadId == thread).ToArray();
    public void GroupNotice(string owner) => inboxes[owner] = Inbox(owner).Select(m => m with { IsGroupBuying = true }).ToArray();
    public void SeedUnread(string owner,int count)=>inboxes[owner]=Enumerable.Range(0,count).Select(_=>new WebPrivateMessage(Guid.NewGuid(),Guid.NewGuid(),"未读测试","正文","测试发送人",false,true,DateTime.UtcNow)).ToArray();
    public void SeedInbox(string owner, params WebPrivateMessage[] rows) => inboxes[owner] = rows;
    private async Task<HttpResponseMessage> RespondMessagesAsync(string owner, string path, HttpRequestMessage request)
    {
        if (MessageReadDelayMs > 0 && path is "/api/messages/settings" or "/api/messages/contacts") await Task.Delay(MessageReadDelayMs);
        if (path == "/api/messages/settings") return Json(new WebMessageSettings(AttachmentLimit));
        if (path == "/api/messages/unread-count") return Json(new WebUnreadMessages(Inbox(owner).Count(m=>m.IsIncoming&&!m.IsRead)));
        if (path == "/api/messages/contacts") return Json(new WebMessageContacts(false, [], ["bob", "support"]));
        if (path == "/api/messages")
        {
            if (request.Method == HttpMethod.Get) return Json(Inbox(owner));
            var value = (await request.Content!.ReadFromJsonAsync<WebSendMessage>())!; MessageSends.Add((owner, value));
            if (value.RecipientUserName.Contains("missing", StringComparison.Ordinal)) return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { detail = "收件人不存在，尚未发送给任何人。" }) };
            var hash = JsonSerializer.Serialize(value);
            if (sentBatches.TryGetValue((owner, value.Id), out var existing)) return existing == hash ? Json(true) : Error("发送请求已使用");
            sentBatches[(owner, value.Id)] = hash;
            var metadata = value.Attachments.Select(f => new WebMessageAttachment(Guid.NewGuid(), f.FileName, f.Content.LongLength)).ToArray();
            var outgoing = new WebPrivateMessage(value.Id, value.Id, value.Subject, value.Text, owner, false, false, DateTime.UtcNow) { Attachments = metadata };
            conversations[(owner, value.Id)] = [outgoing];
            foreach (var recipient in value.ContactId==TestContactId?new[]{"bob"}:value.RecipientUserName.Split(','))
            {
                var incoming = outgoing with { IsIncoming = true };
                conversations[(recipient, value.Id)] = [incoming];
                inboxes[recipient] = Inbox(recipient).Append(incoming).ToArray();
                for (var i = 0; i < metadata.Length; i++) messageFiles[(recipient, metadata[i].Id)] = value.Attachments[i];
            }
            for (var i = 0; i < metadata.Length; i++) messageFiles[(owner, metadata[i].Id)] = value.Attachments[i];
            if (CrashAfterNextMessageCommit) { CrashAfterNextMessageCommit = false; throw new InvalidOperationException("synthetic process crash after remote commit"); }
            if (LoseNextMessageResponse) { LoseNextMessageResponse = false; throw new HttpRequestException("synthetic lost send receipt"); }
            return Json(true);
        }
        if (path.StartsWith("/api/messages/attachments/", StringComparison.Ordinal))
            return Guid.TryParse(path.Split('/').Last(), out var file) && messageFiles.TryGetValue((owner, file), out var value) ? Json(value) : new(HttpStatusCode.NotFound);
        if (path.EndsWith("/replies", StringComparison.Ordinal))
        {
            var parent = Guid.Parse(path.Split('/')[3]); var value = (await request.Content!.ReadFromJsonAsync<WebReplyMessage>())!;
            MessageReplies.Add((owner, parent, value));
            var row = Inbox(owner).Concat(conversations.Where(k => k.Key.Item1 == owner).SelectMany(k => k.Value)).FirstOrDefault(m => m.Id == parent && m.CanReply);
            if (row is null) return new(HttpStatusCode.NotFound);
            var hash = JsonSerializer.Serialize(new { parent, value });
            if (sentBatches.TryGetValue((owner, value.Id), out var old)) return old == hash ? Json(true) : Error("回复请求已使用");
            sentBatches[(owner, value.Id)] = hash;
            conversations[(owner, row.ThreadId)] = Thread(owner, row.ThreadId).Append(new WebPrivateMessage(value.Id, row.ThreadId, "回复：" + row.Subject, value.Text, owner, false, false, DateTime.UtcNow)).ToArray();
            if (LoseNextReplyResponse) { LoseNextReplyResponse = false; throw new HttpRequestException("synthetic lost reply receipt"); }
            return Json(true);
        }
        if (path.StartsWith("/api/messages/threads/", StringComparison.Ordinal))
        {
            var id = Guid.Parse(path.Split('/')[4]); var rows = Thread(owner, id);
            if (rows.Length == 0) return new(HttpStatusCode.NotFound);
            if (request.Method == HttpMethod.Put)
            {
                conversations[(owner, id)] = rows.Select(m => m with { IsRead = true }).ToArray();
                inboxes[owner] = Inbox(owner).Select(m => m.ThreadId == id ? m with { IsRead = true } : m).ToArray();
                return Json(new WebUnreadMessages(Inbox(owner).Count(m => !m.IsRead)));
            }
            return Json(rows);
        }
        return new(HttpStatusCode.NotFound);
    }
}
