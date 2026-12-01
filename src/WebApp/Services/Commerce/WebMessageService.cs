using System.Net;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.Services.Commerce;

public sealed class WebMessageService(WebStoreContext context, WebStoreClient client, WebStoreForms forms, WebMessageDrafts drafts)
{
    public string Token(WebMessageDraft draft) => forms.Protect(new(draft.Owner, 0, "私信"), "message-draft", draft.Version, order: draft.Id);
    public WebMessageDrafts.Entry Entry(string? token)
    {
        var scope = context.Account(); var intent = forms.Read(token, scope, "message-draft");
        var entry = drafts.Get(intent.OrderId, scope.Subject);
        if (entry.Draft.Superseded) throw new WebWorkspaceException(HttpStatusCode.Conflict, "此草稿已被修改，请使用修改后的页面。");
        return entry;
    }
    public async Task<WebMessageDraft> LoadAsync(string token)
    {
        var entry = Entry(token); await entry.Gate.WaitAsync();
        try { CheckCurrent(entry); return entry.Draft; } finally { entry.Gate.Release(); }
    }
    public Task<WebDraftSummary[]> ListAsync() => drafts.ListAsync(context.Account().Subject);
    public async Task<WebMessageDraft> LoadByIdAsync(Guid id)
    {
        var entry = drafts.Get(id, context.Account().Subject); await entry.Gate.WaitAsync();
        Guid? replacement;
        try
        {
            replacement = entry.Draft.Superseded ? entry.Draft.ReplacementId : null;
            if (replacement is null) { CheckCurrent(entry); return entry.Draft; }
            // Finish an edit interrupted between invalidating the old draft and publishing its replacement.
            if (!drafts.Exists(entry.Draft.Owner, replacement.Value)) drafts.Create(Replacement(entry.Draft, replacement.Value));
        }
        finally { entry.Gate.Release(); }
        return await LoadByIdAsync(replacement.Value);
    }
    private static WebMessageDraft Replacement(WebMessageDraft draft, Guid id) => draft with
    { Id = id, Ready = false, Sent = false, Uncertain = false, Superseded = false, ReplacementId = null, Error = null, Version = 0 };
    public async Task<WebMessageDraft> CreateAsync(Guid? thread, Guid? parent, bool startNew = false)
    {
        var owner = context.Account().Subject;
        if (!startNew)
        {
            foreach(var saved in (await drafts.ListAsync(owner)).Where(d => d.Thread == thread && d.Parent == parent))
            {
                var restored = await LoadByIdAsync(saved.Id);
                if (!restored.Sent && !restored.Superseded && !restored.HasBoundRecipient) return restored;
            }
        }
        if (thread.HasValue && parent.HasValue)
        {
            var original = await ReplyTargetAsync(thread.Value, parent.Value);
            return drafts.Create(owner, thread, parent, original.FromName, "回复：" + original.Subject).Draft;
        }
        return drafts.Create(owner).Draft;
    }
    public async Task<WebMessageDraft> CreateCardContactAsync(int? shop,Guid? district)
    {
        var owner=context.Account().Subject;
        var contact=await client.MessageCardContactAsync(shop,district);
        foreach(var summary in (await drafts.ListAsync(owner)).Where(d=>d.Parent is null&&d.Recipient==contact.DisplayName))
        {
            var saved=await LoadByIdAsync(summary.Id);
            if(!saved.Sent&&!saved.Superseded&&saved.ContactShopId==shop&&saved.ContactDistrictId==district&&saved.ContactPersonId==contact.PersonId)return saved;
        }
        return drafts.Create(new WebMessageDraft(Guid.NewGuid(),owner,null,null,contact.DisplayName,"留言咨询")
            {ContactShopId=shop,ContactDistrictId=district,ContactPersonId=contact.PersonId}).Draft;
    }

    public async Task<WebMessageDraft> CreateContactMessageAsync(Guid contactId)
    {
        var owner = context.Account().Subject;
        var contact = await client.AcceptedContactAsync(contactId);
        foreach(var summary in await drafts.ListAsync(owner))
        {
            var saved=await LoadByIdAsync(summary.Id);
            if(saved.ContactId==contactId&&!saved.Sent&&!saved.Superseded)return saved;
        }
        return drafts.Create(new WebMessageDraft(Guid.NewGuid(),owner,null,null,contact.Name){ContactId=contactId}).Draft;
    }
    private async Task<WebPrivateMessage> ReplyTargetAsync(Guid thread, Guid parent) =>
        (await client.MessagesAsync(thread)).FirstOrDefault(m => m.Id == parent && m.CanReply)
        ?? throw new WebWorkspaceException(HttpStatusCode.Conflict, "消息不存在、不是收件记录或属于集采通知，不能回复。");

