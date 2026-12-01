using System.Security.Claims;
using eShop.Platform.Finance;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class FinancialServiceEndpoints
{
    internal static void AddFinancialServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddScoped<IFinancialServiceContext,FinancialServiceContext>();
        builder.Services.AddScoped<FinancialServices>();
        builder.Services.AddScoped<IShopVoucherCorrectionControl,PlatformVoucherCorrectionControl>();
        builder.Services.AddScoped<IShopOpeningBridgeAudit,PlatformOpeningBridgeAudit>();
    }
    internal static void MapFinancialServices(this WebApplication app)
    {
        var root=app.MapGroup("/api/financial-services").RequireAuthorization("ShopApplicant");
        root.MapGet("/advisors",(HttpContext c,FinancialServices service)=>Execute(c,_=>service.Advisors(c.RequestAborted)));
        root.MapPut("/advisors",(HttpContext c,FinancialAdvisorRegistration input,FinancialServices service)=>Execute(c,a=>service.Register(a,input,c.RequestAborted))).RequireAuthorization("PlatformAdmin");
        root.MapGet("/shops/{shop:int}",(int shop,HttpContext c,FinancialServices service)=>Execute(c,a=>service.List(shop,a,c.RequestAborted)));
        root.MapPost("/shops/{shop:int}",(int shop,FinancialServiceCreate input,HttpContext c,FinancialServices service)=>Execute(c,a=>service.Create(shop,a,input,c.RequestAborted)));
        root.MapPost("/shops/{shop:int}/{id:guid}/grant",(int shop,Guid id,FinancialServiceGrantRequest input,HttpContext c,FinancialServices service)=>Execute(c,a=>service.Grant(shop,id,a,input,c.RequestAborted)));
        foreach(var action in new[]{"revoke","acknowledge","close"})
        {
            var command=action;
            root.MapPost("/shops/{shop:int}/{id:guid}/"+command,(int shop,Guid id,FinancialServiceVersion input,HttpContext c,FinancialServices service)=>Execute(c,a=>service.OwnerAction(shop,id,a,input.Version,command,c.RequestAborted)));
        }
        root.MapGet("/inbox",(HttpContext c,FinancialServices service)=>Execute(c,a=>service.Inbox(a,c.RequestAborted)));
        root.MapGet("/cases/{id:guid}/material",(Guid id,HttpContext c,FinancialServices service)=>Execute(c,a=>service.Material(id,a,c.RequestAborted)));
        root.MapGet("/cases/{id:guid}/documents/{document:guid}",(Guid id,Guid document,HttpContext c,FinancialServices service)=>Execute(c,a=>service.Document(id,document,a,c.RequestAborted)));
        root.MapPost("/cases/{id:guid}/advice",(Guid id,FinancialServiceAdviceRequest input,HttpContext c,FinancialServices service)=>Execute(c,a=>service.Advise(id,a,input,c.RequestAborted)));
        root.MapPost("/cases/{id:guid}/review",(Guid id,FinancialServiceReviewRequest input,HttpContext c,FinancialServices service)=>Execute(c,a=>service.Review(id,a,input,c.RequestAborted)));
    }
    private static async Task<IResult> Execute<T>(HttpContext c,Func<Guid,Task<T>> action)
    {
        c.Response.Headers.CacheControl="no-store";
        if(!Guid.TryParse(c.User.FindFirstValue("global_person_id"),out var actor)||actor==Guid.Empty)return Results.Forbid();
        try{return Results.Ok(await action(actor));}
        catch(ShopOperationException e){return Results.Problem(detail:e.Message,statusCode:e.StatusCode,type:e.Type);}
        catch(ShopRegistrationException e){return Results.Problem(detail:e.Message,statusCode:e.StatusCode,type:"financial_service_unavailable");}
        catch(NpgsqlException){return Results.Problem(detail:"财务服务暂不可用，请稍后重试。",statusCode:503,type:"financial_service_unavailable");}
    }
}
