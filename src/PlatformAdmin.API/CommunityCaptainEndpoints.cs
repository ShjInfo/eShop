using eShop.Community;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class CommunityCaptainEndpoints
{
    internal static void MapCommunityCaptains(this WebApplication app)
    {
        var root = app.MapGroup("/api/community-captains").RequireAuthorization();
        root.MapGet("", (HttpContext c, CommunityCaptainService service) => Run(c, () => service.Read(c.User, c.RequestAborted)));
        root.MapGet("/access", (HttpContext c, CommunityCaptainService service) => Run(c, () => service.Access(c.User,c.RequestAborted)));
        root.MapGet("/map-promotions",(HttpContext c,CommunityCaptainService service)=>Run(c,()=>service.MapPromotionReviews(c.User,c.RequestAborted)));
        root.MapGet("/districts/{id:guid}/map-promotions/{shop:int}/activities",(Guid id,int shop,HttpContext c,CommunityCaptainService service,HostedShopRuntime runtime)=>Run(c,async()=>
        {
            await service.AuthorizeMapPromotionShop(c.User,id,shop,c.RequestAborted);
            var catalog=await runtime.OpenAsync(shop,c.RequestAborted);
            var offers=await catalog.ReadMapPromotionProductsAsync(null,c.RequestAborted);
            var discovery=await catalog.ReadLocalDiscoveryAsync(c.RequestAborted);
            return new {ShopId=shop,CurrencyCode=discovery.CurrencyCode,Offers=offers,Lotteries=discovery.Items.Where(item=>item.Lottery).ToArray()};
        }));
        root.MapGet("/districts/{id:guid}/map-promotions/{shop:int}/image/{product:int}",async(Guid id,int shop,int product,HttpContext c,CommunityCaptainService service,HostedShopRuntime runtime)=>
        {
            c.Response.Headers.CacheControl="no-store";c.Response.Headers.XContentTypeOptions="nosniff";
            try{
                await service.AuthorizeMapPromotionShop(c.User,id,shop,c.RequestAborted);
                var image=await(await runtime.OpenAsync(shop,c.RequestAborted)).GetImageAsync(product,c.RequestAborted);
                return image is not null&&image.MimeType is "image/png" or "image/jpeg" or "image/webp" ? Results.File(image.Path,image.MimeType) : Results.NotFound();
            }
            catch(ShopRegistrationException error){return Results.Problem(error.Message,statusCode:error.StatusCode);}
        });
        root.MapPost("/candidates/resolve",(CommunityCommand input,HttpContext c,CommunityCaptainService service)=>Run(c,()=>service.ResolveCandidate(c,input,c.RequestAborted)));
        root.MapGet("/customer-service", (HttpContext c, CommunityCaptainService service) => Run(c, () => service.ServiceRead(c.User, c.RequestAborted, customerPilot: true)));
        root.MapPost("/customer-service/{id:guid}", (Guid id, CommunityCommand input, HttpContext c, CommunityCaptainService service) => Run(c, () => service.ServiceCommand(c.User, id, input, c.RequestAborted, customerPilot: true)));
        root.MapGet("/service", (HttpContext c, CommunityCaptainService service) => Run(c, () => service.ServiceRead(c.User, c.RequestAborted)));
        root.MapPost("/service/{id:guid}", (Guid id, CommunityCommand input, HttpContext c, CommunityCaptainService service) => Run(c, () => service.ServiceCommand(c.User, id, input, c.RequestAborted)));
        root.MapGet("/districts/{id:guid}/files/{file:guid}", (Guid id, Guid file, HttpContext c, CommunityCaptainService service) => Run(c, () => service.File(c.User,id,file,c.RequestAborted)));
        root.MapPost("/districts", (CommunityCommand input, HttpContext c, CommunityCaptainService service) => Run(c, () => service.Create(c.User, input, c.RequestAborted)));
        root.MapGet("/districts/{id:guid}/center-suggestion", (Guid id,HttpContext c,CommunityCaptainService service) => Run(c,()=>service.SuggestCenter(c.User,id,c.RequestAborted)));
        root.MapPost("/districts/{id:guid}/commands", (Guid id, CommunityCommand input, HttpContext c, CommunityCaptainService service) => Run(c, () => service.Command(c.User, id, input, c.RequestAborted)));
    }
    private static async Task<IResult> Run<T>(HttpContext context, Func<Task<T>> action)
    {
        context.Response.Headers.CacheControl = "no-store";
        try { return Results.Ok(await action()); }
        catch (ShopRegistrationException e) { return Results.Problem(detail: e.Message, statusCode: e.StatusCode); }
        catch (NpgsqlException) { return Results.Problem(detail: "团长工作台暂不可用，请稍后重试。", statusCode: 503); }
        catch (HttpRequestException) { return Results.Problem(detail: "执行服务暂不可用，请刷新核对结果后重试。", statusCode: 503); }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested) { return Results.Problem(detail: "执行服务超时，请刷新核对结果后重试。", statusCode: 503); }
    }
}