    public Task PrepareAsync(string token, string? recipient, string? title, string? text, IFormFileCollection files) =>
        UpdateAsync(token, recipient, title, text, files, prepare: true);
    public Task SaveAsync(string token, string? recipient, string? title, string? text, IFormFileCollection files, Guid? editor = null, long sequence = 0) =>
        UpdateAsync(token, recipient, title, text, files, prepare: false, editor, sequence);
    public Task RemoveAttachmentAsync(string token,int index,string? recipient,string? title,string? text)=>
        UpdateAsync(token,recipient,title,text,new FormFileCollection(),false,removeAttachment:index);
    private async Task UpdateAsync(string token, string? recipient, string? title, string? text, IFormFileCollection files, bool prepare, Guid? editor = null, long sequence = 0,int? removeAttachment=null)
    {
        var entry = Entry(token); await entry.Gate.WaitAsync();
        try
        {
            CheckCurrent(entry);
            var scope = context.Account(); var intent = forms.Read(token, scope, "message-draft");
            if (entry.Draft.Ready)
            {
                if (!prepare) throw Invalid("本次内容已进入确认或发送阶段，请先返回修改。");
                return;
            }
            if (intent.Revision != entry.Draft.Version && !(removeAttachment is null && !prepare && editor.HasValue && entry.Draft.LastEditor == editor && sequence > entry.Draft.LastEditSequence))
                throw new WebWorkspaceException(HttpStatusCode.Conflict, "草稿已进入确认或已被其他页面修改，请核对当前草稿。");
            if(removeAttachment is {} removeIndex&&(removeIndex<0||removeIndex>=entry.Draft.Attachments.Length))throw Invalid("附件列表已改变，请刷新后重新选择。");
            var draft = entry.Draft with { Recipient = entry.Draft.Parent.HasValue || entry.Draft.HasBoundRecipient ? entry.Draft.Recipient : recipient?.Trim() ?? "",
                Title = entry.Draft.Parent.HasValue ? entry.Draft.Title : title?.Trim() ?? "", Text = text ?? "", Error = null };
            entry.Draft = draft;
            try
            {
                if (draft.Text.Length > 4000 || prepare && string.IsNullOrWhiteSpace(draft.Text)) throw Invalid("请填写 1 至 4000 字的内容。");
                if (draft.Title.Length > 500 || draft.Recipient.Length > 16000) throw Invalid("标题最多 500 字，收件人列表过长请分批填写。");
                if (draft.Parent is { } parent && draft.Thread is { } thread)
                {
                    if (prepare) await ReplyTargetAsync(thread, parent);
                    if (files.Any(f => f.Length > 0)) throw Invalid("回复只支持文字；需要附件时请另写私信。");
                    draft = draft with { Files = [] };
                }
                else
                {
                    if(prepare&&draft.IsCardContact)
                    {
                        var contact=await client.MessageCardContactAsync(draft.ContactShopId,draft.ContactDistrictId);
                        if(contact.PersonId!=draft.ContactPersonId)throw new WebWorkspaceException(HttpStatusCode.Conflict,"店主或团长已变更，请重新打开卡片并核对收件方。");
                    }
                    var recipients = draft.Recipient.Split(['，', ',', '/', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    if (prepare && !draft.HasBoundRecipient && (recipients.Length == 0 || recipients.Any(r => r.Length > 256))) throw Invalid("请填写收件人用户名，每个用户名最多 256 字，可用逗号、斜杠或竖线分隔。");
                    if(prepare&&draft.ContactId is {} contactId)await client.AcceptedContactAsync(contactId);
                    if (prepare && draft.Title.Length == 0) throw Invalid("请填写 1 至 500 字的标题。");
                    // Browsers submit an empty file input even when no file was chosen.
                    var selected = files.Where(f => f.FileName.Length > 0).ToArray();
                    var limit = prepare || selected.Length > 0 ? (await client.MessageSettingsAsync()).MaxAttachmentBytes : 20 * 1024 * 1024L;
                    if (limit is < 1048576 or > 20971520) throw Invalid("暂时无法核验附件上限，请重新加载。");
                    var total = selected.Sum(f => f.Length);
                    if (total > limit) throw Invalid($"本封私信附件总大小不能超过 {limit / 1048576d:0.##} MB。");
                    var attachments = new List<WebMessageFile>();
                    foreach (var file in selected)
                    {
                        ValidateFile(file.FileName, file.Length);
                        using var bytes = new MemoryStream(); await file.CopyToAsync(bytes);
                        attachments.Add(new(file.FileName, bytes.ToArray()));
                    }
                    draft = draft with { Recipient = prepare&&!draft.HasBoundRecipient ? string.Join(",", recipients) : draft.Recipient, Files = selected.Length == 0 ? draft.Attachments : attachments.ToArray() };
                    if(removeAttachment is {} index)
                    {
                        if(index<0||index>=draft.Attachments.Length)throw Invalid("附件列表已改变，请刷新后重新选择。");
                        draft=draft with {Files=draft.Attachments.Where((_,i)=>i!=index).ToArray()};
                    }
                    if (draft.Attachments.Sum(f => f.Content.LongLength) > limit) throw Invalid("保留附件已超过当前上限，请移除后重选。");
                }
                entry.Draft = draft with { Ready = prepare, Text = prepare ? draft.Text.Trim() : draft.Text, Version = draft.Version + 1,
                    LastEditor = editor, LastEditSequence = sequence };
            }
            catch (WebWorkspaceException error) { entry.Draft = draft with { Version = draft.Version + 1, LastEditor = editor, LastEditSequence = sequence,
                Error = error.Message + (files.Any(f => f.FileName.Length > 0) ? " 本次新选附件未暂存，请重新选择附件。" : "") }; }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { entry.Draft = draft with { Version = draft.Version + 1, LastEditor = editor, LastEditSequence = sequence, Error = "暂时无法核验私信资料，文字和已暂存附件已保留，请稍后重试。" }; }
            drafts.Save(entry);
        }
        finally { entry.Gate.Release(); }
    }
    public async Task SendAsync(string token)
    {
        var entry = Entry(token); await entry.Gate.WaitAsync();
        try
        {
            CheckCurrent(entry);
            var draft = entry.Draft;
            if (!draft.Ready || forms.Read(token, context.Account(), "message-draft").Revision != draft.Version) throw Invalid("请先核对私信内容。");
            if (draft.Sent) return;
            // Persist intent BEFORE any remote request. A crash or lost receipt must restore an immutable retry.
            entry.Draft = draft with { Uncertain = true, Error = "发送处理中或回执尚未确认，请使用原请求核对／重试。" };
            drafts.Save(entry);
            try
            {
                if (draft.Parent is { } parent && draft.Thread is { } thread)
                {
                    await ReplyTargetAsync(thread, parent);
                    if (!await client.ReplyMessageAsync(parent, new(draft.Id, draft.Text))) throw new HttpRequestException("回执不明确。");
                }
                else if (!await client.SendMessageAsync(new(draft.Id, draft.HasBoundRecipient?"":draft.Recipient, draft.Title, draft.Text, draft.Attachments,
                    draft.ContactShopId,draft.HasBoundRecipient?draft.Owner:null,draft.ContactDistrictId,draft.ContactPersonId,draft.ContactId)))
                    throw new HttpRequestException("回执不明确。");
                entry.Draft = draft with { Sent = true, Uncertain = false, Error = null };
            }
            catch (WebWorkspaceException error) { entry.Draft = draft with { Error = error.Message, Uncertain = draft.Uncertain || (int)error.Status >= 500 || error.Status == HttpStatusCode.RequestTimeout }; }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { entry.Draft = draft with { Uncertain = true, Error = "发送结果尚未确认。请保持本页内容不变后重试，将沿用同一请求编号；也可先核对会话或联系收件人。" }; }
            drafts.Save(entry);
        }
        finally { entry.Gate.Release(); }
    }
    public async Task<string> EditAsync(string token, bool removeFiles, string? recipient = null, string? title = null, string? text = null)
    {
        var entry = Entry(token); await entry.Gate.WaitAsync();
        try
        {
            CheckCurrent(entry);
            if (entry.Draft.Sent || entry.Draft.Uncertain) throw Invalid("发送结果已确认或尚不明确，不能改写本次请求；请先核对会话。");
            // An edited payload is a new request, just as in MAUI.
            var nextId = Guid.NewGuid();
            entry.Draft = entry.Draft with { Superseded = true, ReplacementId = nextId, Files = removeFiles ? [] : entry.Draft.Attachments,
                Recipient = entry.Draft.HasBoundRecipient?entry.Draft.Recipient:recipient ?? entry.Draft.Recipient, Title = title ?? entry.Draft.Title, Text = text ?? entry.Draft.Text };
            drafts.Save(entry);
            var next = drafts.Create(Replacement(entry.Draft, nextId));
            return Token(next.Draft);
        }
        finally { entry.Gate.Release(); }
    }
    public static void ValidateFile(string name, long length)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(char.IsControl) || name.IndexOfAny(['/', '\\', ':']) >= 0 || length <= 0)
            throw Invalid("附件文件名无效或文件为空。");
    }
    private static WebWorkspaceException Invalid(string message) => new(HttpStatusCode.BadRequest, message);
    private static void CheckCurrent(WebMessageDrafts.Entry entry)
    {
        if (entry.Draft.Superseded) throw Invalid("此草稿已被修改，请使用修改后的页面。");
    }
}
