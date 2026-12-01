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
        builder.Services.AddScoped<PersonalLedgerAiGuidance>();
        builder.Services.AddSingleton<LedgerRecognitionRuleStore>();
        builder.Services.AddSingleton<LedgerRecognitionReceipts>();
        builder.Services.AddScoped<ILedgerRecognitionUsage, LedgerRecognitionUsage>();
        builder.Services.AddScoped<LedgerRecognitionService>();
    }
    internal static void MapShopAiGuidance(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api/personal-ledger-recognition"))
            {
                var limit = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
                if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = 32 * 1024;
                if (context.Request.ContentLength > 32 * 1024) { context.Response.StatusCode = 413; return; }
            }
            await next();
        });
        var recognition = app.MapGroup("/api/personal-ledger-recognition").RequireAuthorization();
        recognition.MapGet("/privacy", (HttpContext c, LedgerRecognitionService service) => Execute(c, _ => Task.FromResult<IResult>(Results.Ok(service.Privacy()))));
        recognition.MapPost("", (LedgerRecognitionRequest input, HttpContext c, LedgerRecognitionService service) => Execute(c, async actor =>
            c.User.IsInRole("Guests") ? Results.Forbid() : Results.Ok(await service.RecognizeAsync(actor, input, c.RequestAborted))));
        recognition.MapPost("/contributions", (LedgerRuleContribution input, HttpContext c, LedgerRecognitionService service) => Execute(c, async actor =>
            c.User.IsInRole("Guests") ? Results.Forbid() : Results.Ok(await service.ContributeAsync(actor, input, c.RequestAborted))));
        recognition.MapGet("/rules", (HttpContext c, PlatformAdminRepository repository, LedgerRecognitionRuleStore store) => Execute(c, async actor =>
            !await repository.IsPlatformAdminAsync(actor, c.RequestAborted) ? Results.Forbid() : Results.Ok(await store.ListAsync(c.RequestAborted))));
        recognition.MapPost("/rules/{id}/review", (string id, LedgerRuleReview input, HttpContext c, PlatformAdminRepository repository, LedgerRecognitionRuleStore store) => Execute(c, async actor =>
            !await repository.IsPlatformAdminAsync(actor, c.RequestAborted) ? Results.Forbid() : Results.Ok(await store.ReviewAsync(actor, id, input, c.RequestAborted))));
        app.MapPost("/api/personal-ledger-ai", async Task<IResult>(PersonalLedgerAiQuestion input, HttpContext c, PersonalLedgerAiGuidance guidance) =>
        {
            if(c.User.IsInRole("Guests"))return Results.Forbid();
            return await Execute(c, async actor => Results.Ok(await guidance.AskAsync(actor,input,c.RequestAborted)));
        }).RequireAuthorization();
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
        catch(FormatException e){return Results.Problem(detail:e.Message,statusCode:400,type:"ledger_recognition_invalid");}
        catch(AiGuidanceException e){return Results.Problem(detail:e.Message,statusCode:e.Status,type:"ai_guidance_unavailable");}
        catch(ShopOperationException e){return Results.Problem(detail:e.Message,statusCode:e.StatusCode,type:e.Type);}
        catch(ShopRegistrationException e){return Results.Problem(detail:e.Message,statusCode:e.StatusCode,type:"ai_guidance_shop_unavailable");}
        catch(InvalidOperationException){return Results.Problem(detail:"AI 接入配置无效，请联系平台核对。",statusCode:503,type:"ai_guidance_unavailable");}
    }
}
