using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using eShop.Shop.API;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using eShop.Chat;

namespace eShop.WebApp.Services.Commerce;

internal static class RentalParticipantEndpoints
{
    public static void MapRentalParticipantSimulation(this WebApplication app)
    {
        MapParticipantOrder(app.MapGroup("/demo/rental-orders/{key:guid}").RequireAuthorization());
        MapParticipantOrder(app.MapGroup("/user/orders/{orderShop:int}/{key:guid}/rental").RequireAuthorization());
        app.MapGet("/api/isolated-rental/{shop:int}/{key:guid}/witness-context",ReadNativeWitnessContextAsync).AllowAnonymous();
        app.MapGet("/user/orders/find-rental",async(int shop,Guid order,HttpContext http,IConfiguration configuration,
            IWebHostEnvironment environment,WebStoreContext context,WebWorkspaceContext workspace,WebStoreClient client)=>
        {
            var store=RentalSimulationStore.Open(configuration,environment);
            if(store?.Accounts is not {PlatformWitnessRequired:true} accounts||shop!=accounts.ShopId)return Results.NotFound();
            try
            {
                var actor=await RentalActor.ReadAsync(accounts,http,context,workspace,client);
                await store.GetParticipantOrderAsync(order,actor,http.RequestAborted);
                return Results.LocalRedirect(OrderWitnessRoutes.Rental(shop,order));
            }
            catch(WebWorkspaceException error){return Results.StatusCode((int)error.Status);}
            catch(Exception error)when(Unavailable(error)){return Results.StatusCode(503);}
        }).RequireAuthorization();
        MapSandboxCallbacks(app);
    }

