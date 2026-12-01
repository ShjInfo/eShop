using System.Text.Json;
using eShop.Chat;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;
namespace eShop.WebApp.Services.Commerce;

public sealed partial class WebStoreClient
{
    private Task<ContactEntry[]>? contacts;
    private Task<MessageDirectoryEntry[]>? messageDirectory;
    public Task<WebPrivateMessage[]> ContactLettersAsync(Guid id) =>
        ReadAsync<WebPrivateMessage[]>($"api/messages/chats/contacts/{id:D}/letters");
    public Task<ChatConversation[]> ChatsAsync()=>ReadAsync<ChatConversation[]>("api/messages/chats");
    public Task<ContactEntry[]> ContactsAsync()=>contacts ??= ReadAsync<ContactEntry[]>("api/messages/chats/contacts");
    public Task<ShopContactTarget> ShopContactTargetAsync(int shop)=>ReadAsync<ShopContactTarget>($"api/messages/chats/contacts/shop/{shop}");
    public Task<ContactEntry> RequestShopContactAsync(int shop,ShopContactRequest input)=>WriteAsync<ContactEntry>(HttpMethod.Post,$"api/messages/chats/contacts/shop/{shop}",input);
    public Task<MessageDirectoryEntry[]> MessageDirectoryAsync() =>
        messageDirectory ??= ReadAsync<MessageDirectoryEntry[]>("api/messages/chats/directory");
    public Task<MessageDirectoryEntry[]> RefreshMessageDirectoryAsync() =>
        WriteAsync<MessageDirectoryEntry[]>(HttpMethod.Post, "api/messages/chats/directory", null);
    public async Task<ContactEntry> AcceptedContactAsync(Guid id) =>
        (await ContactsAsync()).FirstOrDefault(contact => contact.Id == id && contact.State == "Accepted")
        ?? throw new WebWorkspaceException(System.Net.HttpStatusCode.NotFound, "找不到已同意添加的联系人。");
    public Task<T> ContactCommandAsync<T>(string action,object? input=null)=>
        WriteAsync<T>(HttpMethod.Post,"api/messages/chats/contacts/"+action,input);
    public Task<ContactDiscoverySettings> ContactDiscoverySettingsAsync()=>ReadAsync<ContactDiscoverySettings>("api/messages/chats/contacts/discovery/settings");
    public Task<T> WitnessAsync<T>(Guid id,string action,object? input=null)=>
        SendAsync<T>(input is null ? HttpMethod.Get : HttpMethod.Post,
            $"api/messages/chats/contacts/{id:D}/witness/{action}",input,"WebCommerce");
    public Task<JsonElement> PrivateOlmAsync(Guid id,string action,JsonElement input)=>
        WriteAsync<JsonElement>(HttpMethod.Post,$"api/messages/chats/contacts/{id:D}/olm/{action}",input);
    public Task<Guid> OpenChatAsync(int shop)=>WriteAsync<Guid>(HttpMethod.Post,$"api/messages/chats/shops/{shop}",null);
    public Task<T> ChatRequestAsync<T>(Guid id,string path,HttpMethod method,object? input=null)=>SendAsync<T>(method,$"api/messages/chats/{id:D}"+path,input,"WebCommerce");
    public async Task ChatEventsAsync(HttpContext http)
    {
        using var request=await RequestAsync(HttpMethod.Get,"api/messages/chats/live");
        using var response=await clients.CreateClient("WebCommerce").SendAsync(request,HttpCompletionOption.ResponseHeadersRead,http.RequestAborted);
        if(!response.IsSuccessStatusCode)throw await ErrorAsync(response,http.RequestAborted);
        http.Response.ContentType="text/event-stream";http.Response.Headers.CacheControl="no-store";http.Response.Headers["X-Accel-Buffering"]="no";
        await using var stream=await response.Content.ReadAsStreamAsync(http.RequestAborted);
        var buffer=new byte[4096];int length;
        while((length=await stream.ReadAsync(buffer,http.RequestAborted))>0){await http.Response.Body.WriteAsync(buffer.AsMemory(0,length),http.RequestAborted);await http.Response.Body.FlushAsync(http.RequestAborted);}
    }
}

