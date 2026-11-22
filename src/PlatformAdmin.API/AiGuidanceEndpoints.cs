using System.Security.Claims;
using eShop.Platform.AI;
using eShop.Shop.API;

namespace eShop.PlatformAdmin.API;

internal static class AiGuidanceEndpoints
{
    internal static void AddShopAiGuidance(this WebApplicationBuilder builder)
    {
#pragma warning disable EXTEXP0001
        builder.Services.AddHttpClient("ShopAiGuidance",c=>c.Timeout=TimeSpan.FromSeconds(60)).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
        builder.Services.AddScoped<IOpeningAiContextReader,OpeningAiContextReader>();
        builder.Services.AddScoped<AiGuidanceModel>();builder.Services.AddScoped<AiGuidanceLedger>();builder.Services.AddScoped<OpeningAiGuidance>();
    }
    internal static void MapShopAiGuidance(this WebApplication app)
    {
        var group=app.MapGroup("/api/shop-ai/{shopId:int}").RequireAuthorization();
        group.MapPost("/opening",async Task<IResult>(int shopId,OpeningAiQuestion input,HttpContext c,OpeningAiGuidance guidance)=>
            await Execute(c,async actor=>Results.Ok(await guidance.AskAsync(shopId,actor,input,c.RequestAborted))));
        group.MapGet("/usage",async Task<IResult>(int shopId,HttpContext c,IOpeningAiContextReader reader,AiGuidanceLedger ledger)=>
            await Execute(c,async actor=>{await reader.AuthorizeAsync(shopId,actor,c.RequestAborted);return Results.Ok(await ledger.UsageAsync(shopId,c.RequestAborted));}));
    }
    private static async Task<IResult> Execute(HttpContext c,Func<Guid,Task<IResult>> work)
    {
        c.Response.Headers.CacheControl="no-store";
        if(!Guid.TryParse(c.User.FindFirstValue("global_person_id"),out var actor)||actor==Guid.Empty)return Results.Forbid();
        try{return await work(actor);}
        catch(AiGuidanceException e){return Results.Problem(detail:e.Message,statusCode:e.Status,type:"ai_guidance_unavailable");}
        catch(ShopOperationException e){return Results.Problem(detail:e.Message,statusCode:e.StatusCode,type:e.Type);}
        catch(ShopRegistrationException e){return Results.Problem(detail:e.Message,statusCode:e.StatusCode,type:"ai_guidance_shop_unavailable");}
        catch(InvalidOperationException){return Results.Problem(detail:"AI 接入配置无效，请联系平台核对。",statusCode:503,type:"ai_guidance_unavailable");}
    }
}
