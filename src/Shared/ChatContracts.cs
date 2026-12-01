#nullable enable
namespace eShop.Chat;

public sealed record ChatConversation(Guid Id,int ShopId,string ShopName,string CustomerName,bool IsCustomer,long Revision,int Unread,string Preview,DateTime UpdatedOnUtc);
public sealed record ChatAttachment(Guid Id,string FileName,long Size);
public sealed record ChatMessage(Guid Id,long Sequence,string Text,bool IsIncoming,bool IsRead,string FromName,DateTime CreatedOnUtc,ChatAttachment[] Attachments,int? ProductId=null,string? ProductName=null);
public sealed record ChatSnapshot(ChatConversation Conversation,ChatMessage[] Messages,ChatAddressCandidate[] Addresses,bool HasMore);
public sealed record ChatUpload(string FileName,byte[] Content);
public sealed record ChatSend(Guid Id,string Text,ChatUpload[]? Files=null,int? ProductId=null);
public sealed record ContactCode(string Code,string Name,DateTime ExpiresOnUtc)
{
    public string? InviteUrl { get; init; }
}
public sealed record ContactInvitePreview(string Name,DateTime ExpiresOnUtc);

public static class ContactInvitations
{
    public static bool TryCode(string? input,out string code)
    {
        code="";input=input?.Trim();if(string.IsNullOrEmpty(input)||input.Length>2048)return false;
        string? id=null;
        if(input.StartsWith("jsh-contact:",StringComparison.OrdinalIgnoreCase))id=input[12..];
        else if(Uri.TryCreate(input,UriKind.Absolute,out var uri)&&uri.Scheme is "https" or "http"&&
            (uri.Scheme=="https"||uri.IsLoopback)&&uri.UserInfo.Length==0&&uri.Query.Length==0&&uri.Fragment.Length==0)
        {
            // Extract a capability only. Never fetch or navigate to a scanned host.
            var parts=uri.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length>0&&parts[0]=="platform-admin-api")parts=parts[1..];
            if(parts.Length==3&&parts[0]=="invite"&&parts[1]=="contact")id=parts[2];
            if(parts.Length==5&&parts[0]=="api"&&parts[1]=="public"&&parts[2]=="contact-invites"&&parts[4]=="page")id=parts[3];
        }
        if(!Guid.TryParseExact(id,"D",out var value)||value==Guid.Empty)return false;
        code="jsh-contact:"+value.ToString("D");return true;
    }
    public static Guid Id(string code)=>TryCode(code,out var normalized)?Guid.Parse(normalized[12..]):throw new ArgumentException("请使用有效的平台名片码或邀请链接。");
    public static string Link(string origin,Guid id,bool apiPage=false)
    {
        if(id==Guid.Empty||!Uri.TryCreate(origin,UriKind.Absolute,out var uri)||uri.Scheme is not ("https" or "http")||
           (uri.Scheme=="http"&&!uri.IsLoopback)||uri.UserInfo.Length>0||uri.Query.Length>0||uri.Fragment.Length>0||uri.AbsolutePath!="/")
            throw new ArgumentException("平台名片分享地址必须是 HTTPS 站点地址。");
        return uri.GetLeftPart(UriPartial.Authority)+(apiPage?$"/api/public/contact-invites/{id:D}/page":$"/invite/contact/{id:D}");
    }
}
public sealed record ContactCodeInput(string Code);
public sealed record ContactShareInput(string UserName);
public sealed record ContactDecision(Guid Id,bool Accept);
public sealed record ContactEntry(Guid Id,string Name,bool Incoming,string State)
{
    public DateTime? UpdatedOnUtc { get; init; }
}
public sealed record ShopContactTarget(int ShopId,string Name,Guid OwnerPerson,ContactEntry? Contact,bool IsSelf);
public sealed record ShopContactRequest(Guid OwnerPerson);
public sealed record MessageDirectoryEntry(Guid? ContactId, Guid? ThreadId, string Name, string? Preview,
    DateTime? MessageTimeUtc, DateTime? LastSeenUtc, bool HasPresence, bool Unread);