public static class WebChatEndpoints
{
    public static void MapWebChats(this WebApplication app)
    {
        app.MapGet("/invite/contact/{id:guid}",async(Guid id,HttpContext http,IHttpClientFactory clients)=>
        {
            http.Response.Headers.CacheControl="no-store";http.Response.Headers["Referrer-Policy"]="no-referrer";
            http.Response.Headers["X-Robots-Tag"]="noindex, nofollow, noarchive";http.Response.Headers["X-Content-Type-Options"]="nosniff";
            http.Response.Headers.ContentSecurityPolicy=ContactInvitationPage.ContentSecurityPolicy;
            ContactInvitePreview? card=null;
            try{card=await WebPublicCards.ReadAsync<ContactInvitePreview>(clients,$"api/public/contact-invites/{id:D}",http.RequestAborted);}
            catch(WebWorkspaceException){return Results.Content(ContactInvitationPage.Render(null,"",""),"text/html; charset=utf-8",statusCode:503);}
            var path=$"/invite/contact/{id:D}";var link=WebPublicCards.Url(http.RequestServices.GetRequiredService<IConfiguration>(),http.Request.Scheme+"://"+http.Request.Host+"/",path);
            var signedIn=http.User.Identity?.IsAuthenticated==true&&!http.User.IsInRole("Guests");
            var apply=$"/messages/contacts?invite={id:D}";
            if(!signedIn)apply="/user/login?returnUrl="+Uri.EscapeDataString(apply);
            return Results.Content(ContactInvitationPage.Render(card,"jsh-contact:"+id.ToString("D"),link,apply,signedIn),"text/html; charset=utf-8",statusCode:card is null?404:200);
        }).AllowAnonymous();
        app.MapPost("/messages/directory/presence", async (HttpContext http, IAntiforgery anti,
            WebStoreClient client, WebStoreContext context, WebStoreForms forms) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            try
            {
                await anti.ValidateRequestAsync(http);
                var form = await http.Request.ReadFormAsync(http.RequestAborted);
                forms.Read(form["Token"], context.Account(), "message-presence");
                var rows = await client.RefreshMessageDirectoryAsync();
                return Results.Json(rows.Where(row => row.HasPresence).Select(row => new
                {
                    row.ContactId, row.ThreadId, Presence = WebMessagePresence.Display(row.LastSeenUtc)
                }));
            }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            catch (WebWorkspaceException error) { return Results.Problem(statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException
                || error is TaskCanceledException && !http.RequestAborted.IsCancellationRequested)
            { return Results.StatusCode(503); }
        }).RequireAuthorization();
        // Only contact metadata and scoped command tokens. Forwarded plaintext stays on the device.
        app.MapPost("/messages/private-forward-targets/{id:guid}", async (Guid id, HttpContext http,
            IAntiforgery anti, WebStoreClient client, WebStoreContext context, WebStoreForms forms) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                await anti.ValidateRequestAsync(http);
                var account = context.Account();
                if (forms.Read(http.Request.Headers["X-Chat-Token"], account, "private-olm").OrderId != id)
                    return Results.NotFound();
                await client.AcceptedContactAsync(id);
                return Results.Json((await client.ContactsAsync()).Where(row => row.State == "Accepted")
                    .Select(row => new { row.Id, row.Name, Token = forms.Protect(account, "private-olm", order: row.Id) }));
            }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请重新打开。"); }
            catch (WebWorkspaceException error) { return Results.Problem(detail:error.Message,statusCode:(int)error.Status); }
            catch (HttpRequestException) { return Results.StatusCode(503); }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));
        app.MapPost("/messages/private-chat-command/{id:guid}/{action}", async (Guid id,string action,HttpContext http,
            IAntiforgery anti, WebStoreClient client, WebStoreContext context, WebStoreForms forms) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (action is not ("state" or "keys" or "claim" or "confirmed" or "send" or "receive"
                or "delivery-settings" or "mail-list" or "mail-begin" or "mail-put" or "mail-commit" or "mail-status" or "mail-fetch" or "mail-ack"
                or "excerpt-list" or "excerpt-start" or "excerpt-confirm" or "excerpt-decline" or "excerpt-withdraw" or "excerpt-receipt")) return Results.NotFound();
            try
            {
                await anti.ValidateRequestAsync(http);
                var intent = forms.Read(http.Request.Headers["X-Chat-Token"], context.Account(), "private-olm");
                if (intent.OrderId != id) return Results.NotFound();
                var body = await http.Request.ReadFromJsonAsync<JsonElement>(http.RequestAborted);
                return Results.Json(await client.PrivateOlmAsync(id,action,body));
            }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请重新打开。"); }
            catch (WebWorkspaceException error) { return Results.Problem(detail:error.Message,statusCode:(int)error.Status); }
            catch (Exception error) when (error is JsonException or BadHttpRequestException)
            { return Results.BadRequest("请求格式无效。"); }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(64 * 1024));
        app.MapPost("/messages/witness-command/{id:guid}/{action}", async (Guid id, string action, HttpContext http,
            IAntiforgery anti, WebStoreClient client, WebStoreContext context, WebStoreForms forms) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                await anti.ValidateRequestAsync(http);
                var intent = forms.Read(http.Request.Headers["X-Chat-Token"], context.Account(), "contract-witness");
                if (intent.OrderId != id) return Results.NotFound();
                return action switch
                {
                    "list" => Results.Json(await client.WitnessAsync<WitnessCase[]>(id, action)),
                    "start" => Results.Json(await client.WitnessAsync<WitnessCase>(id, action,
                        await http.Request.ReadFromJsonAsync<WitnessStart>(http.RequestAborted)
                            ?? throw new BadHttpRequestException("请求不完整。"))),
                    "decision" => Results.Json(await client.WitnessAsync<WitnessCase>(id, action,
                        await http.Request.ReadFromJsonAsync<WitnessDecision>(http.RequestAborted)
                            ?? throw new BadHttpRequestException("请求不完整。"))),
                    "receipt" => Results.Json(await client.WitnessAsync<WitnessReceipt>(id, "receipt/" +
                        (await http.Request.ReadFromJsonAsync<Guid>(http.RequestAborted)).ToString("D"))),
                    _ => Results.NotFound()
                };
            }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新。"); }
            catch (WebWorkspaceException error) { return Results.Problem(detail:error.Message,statusCode:(int)error.Status); }
            catch (Exception error) when (error is JsonException or BadHttpRequestException)
            { return Results.BadRequest("请求格式无效。"); }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(6 * 1024 * 1024));
        app.MapPost("/messages/contact-command/{action}", async (string action, HttpContext http, IAntiforgery anti,
            WebStoreClient client, WebStoreContext context, WebStoreForms forms) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                await anti.ValidateRequestAsync(http);
                forms.Read(http.Request.Headers["X-Chat-Token"], context.Account(), "contacts");
                var input = await http.Request.ReadFromJsonAsync<JsonElement>(http.RequestAborted);
                T Read<T>() => input.Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
                    ?? throw new BadHttpRequestException("请求不完整。");
                return action switch
                {
                    "list" => Results.Json(await client.ContactsAsync()),
                    "shop-preview" => Results.Json(await client.ShopContactTargetAsync(input.GetProperty("shop").GetInt32())),
                    "shop-request" => Results.Json(await client.RequestShopContactAsync(input.GetProperty("shop").GetInt32(),Read<ShopContactRequest>())),
                    "card" => Results.Json(await WebContactCardAsync(client,http)),
                    "discovery-settings"=>Results.Json(await client.ContactDiscoverySettingsAsync()),
                    "discovery-save"=>Results.Json(await client.ContactCommandAsync<ContactDiscoverySettings>("discovery/settings",Read<ContactDiscoverySettingsInput>())),
                    "preview" => Results.Json(await client.ContactCommandAsync<ContactCode>(action, Read<ContactCodeInput>())),
                    "request" => Results.Json(await client.ContactCommandAsync<ContactEntry>(action, Read<ContactCodeInput>())),
                    "share" => Results.Json(await client.ContactCommandAsync<ContactEntry>(action, Read<ContactShareInput>())),
                    "decision" => Results.Json(await client.ContactCommandAsync<ContactEntry>(action, Read<ContactDecision>())),
                    _ => Results.NotFound()
                };
            }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新。"); }
            catch (WebWorkspaceException error) { return Results.Problem(detail:error.Message,statusCode:(int)error.Status); }
            catch (Exception error) when(error is JsonException or BadHttpRequestException)
            { return Results.BadRequest("请求格式无效。"); }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));
        app.MapGet("/messages/chat-list",async(HttpContext http,WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>{
            http.Response.Headers.CacheControl="no-store";
            try{forms.Read(http.Request.Headers["X-Chat-Token"],context.Account(),"chat-list");return Results.Json(await client.ChatsAsync());}
            catch(WebWorkspaceException e){return Results.Problem(detail:e.Message,statusCode:(int)e.Status);}
        }).RequireAuthorization();
        app.MapGet("/messages/chat-live",async(HttpContext http,WebStoreClient client)=>{
            try{await client.ChatEventsAsync(http);}catch(OperationCanceledException)when(http.RequestAborted.IsCancellationRequested){}
            catch(Exception e)when(e is HttpRequestException or WebWorkspaceException){if(!http.Response.HasStarted)http.Response.StatusCode=503;}
        }).RequireAuthorization();
        app.MapGet("/messages/chat-api/{id:guid}/{action}",async(Guid id,string action,long? before,HttpContext http,WebStoreClient client,WebStoreContext context,WebStoreForms forms)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                var intent=forms.Read(http.Request.Headers["X-Chat-Token"],context.Account(),"chat");
                if(intent.OrderId!=id)return Results.BadRequest();
                if(action=="draft")return Results.Json(await client.ChatRequestAsync<ChatDraft>(id,"/draft",HttpMethod.Get));
                if(action=="orders")return Results.Json(await client.ChatRequestAsync<ChatOrder[]>(id,"/orders",HttpMethod.Get));
                if(action!="state")return Results.NotFound();
                var snapshot=await client.ChatRequestAsync<ChatSnapshot>(id,before.HasValue?$"?before={before.Value}":"",HttpMethod.Get);
                var files=snapshot.Messages.SelectMany(m=>m.Attachments).ToDictionary(f=>f.Id,f=>"/messages/attachments/"+f.Id+"?token="+Uri.EscapeDataString(forms.Protect(context.Account(),"message-attachment",order:f.Id)));
                return Results.Json(new{snapshot,files});
            }catch(WebWorkspaceException e){return Results.Problem(detail:e.Message,statusCode:(int)e.Status);}
        }).RequireAuthorization();
        app.MapPost("/messages/chat-api/{id:guid}/{action}",async(Guid id,string action,HttpContext http,IAntiforgery anti,WebStoreClient client,WebStoreContext context,WebStoreForms forms)=>{
            try{
                await anti.ValidateRequestAsync(http);
                var intent=forms.Read(http.Request.Headers["X-Chat-Token"],context.Account(),"chat");
                if(intent.OrderId!=id)return Results.BadRequest();
                var input=await http.Request.ReadFromJsonAsync<JsonElement>(http.RequestAborted);
                T Read<T>()=>input.Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web))??throw new BadHttpRequestException("请求不完整。");
                return action switch{
                    "send"=>Results.Json(await client.ChatRequestAsync<bool>(id,"/messages",HttpMethod.Post,Read<ChatSend>())),
                    "draft"=>Results.Json(await client.ChatRequestAsync<ChatDraft>(id,"/draft",HttpMethod.Put,Read<ChatDraft>())),
                    "read"=>Results.Json(await client.ChatRequestAsync<bool>(id,"/read/"+input.GetProperty("through").GetInt64(),HttpMethod.Put)),
                    "recognize"=>Results.Json(await client.ChatRequestAsync<ChatAddressCandidate>(id,"/addresses/recognize",HttpMethod.Post,Read<ChatRecognize>())),
                    "edit"=>Results.Json(await client.ChatRequestAsync<ChatAddressCandidate>(id,"/addresses/"+input.GetProperty("candidate").GetGuid(),HttpMethod.Put,Read<ChatAddressEdit>())),
                    "apply"=>Results.Json(await client.ChatRequestAsync<ChatAddressApplied>(id,"/addresses/"+input.GetProperty("candidate").GetGuid()+"/apply",HttpMethod.Post,Read<ChatAddressApply>())),
                    _=>Results.NotFound()
                };
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请刷新后重试。");}
            catch(WebWorkspaceException e){return Results.Problem(detail:e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(e is JsonException or BadHttpRequestException or InvalidOperationException){return Results.BadRequest("请求格式不正确。");}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(29*1024*1024));
    }

    private static async Task<object> WebContactCardAsync(WebStoreClient client,HttpContext http)
    {
        var card = await client.ContactCommandAsync<ContactCode>("card");
        var links=WebContactInvitationLinks.Create(http.RequestServices.GetRequiredService<IConfiguration>(),new Uri(http.Request.Scheme+"://"+http.Request.Host+"/"),card);
        var png = QRCoder.PngByteQRCodeHelper.GetQRCode(links.Share, QRCoder.QRCodeGenerator.ECCLevel.M, 6);
        return new {card.Code, card.Name, card.ExpiresOnUtc,InviteUrl=links.Share,PreviewUrl=links.Preview, Qr = "data:image/png;base64," + Convert.ToBase64String(png)};
    }
}
