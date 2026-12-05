using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using eShop.Chat;
using eShop.ClientApp.Services.Settings;
namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    private const string ChatsRoot="api/messages/chats";
    public Task<List<eShop.ClientApp.Models.Shops.PlatformMessage>> ContactLettersAsync(Guid id, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, $"/contacts/{id:D}/letters", null, EShopJsonSerializerContext.Default.ListPlatformMessage, ct, ChatsRoot);
    public async Task<string> PrivateOlmAsync(Guid id,string action,string input,CancellationToken ct)
    {
        using var body = new StringContent(input, Encoding.UTF8, "application/json");
        var result = await SendAsync(HttpMethod.Post, $"/contacts/{id:D}/olm/{action}", body,
            EShopJsonSerializerContext.Default.JsonElement, ct, ChatsRoot);
        return result.GetRawText();
    }
    internal Task<MessageDirectoryEntry[]> RefreshMessageDirectoryAsync(CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/directory", null, EShopJsonSerializerContext.Default.MessageDirectoryEntryArray, ct, ChatsRoot);

    public Task<ContactEntry[]> ContactsAsync(CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/contacts", null, EShopJsonSerializerContext.Default.ContactEntryArray, ct, ChatsRoot);
    public Task<ShopContactTarget> ShopContactTargetAsync(int shop,CancellationToken ct)=>
        SendAsync(HttpMethod.Get,$"/contacts/shop/{shop}",null,EShopJsonSerializerContext.Default.ShopContactTarget,ct,ChatsRoot);
    public Task<ContactEntry> RequestShopContactAsync(int shop,Guid owner,CancellationToken ct)=>
        SendAsync(HttpMethod.Post,$"/contacts/shop/{shop}",JsonContent.Create(new ShopContactRequest(owner),EShopJsonSerializerContext.Default.ShopContactRequest),EShopJsonSerializerContext.Default.ContactEntry,ct,ChatsRoot);
    public Task<ContactCode> IssueContactCodeAsync(CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/contacts/card", null, EShopJsonSerializerContext.Default.ContactCode, ct, ChatsRoot);
    public Task<ContactCode> PreviewContactCodeAsync(string code, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/contacts/preview", JsonContent.Create(new ContactCodeInput(code),
            EShopJsonSerializerContext.Default.ContactCodeInput), EShopJsonSerializerContext.Default.ContactCode, ct, ChatsRoot);
    public Task<ContactEntry> AddContactAsync(string code, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/contacts/request", JsonContent.Create(new ContactCodeInput(code),
            EShopJsonSerializerContext.Default.ContactCodeInput), EShopJsonSerializerContext.Default.ContactEntry, ct, ChatsRoot);
    public Task<ContactEntry> ShareContactAsync(string userName, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/contacts/share", JsonContent.Create(new ContactShareInput(userName),
            EShopJsonSerializerContext.Default.ContactShareInput), EShopJsonSerializerContext.Default.ContactEntry, ct, ChatsRoot);
    public Task<ContactEntry> DecideContactAsync(Guid id, bool accept, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/contacts/decision", JsonContent.Create(new ContactDecision(id, accept),
            EShopJsonSerializerContext.Default.ContactDecision), EShopJsonSerializerContext.Default.ContactEntry, ct, ChatsRoot);
    public Task<WitnessCase[]> WitnessCasesAsync(Guid id,CancellationToken ct) =>
        SendAsync(HttpMethod.Get,$"/contacts/{id:D}/witness/list",null,EShopJsonSerializerContext.Default.WitnessCaseArray,ct,ChatsRoot);
    public Task<WitnessCase> StartWitnessAsync(Guid id,WitnessStart input,CancellationToken ct) =>
        SendAsync(HttpMethod.Post,$"/contacts/{id:D}/witness/start",
            JsonContent.Create(input,EShopJsonSerializerContext.Default.WitnessStart),EShopJsonSerializerContext.Default.WitnessCase,ct,ChatsRoot);
    public Task<WitnessCase> DecideWitnessAsync(Guid id,WitnessDecision input,CancellationToken ct) =>
        SendAsync(HttpMethod.Post,$"/contacts/{id:D}/witness/decision",
            JsonContent.Create(input,EShopJsonSerializerContext.Default.WitnessDecision),EShopJsonSerializerContext.Default.WitnessCase,ct,ChatsRoot);
    public Task<WitnessReceipt> WitnessReceiptAsync(Guid id,Guid receipt,CancellationToken ct) =>
        SendAsync(HttpMethod.Get,$"/contacts/{id:D}/witness/receipt/{receipt:D}",null,EShopJsonSerializerContext.Default.WitnessReceipt,ct,ChatsRoot);
    internal Task<ChatExcerptCase[]> OrderWitnessExcerptsAsync(OrderWitnessContext order,CancellationToken ct) =>
        SendAsync(HttpMethod.Post,$"/contacts/{order.Contact.Id:D}/witness/order-excerpts",
            JsonContent.Create(order.Order,EShopJsonSerializerContext.Default.OrderWitnessScope),
            EShopJsonSerializerContext.Default.ChatExcerptCaseArray,ct,ChatsRoot);
    internal Task<OrderWitnessProof> ReadOrderWitnessProofAsync(Guid contact,OrderWitnessQuery query,CancellationToken ct) =>
        SendAsync(HttpMethod.Post,$"/contacts/{contact:D}/witness/order-proof",
            JsonContent.Create(query,EShopJsonSerializerContext.Default.OrderWitnessQuery),EShopJsonSerializerContext.Default.OrderWitnessProof,ct,ChatsRoot);
    internal Task<OrderWitnessContext> RepairWitnessContextAsync(int shop,Guid order,bool merchant,CancellationToken ct) =>
        SendAsync(HttpMethod.Get,$"/{order:D}/witness-context",null,EShopJsonSerializerContext.Default.OrderWitnessContext,ct,
            $"api/hosted-shops/{shop}/{(merchant?"api/repair/orders":"commerce/repair-orders")}",shopOperation:true);
    internal async Task<OrderWitnessContext> RentalWitnessContextAsync(int shop,Guid order,CancellationToken ct)
    {
        if(!LocalBackendEndpoints.RentalOrderPortalEnabled||!Uri.TryCreate(LocalBackendEndpoints.OrderPortal,UriKind.Absolute,out var portal))
            throw new InvalidOperationException("当前环境未配置隔离租赁订单。");
        var token=await identity.GetAuthTokenAsync();
        ct.ThrowIfCancellationRequested();
        if(string.IsNullOrWhiteSpace(token))throw new InvalidOperationException("请先用本单账号登录。");
        using var request=new HttpRequestMessage(HttpMethod.Get,new Uri(portal,$"/api/isolated-rental/{shop}/{order:D}/witness-context"));
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        using var response=await client.SendAsync(request,ct);
        if(!response.IsSuccessStatusCode)throw new InvalidOperationException("当前账号或本单状态无法打开归还见证。");
        return await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.OrderWitnessContext,ct)
            ??throw new InvalidOperationException("未找到本单归还见证。");
    }
    public Task<ChatConversation[]> ChatsAsync(CancellationToken ct)=>SendAsync(HttpMethod.Get,"",null,EShopJsonSerializerContext.Default.ChatConversationArray,ct,ChatsRoot);
    public Task<Guid> OpenChatAsync(int shop,CancellationToken ct)=>SendAsync(HttpMethod.Post,$"/shops/{shop}",null,EShopJsonSerializerContext.Default.Guid,ct,ChatsRoot);
    public Task<ChatSnapshot> ChatAsync(Guid id,long? before,CancellationToken ct)=>SendAsync(HttpMethod.Get,$"/{id:D}"+(before.HasValue?$"?before={before}":""),null,EShopJsonSerializerContext.Default.ChatSnapshot,ct,ChatsRoot);
    public Task<bool> SendChatAsync(Guid id,ChatSend input,CancellationToken ct)=>SendAsync(HttpMethod.Post,$"/{id:D}/messages",JsonContent.Create(input,EShopJsonSerializerContext.Default.ChatSend),EShopJsonSerializerContext.Default.Boolean,ct,ChatsRoot);
    public Task<bool> ReadChatAsync(Guid id,long through,CancellationToken ct)=>SendAsync(HttpMethod.Put,$"/{id:D}/read/{through}",null,EShopJsonSerializerContext.Default.Boolean,ct,ChatsRoot);
    public Task<ChatDraft> ChatDraftAsync(Guid id,CancellationToken ct)=>SendAsync(HttpMethod.Get,$"/{id:D}/draft",null,EShopJsonSerializerContext.Default.ChatDraft,ct,ChatsRoot);
    public Task<ChatDraft> SaveChatDraftAsync(Guid id,ChatDraft draft,CancellationToken ct)=>SendAsync(HttpMethod.Put,$"/{id:D}/draft",JsonContent.Create(draft,EShopJsonSerializerContext.Default.ChatDraft),EShopJsonSerializerContext.Default.ChatDraft,ct,ChatsRoot);
    public Task<ChatAddressCandidate> RecognizeChatAddressAsync(Guid id,ChatRecognize input,CancellationToken ct)=>SendAsync(HttpMethod.Post,$"/{id:D}/addresses/recognize",JsonContent.Create(input,EShopJsonSerializerContext.Default.ChatRecognize),EShopJsonSerializerContext.Default.ChatAddressCandidate,ct,ChatsRoot);
    public Task<ChatAddressCandidate> EditChatAddressAsync(Guid id,Guid candidate,ChatAddressEdit input,CancellationToken ct)=>SendAsync(HttpMethod.Put,$"/{id:D}/addresses/{candidate:D}",JsonContent.Create(input,EShopJsonSerializerContext.Default.ChatAddressEdit),EShopJsonSerializerContext.Default.ChatAddressCandidate,ct,ChatsRoot);
    public Task<ChatOrder[]> ChatOrdersAsync(Guid id,CancellationToken ct)=>SendAsync(HttpMethod.Get,$"/{id:D}/orders",null,EShopJsonSerializerContext.Default.ChatOrderArray,ct,ChatsRoot);
    public Task<ChatAddressApplied> ApplyChatAddressAsync(Guid id,Guid candidate,ChatAddressApply input,CancellationToken ct)=>SendAsync(HttpMethod.Post,$"/{id:D}/addresses/{candidate:D}/apply",JsonContent.Create(input,EShopJsonSerializerContext.Default.ChatAddressApply),EShopJsonSerializerContext.Default.ChatAddressApplied,ct,ChatsRoot);
    public async Task WatchChatsAsync(Func<Task> changed,Action<bool> connection,CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            try{
                await SendAsync(HttpMethod.Get,"/live",null,EShopJsonSerializerContext.Default.Boolean,ct,ChatsRoot,readDownload:async(response,cancellation)=>{
                    await using var stream=await response.Content.ReadAsStreamAsync(cancellation);using var reader=new StreamReader(stream);
                    string line;while((line=await reader.ReadLineAsync(cancellation)) is not null){if(line is "event: ready" or "event: changed"){connection(true);await changed();}}
                    return true;
                });
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
            catch(Exception e)when(e is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException){connection(false);try{await changed();}catch(Exception failure)when(failure is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException){}}
            await Task.Delay(TimeSpan.FromSeconds(4),ct);
        }
    }
}
