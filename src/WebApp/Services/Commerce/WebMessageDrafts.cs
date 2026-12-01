using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

namespace eShop.WebApp.Services.Commerce;

public sealed record WebMessageFile(string FileName, byte[] Content);
public sealed record WebMessageSettings(long MaxAttachmentBytes);
public sealed record WebMessageContacts(bool CanSeePlatformUsers, string[] PlatformUsers, string[] SupportUsers);
public sealed record WebUnreadMessages(int Count);
public sealed record WebSendMessage(Guid Id, string RecipientUserName, string Subject, string Text, WebMessageFile[] Attachments,int? ShopId=null,string? ExpectedSenderSubject=null,Guid? DistrictId=null,Guid? ExpectedRecipientPerson=null,Guid? ContactId=null);
public sealed record WebMessageCardContact(string DisplayName,Guid PersonId,int? ShopId,Guid? DistrictId);
public sealed record WebReplyMessage(Guid Id, string Text);
public sealed record WebMessageDraft(Guid Id, string Owner, Guid? Thread, Guid? Parent, string Recipient = "", string Title = "", string Text = "",
    WebMessageFile[]? Files = null, bool Ready = false, bool Sent = false, bool Uncertain = false, string? Error = null, int Version = 0, bool Superseded = false)
{
    [JsonIgnore]
    public WebMessageFile[] Attachments => Files ?? [];
    public DateTimeOffset UpdatedOnUtc { get; init; } = DateTimeOffset.UtcNow;
    public Guid? ReplacementId { get; init; }
    public Guid? LastEditor { get; init; }
    public long LastEditSequence { get; init; }
    public int? ContactShopId {get;init;}
    public Guid? ContactDistrictId {get;init;}
    public Guid? ContactPersonId {get;init;}
    public Guid? ContactId {get;init;}
    [JsonIgnore]public bool HasBoundRecipient=>IsCardContact||ContactId.HasValue;
    [JsonIgnore]public bool IsCardContact=>ContactShopId.HasValue||ContactDistrictId.HasValue;
}

public sealed record WebDraftSummary(Guid Id, Guid? Thread, Guid? Parent, string Recipient, string Title,
    DateTimeOffset UpdatedOnUtc, bool Ready, bool Sent, bool Uncertain, bool Superseded, int Version, int FileCount, long DataWriteTicks, Guid? ReplacementId = null);

