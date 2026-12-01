namespace eShop.ClientApp.Models.Shops;

public sealed record PlatformMessage(Guid Id, Guid ThreadId, Guid? ReplyToMessageId, string Subject, string Text,
    string FromName, bool IsRead, bool IsIncoming, DateTime CreatedOnUtc)
{
    public Guid? ContactId {get;init;}
    public bool IsSystem {get;init;}
    public Guid? ApplicationId {get;init;}
    public bool IsGroupBuying {get;init;}
    public string ThreadActionText => IsGroupBuying ? "查看集采通知" : "查看 / 回复";
    public List<MessageAttachmentInfo> Attachments {get;init;}=[];
    public string ReadText => IsIncoming?(IsRead ? "已读" : "未读"):(IsRead?"对方已读":"对方未读");
    public string TimeText => DateTime.SpecifyKind(CreatedOnUtc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
public sealed record UnreadMessageCount(int Count);
public sealed record ClearMessageInbox(Guid[] Ids,bool ReadOnly=false);
public sealed record ReplyPlatformMessage(Guid Id, string Text);
public sealed record SendPlatformMessage(Guid Id, string RecipientUserName, string Subject, string Text, MessageAttachmentFile[] Attachments=null,Guid? ApplicationId=null,int? ShopId=null,string ExpectedSenderSubject=null,Guid? ContactId=null);
public sealed record ReviewMessageContext(Guid ApplicationId,string ShopName,string ApplicantName,string ReviewText,Guid? SentMessageId=null,string[] IssueBlocks=null);
public sealed record MessageAttachmentFile(string FileName,byte[] Content)
{ public string DisplayName=>$"{FileName}（{Content.LongLength/1024d:0.#} KB）"; }
public sealed record MessageAttachmentInfo(Guid Id,string FileName,long Size)
{ public string DisplayName=>$"{FileName}（{Size/1024d:0.#} KB）"; }
public sealed record MessageSettings(long MaxAttachmentBytes);
public sealed record MessageContacts(bool CanSeePlatformUsers,string[] PlatformUsers,string[] SupportUsers);
