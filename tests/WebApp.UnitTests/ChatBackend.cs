using System.Net;
using System.Net.Http.Json;
using eShop.Chat;
namespace eShop.WebApp.UnitTests;

public sealed partial class CommerceBackend
{
    public static readonly Guid TestChatId=Guid.Parse("c1111111-1111-1111-1111-111111111111");
    public static readonly Guid TestContactId = Guid.Parse("c2222222-2222-2222-2222-222222222222");
    public static readonly Guid TestLetterThread = Guid.Parse("c4444444-4444-4444-4444-444444444444");
    public static readonly Guid TestNoticeThread = Guid.Parse("c5555555-5555-5555-5555-555555555555");
    public int ChatWrites{get;private set;}
    public int ContactReads { get; private set; }
    public int DirectoryReads { get; private set; }
    public ContactEntry? ShopContact { get; set; }
    public Guid ContactOwner { get; set; } = Guid.NewGuid();
    public int ShopContactWrites { get; private set; }
    public Guid InviteId { get; }=Guid.NewGuid();
    public ContactDiscoverySettings DiscoverySettings {get;set;}=new(false,false,true,true,0);
    public bool InviteExpired { get; set; }
    public int InviteReads { get; private set; }
    public MessageDirectoryEntry[]? NotificationRows { get; set; }
    public ContactEntry[]? ContactRows{get;set;}
    private ChatDraft chatDraft=new(0,"跨重启的文字草稿",Guid.NewGuid());
    private async Task<HttpResponseMessage?> RespondChatAsync(HttpRequestMessage request)
    {
        var path=request.RequestUri!.AbsolutePath;
        if(path.StartsWith("/api/public/contact-invites/",StringComparison.Ordinal)){
            InviteReads++;return !InviteExpired&&path.EndsWith(InviteId.ToString("D"))?Json(new ContactInvitePreview("邀请人<script>测试</script>",DateTime.UtcNow.AddMinutes(15))):new(HttpStatusCode.NotFound);
        }
        const string root="/api/messages/chats";if(!path.StartsWith(root,StringComparison.Ordinal))return null;
        // Each synthetic account has its own directory. A valid account with no
        // accepted contacts returns an empty list, just like the real API.
        if(request.Headers.Authorization?.Parameter is "bob" or "mallory")
        {
            if(path==root+"/directory")return Json(Array.Empty<MessageDirectoryEntry>());
            if(path==root+"/contacts")return Json(Array.Empty<ContactEntry>());
        }
        if(request.Headers.Authorization?.Parameter!="alice")return new(HttpStatusCode.NotFound);
        if(path==root+"/contacts/discovery/settings"){
            if(request.Method==HttpMethod.Post){var input=await request.Content!.ReadFromJsonAsync<ContactDiscoverySettingsInput>();DiscoverySettings=DiscoverySettings with{DiscoverContacts=input!.DiscoverContacts,AllowPhoneDiscovery=input.AllowPhoneDiscovery,ConsentVersion=input.ConsentVersion};}
            return Json(DiscoverySettings);
        }
        if(path==root+"/contacts/shop/10")
        {
            if(request.Method==HttpMethod.Post)
            {
                var input=await request.Content!.ReadFromJsonAsync<ShopContactRequest>();
                if(input?.OwnerPerson!=ContactOwner)return new(HttpStatusCode.Conflict);
                ShopContactWrites++;
                return Json(ShopContact??=new ContactEntry(TestContactId,"测试店铺 · 店主",false,"Pending"));
            }
            return Json(new ShopContactTarget(10,"测试店铺 · 店主",ContactOwner,ShopContact,false));
        }
        if (path == root + "/directory")
        {
            DirectoryReads++;
            var now = DateTime.UtcNow;
            return Json(NotificationRows ?? new MessageDirectoryEntry[]
            {
                new(TestContactId, TestLetterThread, "已同意的联系人", "最新配送说明", now, now.AddMinutes(-5), true, true),
                new(null, TestNoticeThread, "平台通知", "系统维护通知", now.AddMinutes(-1), null, false, false),
                new(null, TestChatId, "来信对象", "我的问题", now.AddMinutes(-2), now, true, false)
            });
        }
        if (path == root + "/contacts")
        {
            ContactReads++;
            return Json(ContactRows ?? new ContactEntry[]
            {
                new(TestContactId, "已同意的联系人", false, "Accepted"),
                new(Guid.Parse("c3333333-3333-3333-3333-333333333333"), "待同意的联系人", true, "Pending")
            });
        }
        if (path == root + $"/contacts/{TestContactId:D}/letters")
            return Json(Inbox("alice").Where(row => row.ContactId == TestContactId).ToArray());
        var conversation=new ChatConversation(TestChatId,10,"测试店铺","客户甲",true,2,1,"收到",DateTime.UtcNow);
        if(path==root)return Json(new[]{conversation});
        if(path==root+"/shops/10")return Json(TestChatId);
        if(path==root+"/"+TestChatId)return Json(new ChatSnapshot(conversation,[new(Guid.NewGuid(),1,"收货人：张三\n手机：13800138000\n地址：山东省威海市乳山市测试路17号楼",true,false,"店主",DateTime.UtcNow,[])],[],false));
        if(path==root+"/"+TestChatId+"/draft"){
            if(request.Method==HttpMethod.Put){chatDraft=(await request.Content!.ReadFromJsonAsync<ChatDraft>())!;ChatWrites++;chatDraft=chatDraft with{Revision=chatDraft.Revision+1};}return Json(chatDraft);
        }
        if(path==root+"/"+TestChatId+"/messages"){ChatWrites++;return Json(true);}
        return new(HttpStatusCode.NotFound);
    }
}