public sealed record WitnessFile(string Name,byte[] Content);
public sealed record WitnessStart(string Digest);
public sealed record WitnessDecision(Guid Id,string Action,WitnessFile[]? Files=null);
public sealed record WitnessCase(Guid Id,string Digest,bool InitiatedByMe,string State,DateTime RequestedOnUtc,DateTime? CompletedOnUtc);
public sealed record WitnessReceipt(WitnessCase Case,WitnessFile[] Files);
public sealed record ChatExcerptLine(Guid Id, bool FromInitiator, string Text);
public sealed record ChatExcerptStart(Guid Id, string Digest, int Count);
public sealed record ChatExcerptDecision(Guid Id, ChatExcerptLine[]? Lines = null);
public sealed record ChatExcerptCase(Guid Id, string Digest, int Count, bool InitiatedByMe,
    string State, DateTime RequestedOnUtc, DateTime? ConfirmedOnUtc);
public sealed record ChatExcerptReceipt(ChatExcerptCase Case, ChatExcerptLine[] Lines);

public static class ChatExcerptWitness
{
    public const int MaxLines = 10;
    public const int MaxLength = 6000;

    public static string Digest(Guid contact, Guid request, IReadOnlyList<ChatExcerptLine> lines)
    {
        if (lines.Count is < 1 or > MaxLines || lines.Any(line => line is null || line.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(line.Text) || line.Text.Length > 2000) ||
            lines.Select(line => line.Id).Distinct().Count() != lines.Count || lines.Sum(line => line.Text.Length) > MaxLength)
            throw new ArgumentException("请选择 1 至 10 条消息，合计不超过 6000 字。");
        var utf8 = new System.Text.UTF8Encoding(false, true);
        var manifest = new System.Text.StringBuilder($"jsh-chat-excerpt-v1\n{contact:D}\n{request:D}\n");
        foreach (var line in lines)
            manifest.Append(line.Id.ToString("D")).Append(line.FromInitiator ? ":1:" : ":0:")
                .Append(Convert.ToBase64String(utf8.GetBytes(line.Text))).Append('\n');
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(utf8.GetBytes(manifest.ToString())));
    }
}

public static class WitnessDocument
{
    public const int MaxBytes = 4 * 1024 * 1024;
    public const int MaxFiles = 5;

    public static string Digest(IReadOnlyList<WitnessFile> files)
    {
        if (files.Count is < 1 or > MaxFiles || files.Any(f => f is null || f.Content is not { Length: > 0 } ||
            string.IsNullOrWhiteSpace(f.Name) || f.Name.Length > 150 || f.Name.Contains('/') ||
            f.Name.Contains('\\') || f.Name.Any(char.IsControl) || f.Name is "." or "..") ||
            files.Sum(f => (long)f.Content.Length) > MaxBytes)
            throw new ArgumentException("请选择一份合约正文和最多四份附件，合计不超过 4 MB。");
        var manifest = new System.Text.StringBuilder("jsh-witness-v1\n");
        foreach (var file in files)
        {
            manifest.Append(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(file.Name))).Append(':')
                .Append(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file.Content))).Append('\n');
        }
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(manifest.ToString())));
    }
}
public sealed record ChatAddressFields(string Recipient,string Phone,string Address);
public sealed record ChatAddressCandidate(Guid Id,Guid ConversationId,Guid MessageId,Guid? AttachmentId,ChatAddressFields Fields,long Revision,string State,string Warning,Guid? OrderId=null);
public sealed record ChatRecognize(Guid MessageId,Guid? AttachmentId=null,bool Confirmed=false);
public sealed record ChatAddressEdit(long Revision,ChatAddressFields Fields);
public sealed record ChatOrder(Guid Id,string OrderNumber,long Revision,string ShippingAddress);
public sealed record ChatAddressApply(long Revision,ChatAddressFields Fields,Guid OrderId,long OrderRevision,bool Confirmed);
public sealed record ChatAddressApplied(Guid CandidateId,Guid OrderId,string OrderNumber,string ShippingAddress);
public sealed record ChatDraft(long Revision,string Text,Guid RequestId);

public static class ChatAddressDisplay
{
    public static string Format(string json)
    {
        try{
            using var doc=System.Text.Json.JsonDocument.Parse(json);
            string Field(string key)=>doc.RootElement.EnumerateObject().FirstOrDefault(p=>p.Name.Equals(key,StringComparison.OrdinalIgnoreCase)).Value is {ValueKind:System.Text.Json.JsonValueKind.String} value?value.GetString()??"":"";
            return string.Join(" · ",new[]{Field("Recipient"),Field("Phone"),Field("Address")}.Where(s=>!string.IsNullOrWhiteSpace(s)));
        }catch(Exception error)when(error is System.Text.Json.JsonException or InvalidOperationException){return "原地址格式暂不可预览，请到订单核对后重试。";}
    }
}