// Encrypted, atomic files are authoritative. The bounded cache only reuses locks/objects.
// Subject-derived paths and per-subject protectors keep accounts separate, including after renaming.
public sealed class WebMessageDrafts : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 128 * 1024 * 1024 });
    private readonly string root;
    private readonly IDataProtectionProvider protection;
    public WebMessageDrafts(IConfiguration configuration)
    {
        root = Path.GetFullPath(configuration["WebMessages:DraftStoragePath"] ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "eShop", "WebApp", "MessageDrafts"));
        var keys = Directory.CreateDirectory(Path.Combine(root, "keys"));
        protection = DataProtectionProvider.Create(keys, builder =>
        {
            builder.SetApplicationName("eShop.WebApp.PersistentMessageDrafts.v1");
            if (OperatingSystem.IsWindows()) builder.ProtectKeysWithDpapi();
        });
    }
    public sealed class Entry
    {
        public DraftGate Gate { get; }
        public WebMessageDraft Draft { get; set; }
        internal Entry(WebMessageDrafts store, WebMessageDraft draft)
        { Draft = draft; Gate = new(store, this); }
    }
    // OS file sharing also serializes different WebApp processes using the same storage path.
    public sealed class DraftGate(WebMessageDrafts store, Entry entry)
    {
        private readonly SemaphoreSlim gate = new(1);
        private FileStream? lease;
        public async Task WaitAsync()
        {
            await gate.WaitAsync();
            try
            {
                var until = DateTimeOffset.UtcNow.AddSeconds(30);
                while (true)
                {
                    try { lease = new FileStream(store.PathFor(entry.Draft.Owner, entry.Draft.Id) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); break; }
                    catch (IOException) when (DateTimeOffset.UtcNow < until) { await Task.Delay(30); }
                }
                entry.Draft = store.Read(entry.Draft.Owner, entry.Draft.Id);
            }
            catch { lease?.Dispose(); lease = null; gate.Release(); throw; }
        }
        public void Release() { lease?.Dispose(); lease = null; gate.Release(); }
    }
    private static string Key(string owner) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(owner)));
    private string Folder(string owner) => Path.Combine(root, Key(owner));
    private string PathFor(string owner, Guid id) => Path.Combine(Folder(owner), id.ToString("N") + ".draft");
    private IDataProtector Protector(string owner, Guid id, string kind) => protection.CreateProtector("draft.v1", Key(owner), id.ToString("N"), kind);
    public Entry Create(string owner, Guid? thread = null, Guid? parent = null, string recipient = "", string title = "")
    {
        return Create(new WebMessageDraft(Guid.NewGuid(), owner, thread, parent, recipient, title));
    }
    public Entry Create(WebMessageDraft draft) { var entry = new Entry(this, draft); Save(entry); return entry; }
    public Entry Get(Guid id, string owner)
    {
        var key = (Key(owner), id);
        if (!cache.TryGetValue<Entry>(key, out var entry) || entry is null)
        { entry = new Entry(this, Read(owner, id)); Cache(entry); }
        return entry;
    }
    private WebMessageDraft Read(string owner, Guid id)
    {
        var path = PathFor(owner, id);
        if (!File.Exists(path)) throw new WebWorkspaceException(HttpStatusCode.NotFound, "当前账号没有这份草稿，请从草稿箱重新打开。");
        try
        {
            var draft = JsonSerializer.Deserialize<WebMessageDraft>(Protector(owner, id, "payload").Unprotect(ReadBytes(path)));
            if (draft is null || draft.Owner != owner || draft.Id != id) throw new JsonException();
            return draft;
        }
        catch (Exception error) when (error is CryptographicException or JsonException)
        { throw new WebWorkspaceException(HttpStatusCode.Conflict, "草稿无法解密或内容损坏，原文件已保留，请检查草稿存储和密钥。"); }
    }
    private static byte[] ReadBytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 32 * 1024 * 1024) throw new JsonException();
        using var buffer = new MemoryStream(); stream.CopyTo(buffer); return buffer.ToArray();
    }
    public void Save(Entry entry)
    {
        entry.Draft = entry.Draft with { UpdatedOnUtc = DateTimeOffset.UtcNow };
        var draft = entry.Draft;
        Directory.CreateDirectory(Folder(draft.Owner));
        var path = PathFor(draft.Owner, draft.Id);
        AtomicWrite(path, Protector(draft.Owner, draft.Id, "payload").Protect(JsonSerializer.SerializeToUtf8Bytes(draft)));
        WriteSummary(draft);
        Cache(entry);
    }
    private void Cache(Entry entry)
    {
        var size = 4096L + entry.Draft.Text.Length * 2L + entry.Draft.Recipient.Length * 2L + entry.Draft.Attachments.Sum(f => f.Content.LongLength + f.FileName.Length * 2L + 256);
        cache.Set((Key(entry.Draft.Owner), entry.Draft.Id), entry, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(10), Size = size });
    }
    private WebDraftSummary WriteSummary(WebMessageDraft draft)
    {
        var path = PathFor(draft.Owner, draft.Id);
        var summary = new WebDraftSummary(draft.Id, draft.Thread, draft.Parent, draft.Recipient, draft.Title, draft.UpdatedOnUtc,
            draft.Ready, draft.Sent, draft.Uncertain, draft.Superseded, draft.Version, draft.Attachments.Length, File.GetLastWriteTimeUtc(path).Ticks, draft.ReplacementId);
        AtomicWrite(path + ".info", Protector(draft.Owner, draft.Id, "summary").Protect(JsonSerializer.SerializeToUtf8Bytes(summary)));
        return summary;
    }
    public bool Exists(string owner, Guid id) => File.Exists(PathFor(owner, id));
    public async Task<WebDraftSummary[]> ListAsync(string owner)
    {
        if (!Directory.Exists(Folder(owner))) return [];
        var rows = new List<WebDraftSummary>();
        foreach (var path in Directory.EnumerateFiles(Folder(owner), "*.draft"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) continue;
            WebDraftSummary? summary = null;
            try
            {
                if (File.Exists(path + ".info")) summary = JsonSerializer.Deserialize<WebDraftSummary>(Protector(owner, id, "summary").Unprotect(ReadBytes(path + ".info")));
            }
            catch (Exception error) when (error is CryptographicException or JsonException or IOException) { }
            // Recover the lightweight index after a crash between the payload and summary writes.
            if (summary is null || summary.Id != id || summary.DataWriteTicks != File.GetLastWriteTimeUtc(path).Ticks)
            {
                var entry = Get(id, owner); await entry.Gate.WaitAsync();
                try { summary = WriteSummary(entry.Draft); } finally { entry.Gate.Release(); }
            }
            if (!summary.Sent && (!summary.Superseded || summary.ReplacementId.HasValue && !Exists(owner, summary.ReplacementId.Value))) rows.Add(summary);
        }
        return rows.OrderByDescending(d => d.UpdatedOnUtc).ToArray();
    }
    private static void AtomicWrite(string path, byte[] bytes)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new WebWorkspaceException(HttpStatusCode.ServiceUnavailable, "草稿保存失败，请保留当前页面并稍后重试。"); }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } }
    }
    public void Dispose() { cache.Dispose(); (protection as IDisposable)?.Dispose(); }
}
