using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services.Shops;

public sealed class LocalMailbox
{
    public string Subject {get;set;}="";
    public List<PlatformMessage> Inbox {get;set;}=[];
    public List<LocalSentLetter> Sent {get;set;}=[];
    public SendPlatformMessage Draft {get;set;}
    public Dictionary<Guid,SendPlatformMessage> ContactLetterDrafts {get;set;}=[];
    public HashSet<Guid> PendingLetterIds {get;set;}=[];
    public Dictionary<Guid,SendPlatformMessage> ReviewDrafts {get;set;}=[];
    public Dictionary<Guid,string[]> ReviewDraftSources {get;set;}=[];
    public Dictionary<Guid,List<PlatformMessage>> Threads {get;set;}=[];
    public HashSet<Guid> DeletedIds {get;set;}=[];
    public HashSet<Guid> PendingDeletedIds {get;set;}=[];
    public HashSet<Guid> PendingReadThreads {get;set;}=[];
}
public sealed record LocalSentLetter(Guid Id,string Recipients,string Subject,string Text,DateTime SentOnUtc,List<MessageAttachmentInfo> Attachments,Guid? ApplicationId=null)
{public string Summary=>$"{Subject} → {Recipients}（{SentOnUtc.ToLocalTime():yyyy-MM-dd HH:mm}）";}

public interface ILocalMessageStore
{
    Task<LocalMailbox> LoadAsync(string subject,string userName);
    Task SaveAsync(string subject,string userName,LocalMailbox mailbox);
    Task SaveFileAsync(string subject,string userName,Guid id,MessageAttachmentFile file);
    Task<MessageAttachmentFile> LoadFileAsync(string subject,string userName,MessageAttachmentInfo file);
    Task RemoveFileAsync(string subject,string userName,Guid id);
    Task<string> PrepareOpenFileAsync(string subject,string userName,MessageAttachmentInfo info,MessageAttachmentFile file);
}

public sealed class LocalMessageStore(string root, bool isTemporary = false) : ILocalMessageStore
{
    public bool IsTemporary { get; } = isTemporary;

    public Task RemoveFileAsync(string subject,string userName,Guid id)
    {
        var folder=Path.Combine(Folder(subject,userName),"attachments");var path=Path.Combine(folder,id.ToString("N"));
        if(File.Exists(path))File.Delete(path);
        if(Directory.Exists(folder))foreach(var opened in Directory.EnumerateFiles(folder,id.ToString("N")+".*"))File.Delete(opened);
        return Task.CompletedTask;
    }
    public async Task<string> PrepareOpenFileAsync(string subject,string userName,MessageAttachmentInfo info,MessageAttachmentFile file)
    {
        var folder=Path.Combine(Folder(subject,userName),"attachments");Directory.CreateDirectory(folder);
        var extension=Path.GetExtension(Path.GetFileName(file.FileName));
        var path=Path.Combine(folder,info.Id.ToString("N")+extension);await File.WriteAllBytesAsync(path,file.Content);return path;
    }
    private readonly SemaphoreSlim _gate=new(1,1);
    private static string Key(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private string Folder(string subject,string name)
    {
        if(string.IsNullOrWhiteSpace(subject))throw new InvalidOperationException("请先登录后保存私信。");
        var readable=new string((name??subject).Take(60).Select(c=>char.IsLetterOrDigit(c)||c is '-' or '_'?c:'_').ToArray());
        return Path.Combine(root,readable+"-"+Key((name??subject).ToUpperInvariant())[..12],Key(subject));
    }
    public async Task<LocalMailbox> LoadAsync(string subject,string userName)
    {
        await _gate.WaitAsync();
        try
        {
            var folder=Folder(subject,userName);var path=Path.Combine(folder,"mailbox.json");
            // A username change must keep the same account's local mail, without loading another subject's data.
            if(Directory.Exists(root))
            {
                var previous=Directory.EnumerateDirectories(root).Select(x=>Path.Combine(x,Key(subject),"mailbox.json"))
                    .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if(previous is not null&&!string.Equals(Path.GetFullPath(previous),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(folder);File.Copy(previous,path,true);
                    var oldFiles=Path.Combine(Path.GetDirectoryName(previous)!,"attachments");
                    if(Directory.Exists(oldFiles))foreach(var file in Directory.EnumerateFiles(oldFiles))
                    {Directory.CreateDirectory(Path.Combine(folder,"attachments"));File.Copy(file,Path.Combine(folder,"attachments",Path.GetFileName(file)),true);}
                }
            }
            if(!File.Exists(path))return new(){Subject=subject};
            var state=JsonSerializer.Deserialize(await File.ReadAllBytesAsync(path),EShopJsonSerializerContext.Default.LocalMailbox);
            return state?.Subject==subject?state:new(){Subject=subject};
        }
        finally{_gate.Release();}
    }
    public async Task SaveAsync(string subject,string userName,LocalMailbox mailbox)
    {
        if(mailbox.Subject!=subject)throw new InvalidOperationException("不能跨账号保存私信。");
        await _gate.WaitAsync();
        string? path = null;
        try
        {
            var folder=Folder(subject,userName);
            path=Path.Combine(folder,"mailbox.json");
            Directory.CreateDirectory(folder);
            var temporary=path+".tmp";
            await File.WriteAllBytesAsync(temporary,JsonSerializer.SerializeToUtf8Bytes(mailbox,EShopJsonSerializerContext.Default.LocalMailbox));
            File.Move(temporary,path,true);
        }
        catch (Exception error)
        {
            B3RuntimeDiagnostics.RecordSaveFailure(path, error);
            throw;
        }
        finally{_gate.Release();}
    }
    public async Task SaveFileAsync(string subject,string userName,Guid id,MessageAttachmentFile file)
    {
        var folder=Path.Combine(Folder(subject,userName),"attachments");Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder,id.ToString("N")),file.Content);
    }
    public async Task<MessageAttachmentFile> LoadFileAsync(string subject,string userName,MessageAttachmentInfo file)
    {
        var path=Path.Combine(Folder(subject,userName),"attachments",file.Id.ToString("N"));
        return File.Exists(path)?new(file.FileName,await File.ReadAllBytesAsync(path)):null;
    }
}

// Used by view-model tests and previews where platform app-data storage is unavailable.
public sealed class MemoryLocalMessageStore : ILocalMessageStore
{
    public Task<string> PrepareOpenFileAsync(string subject,string name,MessageAttachmentInfo info,MessageAttachmentFile file)=>throw new NotSupportedException();
    public Task RemoveFileAsync(string subject,string name,Guid id){_files.Remove((subject,id));return Task.CompletedTask;}
    private readonly Dictionary<string,LocalMailbox> _mailboxes=[];
    private readonly Dictionary<(string,Guid),MessageAttachmentFile> _files=[];
    public Task<LocalMailbox> LoadAsync(string subject,string name)=>Task.FromResult(_mailboxes.GetValueOrDefault(subject)??new LocalMailbox{Subject=subject});
    public Task SaveAsync(string subject,string name,LocalMailbox mailbox)
    {
        B3RuntimeDiagnostics.RecordMemorySave();
        _mailboxes[subject]=mailbox;
        return Task.CompletedTask;
    }
    public Task SaveFileAsync(string subject,string name,Guid id,MessageAttachmentFile file){_files[(subject,id)]=file;return Task.CompletedTask;}
    public Task<MessageAttachmentFile> LoadFileAsync(string subject,string name,MessageAttachmentInfo file)=>Task.FromResult(_files.GetValueOrDefault((subject,file.Id)));
}