    private static async Task<IResult> ReadNativeWitnessContextAsync(int shop,Guid key,HttpContext http,
        IConfiguration configuration,IWebHostEnvironment environment,IHttpClientFactory clients)
    {
        http.Response.Headers.CacheControl="no-store";
        var store=RentalSimulationStore.Open(configuration,environment);
        if(store?.Accounts is not {PlatformWitnessRequired:true} accounts||shop!=accounts.ShopId)return Results.NotFound();
        if(!AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization,out var header)||
            !header.Scheme.Equals("Bearer",StringComparison.OrdinalIgnoreCase)||string.IsNullOrWhiteSpace(header.Parameter))
            return Results.Unauthorized();
        try
        {
            // The platform validates the access token and resolves only an accepted counterpart of its authenticated subject.
            using var request=new HttpRequestMessage(HttpMethod.Post,"api/messages/chats/contacts/order-parties")
            {
                Content=JsonContent.Create(new OrderWitnessContactQuery(accounts.Customer,accounts.Merchant))
            };
            request.Headers.Authorization=header;
            using var reply=await clients.CreateClient("WebCommerce").SendAsync(request,http.RequestAborted);
            if(!reply.IsSuccessStatusCode)return Results.StatusCode(reply.StatusCode is HttpStatusCode.Unauthorized or
                HttpStatusCode.Forbidden or HttpStatusCode.NotFound ? (int)reply.StatusCode : 503);
            var contact=await reply.Content.ReadFromJsonAsync<OrderWitnessContact>(cancellationToken:http.RequestAborted);
            if(contact is null||accounts.Role(contact.Subject) is not (RentalRole.Customer or RentalRole.Merchant))return Results.NotFound();
            var order=await store.GetParticipantOrderAsync(key,new(contact.Subject,accounts.Role(contact.Subject)!.Value),http.RequestAborted);
            return RentalSimulationStore.OrderWitnessScopeFor(order) is { } scope
                ? Results.Ok(new OrderWitnessContext(scope,contact.Contact,RentalSimulationStore.WitnessedReturnTerms(order))) : Results.NotFound();
        }
        catch(WebWorkspaceException error){return Results.StatusCode((int)error.Status);}
        catch(Exception error)when(Unavailable(error)){return Results.StatusCode(503);}
    }

    private static bool ValidShop(HttpContext http,RentalParticipants accounts) =>
        !http.Request.RouteValues.TryGetValue("orderShop",out var shop) ||
        accounts.PlatformWitnessRequired&&int.TryParse(shop?.ToString(),out var id)&&id==accounts.ShopId;

    private static void MapParticipantOrder(RouteGroupBuilder group)
    {
        group.MapPost("/actions",async(Guid key,HttpContext http,IAntiforgery antiforgery,IConfiguration configuration,
            IWebHostEnvironment environment,WebStoreContext context,WebWorkspaceContext workspace,WebStoreClient client)=>
        {
            http.Response.Headers.CacheControl="no-store";
            var store=RentalSimulationStore.Open(configuration,environment);
            if(store?.Accounts is not {} accounts||!ValidShop(http,accounts))return Results.NotFound();
            if(!http.Request.HasFormContentType)return Results.BadRequest();
            try
            {
                var actor=await RentalActor.ReadAsync(accounts,http,context,workspace,client);
                await antiforgery.ValidateRequestAsync(http);
                var form=await http.Request.ReadFormAsync(http.RequestAborted);
                if(form["Action"].Count!=1||!Enum.TryParse<RentalParticipantAction>(form["Action"],out var action)
                    ||!Enum.IsDefined(action)||!int.TryParse(form["Revision"],out var revision))
                    return Results.BadRequest("无法识别模拟操作。");
                Guid? checklist=Guid.TryParse(form["Checklist"],out var id)?id:null;
                var evidence=action is RentalParticipantAction.UploadEvidence or RentalParticipantAction.UploadRepairEvidence
                    ?await RentalEvidence.ReadAsync(form.Files.GetFile("Evidence"),actor.Subject,
                        action==RentalParticipantAction.UploadRepairEvidence,http.RequestAborted):null;
                OrderWitnessProof? proof=null;
                if(action==RentalParticipantAction.UseOrderWitness)
                {
                    if(actor.Role is not (RentalRole.Customer or RentalRole.Merchant))return Results.Forbid();
                    var current=await store.GetParticipantOrderAsync(key,actor,http.RequestAborted);
                    if(RentalSimulationStore.OrderWitnessScopeFor(current) is not {} scope||
                        !Guid.TryParse(form["WitnessContact"],out var contact)||!Guid.TryParse(form["WitnessExcerpt"],out var excerpt)
                        ||!Guid.TryParse(form["WitnessContract"],out var contract))
                        return Results.Problem("请填写本单双方已确认的见证编号。",statusCode:409);
                    proof=await client.OrderWitnessAsync(contact,new(scope,excerpt,contract));
                }
                var order=await store.ApplyParticipantAsync(key,actor,revision,action,checklist,evidence,form["Reason"].ToString(),http.RequestAborted,proof);
                await store.DispatchSandboxAsync(order,http.RequestAborted);
                return Results.LocalRedirect(http.Request.RouteValues.ContainsKey("orderShop")
                    ? OrderWitnessRoutes.Rental(accounts.ShopId,key) : $"/demo/rental-orders/{key:D}");
            }
            catch(AntiforgeryValidationException){return Results.BadRequest("账号或会话已切换，请重新打开订单。");}
            catch(InvalidDataException){return Results.BadRequest("凭据表单无效或超过大小限制。");}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(Unavailable(e))
            {return Results.Problem("隔离存储或沙箱暂不可用，请返回订单核对状态后重试。",statusCode:503);}
        }).WithMetadata(new RequestSizeLimitAttribute(80*1024),new RequestFormLimitsAttribute {MultipartBodyLengthLimit=RentalEvidence.Limit});

        group.MapGet("/evidence/{id:guid}",async(Guid key,Guid id,HttpContext http,IConfiguration configuration,
            IWebHostEnvironment environment,WebStoreContext context,WebWorkspaceContext workspace,WebStoreClient client)=>
        {
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            var store=RentalSimulationStore.Open(configuration,environment);
            if(store?.Accounts is not {} accounts||!ValidShop(http,accounts))return Results.NotFound();
            try
            {
                var actor=await RentalActor.ReadAsync(accounts,http,context,workspace,client);
                var order=await store.GetParticipantOrderAsync(key,actor,http.RequestAborted);
                var file=(order.HandoverChecklist?.Evidence??[]).Concat(order.ReturnChecklist?.Evidence??[]).SingleOrDefault(x=>x.Id==id);
                if(file is null&&order.Cancellation is {Evidence:{} witness} cancellation
                   &&witness.Id==id&&(actor.Role!=RentalRole.Reviewer||cancellation.AgreementId is not null))
                    file=witness;
                return file is null?Results.NotFound():Results.File(await store.EvidenceBytesAsync(key,file,http.RequestAborted),file.MediaType,file.FileName);
            }
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
            catch(Exception e)when(Unavailable(e)){return Results.StatusCode(503);}
        });
    }

    private static void MapSandboxCallbacks(WebApplication app)
    {
        app.MapPost("/api/hosted-shops/{shopId:int}/api/shop/stock-payments/callback",
            (int shopId,HttpContext http,IConfiguration configuration,IWebHostEnvironment environment)=>
                SandboxCallbackAsync<RentalSandboxCharge>(http,configuration,environment,
                    "shop-stock-payment-v1","X-Stock-Payment-Timestamp","X-Stock-Payment-Signature",
                    async(store,payload,envelope)=>Results.Ok(new {status=await store.ApplySandboxPaymentAsync(shopId,payload,envelope,http.RequestAborted)})))
            .AllowAnonymous();
        app.MapPost("/api/hosted-shops/{shopId:int}/api/shop/refunds/callback",
            (int shopId,HttpContext http,IConfiguration configuration,IWebHostEnvironment environment)=>
                SandboxCallbackAsync<ShopRefundConfirmation>(http,configuration,environment,
                    "shop-refund-v1",ShopRefundSignature.TimestampHeader,ShopRefundSignature.SignatureHeader,
                    async(store,payload,envelope)=>Results.Ok(new {applied=await store.ApplySandboxRefundAsync(shopId,payload,envelope,http.RequestAborted)})))
            .AllowAnonymous();
    }

    private static async Task<IResult> SandboxCallbackAsync<T>(HttpContext http,IConfiguration configuration,IWebHostEnvironment environment,
        string domain,string timestampHeader,string signatureHeader,Func<RentalSimulationStore,T,PaymentWebhookEnvelope,Task<IResult>> apply) where T:class
    {
        http.Response.Headers.CacheControl="no-store";
        if(http.Connection.RemoteIpAddress is not {} source||!IPAddress.IsLoopback(source))return Results.NotFound();
        var store=RentalSimulationStore.Open(configuration,environment);
        if(store?.Sandbox is not {AlipayTest:false,CallbackSecret:{} secret})return Results.NotFound();
        try
        {
            var (trusted,payload,envelope)=await ShopRefundSignature.ReadCallbackAsync<T>(http.Request,
                secret,domain,timestampHeader,signatureHeader,http.RequestAborted,useEnvelope:true,requireEnvelope:true);
            if(!trusted||envelope is null)return Results.Unauthorized();
            if(payload is null)return Results.BadRequest();
            return await apply(store,payload,envelope);
        }
        catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
        catch(Exception e)when(Unavailable(e)){return Results.StatusCode(503);}
    }

    internal static bool Unavailable(Exception error)=>
        error is IOException or NpgsqlException or CryptographicException or HttpRequestException or TaskCanceledException or JsonException;
}
