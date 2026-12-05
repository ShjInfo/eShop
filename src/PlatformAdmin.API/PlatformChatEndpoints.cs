using System.Security.Claims;
using System.Text.Json;
using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public static class PlatformChatEndpoints
{
    private static readonly object LiveGate=new();
    private static readonly Dictionary<string,int> LiveAccounts=[];
    private static int LiveConnections;
    private static string Actor(HttpContext c)=>c.User.FindFirst("sub")?.Value??c.User.FindFirst(ClaimTypes.NameIdentifier)?.Value??"";
    private static Guid Person(HttpContext c)=>Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var id)?id:throw new ShopRegistrationException("需要有效客户身份。",403);
    private static string Name(HttpContext c)=>c.User.FindFirst("preferred_username")?.Value??c.User.Identity?.Name??"客户";
    public static void MapPlatformChats(this WebApplication app)
    {
        var group=app.MapGroup("/api/messages/chats").RequireAuthorization();
        group.AddEndpointFilter(async(c,next)=>
        {
            c.HttpContext.Response.Headers.CacheControl="no-store";
            if(c.HttpContext.User.IsInRole("Guests")||Actor(c.HttpContext).Length==0)return Results.Forbid();
            var denied=await PlatformMessageAccess.CheckAsync(c.HttpContext);if(denied is not null)return denied;
            try{Person(c.HttpContext);return await next(c);}catch(ShopRegistrationException ex){return Results.Problem(detail:ex.Message,statusCode:ex.StatusCode);}
        });
        group.MapGet("",async(HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>Results.Ok(await r.ChatsAsync(Actor(c),ct)));
        group.MapPost("/shops/{shop:int}",async(int shop,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>Results.Ok(await r.OpenChatAsync(shop,Actor(c),Person(c),Name(c),ct)));
        group.MapGet("/{id:guid}",async(Guid id,long? before,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>Results.Ok(await r.ChatAsync(id,Actor(c),before,ct)));
        group.MapGet("/{id:guid}/draft",async(Guid id,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>Results.Ok(await r.ChatDraftAsync(id,Actor(c),ct)));
        group.MapPut("/{id:guid}/draft",async(Guid id,ChatDraft input,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>Results.Ok(await r.SaveChatDraftAsync(id,input,Actor(c),ct)));
        group.MapPost("/{id:guid}/messages",async(Guid id,ChatSend input,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>{await r.SendChatAsync(id,input,Actor(c),Name(c),ct);return Results.Ok(true);}).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(29*1024*1024));
        group.MapPut("/{id:guid}/read/{through:long}",async(Guid id,long through,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>{await r.ReadChatAsync(id,through,Actor(c),ct);return Results.Ok(true);});
        group.MapPost("/{id:guid}/addresses/recognize",async(Guid id,ChatRecognize input,HttpContext c,PlatformAdminRepository r,ChatImageReader images,CancellationToken ct)=>Results.Ok(await r.RecognizeChatAddressAsync(id,input,Actor(c),images,ct)));
        group.MapPut("/{id:guid}/addresses/{candidate:guid}",async(Guid id,Guid candidate,ChatAddressEdit input,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>Results.Ok(await r.EditChatAddressAsync(id,candidate,input,Actor(c),ct)));
        group.MapGet("/{id:guid}/orders",async(Guid id,HttpContext c,PlatformAdminRepository r,HostedShopRuntime runtime,CancellationToken ct)=>Results.Ok(await r.ChatOrdersAsync(id,Actor(c),runtime,ct)));
        group.MapPost("/{id:guid}/addresses/{candidate:guid}/apply",async(Guid id,Guid candidate,ChatAddressApply input,HttpContext c,PlatformAdminRepository r,HostedShopRuntime runtime,CancellationToken ct)=>Results.Ok(await r.ApplyChatAddressAsync(id,candidate,input,Actor(c),runtime,ct)));
        group.MapGet("/live",LiveAsync);
        group.MapGet("/contacts", async (HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.ContactsAsync(Actor(c), ct)));
        group.MapPost("/contacts/order-parties",async(OrderWitnessContactQuery parties,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>
        {
            var actor=Actor(c);
            var peer=actor==parties.Customer?parties.Merchant:actor==parties.Merchant?parties.Customer:null;
            return string.IsNullOrEmpty(peer)||peer==actor ? Results.NotFound() : Results.Ok(new OrderWitnessContact(actor,
                await r.OrderWitnessContactAsync(actor,Person(c),ct,peerSubject:peer)));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2048));
        group.MapGet("/contacts/shop/{shop:int}",async(int shop,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>
            Results.Ok(await r.ShopContactTargetAsync(shop,Actor(c),Person(c),ct)));
        group.MapPost("/contacts/shop/{shop:int}",async(int shop,ShopContactRequest input,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>
            Results.Ok(await r.RequestShopContactAsync(shop,input,Actor(c),Person(c),Name(c),ct)));
        group.MapGet("/contacts/{id:guid}/letters", async (Guid id, HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.GetContactLettersAsync(id, Actor(c), Person(c), ct)));
        group.MapGet("/directory", async (HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.MessageDirectoryAsync(Actor(c), Person(c), ct)));
        group.MapPost("/directory", async (HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
        {
            await r.RecordMessagePresenceAsync(Actor(c), ct);
            return Results.Ok(await r.MessageDirectoryAsync(Actor(c), Person(c), ct));
        });
        group.MapPost("/contacts/card", async (HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.IssueContactCardAsync(Actor(c), Person(c), Name(c), ct)));
        group.MapGet("/contacts/discovery/settings",async(HttpContext c,CancellationToken ct)=>
            Results.Ok(await PlatformContactDiscovery.ForwardAsync<ContactDiscoverySettings>("settings",null,c,ct)));
        group.MapPost("/contacts/discovery/{action}",async(string action,System.Text.Json.JsonElement input,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>{
            if(action=="request"){
                var target=await PlatformContactDiscovery.ForwardAsync<ContactDiscoveryRecipient>("validate",input,c,ct);
                return Results.Json(await r.RequestDiscoveredContactAsync(target,Actor(c),Person(c),Name(c),ct));
            }
            if(action is not ("settings" or "start" or "evaluate" or "candidates"))return Results.NotFound();
            return Results.Json(await PlatformContactDiscovery.ForwardAsync<System.Text.Json.JsonElement>(action,input,c,ct));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(131072));
        group.MapPost("/contacts/preview", async (ContactCodeInput input, HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.PreviewContactCardAsync(input.Code, Actor(c), ct)));
        group.MapPost("/contacts/request", async (ContactCodeInput input, HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.RequestContactAsync(input.Code, Actor(c), Person(c), Name(c), ct)));
        group.MapPost("/contacts/share", async (ContactShareInput input, HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
        {
            var recipient = await PlatformMessageAccess.ResolveRecipientAsync(input.UserName, c);
            return Results.Ok(await r.ShareContactAsync(Actor(c), Person(c), Name(c), recipient.Subject, recipient.UserName, ct));
        });
        group.MapPost("/contacts/decision", async (ContactDecision input, HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.DecideContactAsync(input, Actor(c), Person(c), ct)));
        MapPrivateOlm(group.MapGroup("/contacts/{id:guid}/olm"));
        var witness = group.MapGroup("/contacts/{id:guid}/witness");
        witness.MapGet("/list", async (Guid id, HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.WitnessCasesAsync(id, Actor(c), Person(c), ct)));
        witness.MapPost("/start", async (Guid id, WitnessStart input, HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.StartWitnessAsync(id, input, Actor(c), Person(c), ct)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024));
        witness.MapPost("/decision", async (Guid id, WitnessDecision input, HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.DecideWitnessAsync(id, input, Actor(c), Person(c), ct)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(6 * 1024 * 1024));
        witness.MapGet("/receipt/{receipt:guid}", async (Guid id, Guid receipt, HttpContext c, PlatformAdminRepository r, CancellationToken ct) =>
            Results.Ok(await r.WitnessReceiptAsync(id, receipt, Actor(c), Person(c), ct)));
        witness.MapPost("/order-proof",async(Guid id,OrderWitnessQuery input,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>
            Results.Ok(await r.VerifyOrderWitnessAsync(id,Actor(c),Person(c),input,ct)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));
        witness.MapPost("/order-excerpts",async(Guid id,OrderWitnessScope input,HttpContext c,PlatformAdminRepository r,CancellationToken ct)=>
            Results.Ok(await r.OrderWitnessExcerptsAsync(id,Actor(c),Person(c),input,ct)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024));
    }

    private static void MapPrivateOlm(RouteGroupBuilder group)
    {
        var relay = new PrivateOlmRelay();
        group.MapPost("/{action}", async (Guid id, string action, JsonElement input, HttpContext c,
            PlatformAdminRepository repository, CancellationToken ct) =>
        {
            var actor = Actor(c);
            var person = Person(c);
            var device = OlmJson.String(input, "device");
            var peer = OlmJson.String(input, "peer");
            if (action == "keys")
            {
                if (!OlmJson.ValidDevice(device)) throw OlmJson.Invalid();
                var state = await repository.UploadOlmKeysAsync(id, actor, person, device!, OlmJson.Get(input, "upload"), ct);
                return Results.Ok(new {count = state.Own!.KeyCount});
            }
            if (action == "claim")
                return Results.Ok(await repository.ClaimOlmKeyAsync(id, actor, person, device ?? "", peer, ct));
            if (action == "confirmed")
            {
                await repository.MarkOlmVerifiedAsync(id, actor, person, device ?? "", peer, ct);
                return Results.Ok(true);
            }
            var contact = await repository.OlmStateAsync(id, actor, person, ct);
            if (action == "state")
                return Results.Ok(new {contact.OwnUser, contact.PeerUser, contact.Own, contact.Peer,
                    delivery=await repository.PrivateDeliveryPolicyAsync(id,actor,person,ct),
                    peerListening = relay.IsListening(id, !contact.Incoming, contact.Peer?.DeviceId)});
            if (contact.Own is null || device != contact.Own.DeviceId) throw OlmJson.DifferentDevice();
            if(action=="delivery-settings")return Results.Ok(await repository.SavePrivateDeliveryAsync(id,actor,person,input,ct));
            if(action is "mail-list" or "mail-begin" or "mail-put" or "mail-commit" or "mail-status" or "mail-fetch" or "mail-ack")
                return Results.Ok(await repository.PrivateMailboxActionAsync(id,action,actor,person,device,peer,input,ct));
            if (action is "excerpt-list" or "excerpt-start" or "excerpt-confirm" or "excerpt-decline" or "excerpt-withdraw" or "excerpt-receipt")
            {
                if (!contact.Own.Verified || contact.Peer?.Verified != true || peer != contact.Peer.DeviceId)
                    throw OlmJson.Unverified();
                return await ChatExcerptActionAsync(repository, id, actor, action[8..], input, ct);
            }
            if (action == "receive")
            {
                await repository.RecordMessagePresenceAsync(actor, ct);
                return Results.Ok(await relay.ReceiveAsync(id, contact.Incoming, device, actor, ct));
            }
            if (action != "send") return Results.NotFound();
            if (contact.Peer is null || contact.Peer.DeviceId != peer) throw OlmJson.DifferentDevice();
            var type = OlmJson.String(input, "type");
            var content = OlmJson.Get(input, "content");
            if (type is null || content.ValueKind != JsonValueKind.Object) throw OlmJson.Invalid();
            if (type == "m.room.encrypted")
            {
                if (!contact.Own.Verified || !contact.Peer.Verified) throw OlmJson.Unverified();
                PrivateOlmRelay.CheckEncrypted(content, contact.Own.DeviceKeys, contact.Peer.DeviceKeys,
                    contact.Own.DeviceId, contact.Peer.DeviceId);
            }
            else PrivateOlmRelay.CheckVerification(type, content, contact.Own.DeviceId);
            return Results.Ok(relay.Deliver(id, !contact.Incoming, peer!,
                new PrivateOlmEvent(type, contact.OwnUser, content)));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(64 * 1024));
    }

    private static async Task<IResult> ChatExcerptActionAsync(PlatformAdminRepository repository, Guid contact,
        string actor, string action, JsonElement input, CancellationToken ct)
    {
        try
        {
            T Read<T>() => input.Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new JsonException();
            return action switch
            {
                "list" => Results.Ok(await repository.ChatExcerptCasesAsync(contact, actor, ct)),
                "start" => Results.Ok(await repository.StartChatExcerptAsync(contact, actor, Read<ChatExcerptStart>(), ct)),
                "receipt" => Results.Ok(await repository.ChatExcerptReceiptAsync(contact, actor, Read<ChatExcerptDecision>().Id, ct)),
                _ => Results.Ok(await repository.DecideChatExcerptAsync(contact, actor, action, Read<ChatExcerptDecision>(), ct))
            };
        }
        catch (JsonException) { return Results.BadRequest("片段见证请求格式有误。"); }
    }

    internal static bool IsNotificationFor(string payload,string actor,string person)
    {
        try{using var doc=JsonDocument.Parse(payload);return new[]{"from","to","fromPerson","toPerson"}.Any(key=>doc.RootElement.TryGetProperty(key,out var p)&&p.ValueKind==JsonValueKind.String&&p.GetString()==(key.EndsWith("Person",StringComparison.Ordinal)?person:actor));}
        catch(JsonException){return false;}
    }
    private static async Task LiveAsync(HttpContext c,IConfiguration configuration)
    {
        var actor=Actor(c);var person=Person(c).ToString("D");
        lock(LiveGate){if(LiveConnections>=64||LiveAccounts.GetValueOrDefault(actor)>=4){c.Response.StatusCode=429;return;}LiveConnections++;LiveAccounts[actor]=LiveAccounts.GetValueOrDefault(actor)+1;}
        try{await StreamAsync(c,configuration,actor,person);}
        finally{lock(LiveGate){LiveConnections--;if(--LiveAccounts[actor]==0)LiveAccounts.Remove(actor);}}
    }
    private static async Task StreamAsync(HttpContext c,IConfiguration configuration,string actor,string person)
    {
        await using var db=new NpgsqlConnection(configuration.GetConnectionString("platformdb"));await db.OpenAsync(c.RequestAborted);
        var changed=false;db.Notification+=(_,e)=>{if(IsNotificationFor(e.Payload,actor,person))changed=true;};
        await db.ExecuteAsync(new CommandDefinition("LISTEN platform_chat_changed",cancellationToken:c.RequestAborted));
        c.Response.ContentType="text/event-stream";c.Response.Headers.CacheControl="no-store";c.Response.Headers["X-Accel-Buffering"]="no";
        async Task Write(string eventName){await c.Response.WriteAsync($"event: {eventName}\ndata: {{}}\n\n",c.RequestAborted);await c.Response.Body.FlushAsync(c.RequestAborted);}
        await Write("ready");var until=DateTime.UtcNow.AddSeconds(55);
        if(long.TryParse(c.User.FindFirst("exp")?.Value,out var exp))until=new[]{until,DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime}.Min();
        try
        {
            while(!c.RequestAborted.IsCancellationRequested&&DateTime.UtcNow<until)
            {
                await db.WaitAsync(15000,c.RequestAborted);
                if(changed){changed=false;await Write("changed");}else await Write("heartbeat");
            }
        }catch(OperationCanceledException)when(c.RequestAborted.IsCancellationRequested){}
        // Short-lived streams require normal token and live account authorization on every reconnect.
    }
}
