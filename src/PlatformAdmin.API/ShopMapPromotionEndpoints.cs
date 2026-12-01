using System.Security.Claims;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
namespace eShop.PlatformAdmin.API;

public static class ShopMapPromotionEndpoints
{
    public static void MapShopMapPromotion(this WebApplication app)
    {
        var routes = app.MapGroup("/api/shops/{id:int}/map-promotion");
        routes.AddEndpointFilter(async (request, next) =>
        {
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            request.HttpContext.Response.Headers.XContentTypeOptions = "nosniff";
            try { return await next(request); }
            catch (ShopRegistrationException error) { return Results.Problem(error.Message, statusCode: error.StatusCode); }
        });
        routes.MapGet("", async (int id, HostedShopRuntime runtime, PlatformAdminRepository platform, CancellationToken ct) =>
        {
            var settings=await platform.ReadMapPromotionSettingsAsync(id,ct);
            if(!settings.ActiveAt(DateTimeOffset.UtcNow))return Results.NoContent();
            var catalog=await runtime.OpenAsync(id,ct);
            var promotion=await catalog.ReadMapPromotionAsync(settings.ProductId,ct);
            if(promotion is not null&&await catalog.ReadActiveDesignImageAsync("promotion",settings.ProductId,ct) is not null)promotion=promotion with{HasImage=true};
            return promotion is null ? Results.NoContent() : Results.Ok(promotion with{Title=settings.Title,Description=settings.Description,EndsAt=settings.EndsAt<promotion.EndsAt?settings.EndsAt:promotion.EndsAt});
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
        routes.MapGet("/image/{product:int}", async (int id, int product, HostedShopRuntime runtime, PlatformAdminRepository platform, CancellationToken ct) =>
        {
            var settings=await platform.ReadMapPromotionSettingsAsync(id,ct);
            if(!settings.ActiveAt(DateTimeOffset.UtcNow)||settings.ProductId!=product)return Results.NotFound();
            var catalog=await runtime.OpenAsync(id,ct);
            if(await catalog.ReadMapPromotionAsync(product,ct) is not null&&await catalog.ReadActiveDesignImageAsync("promotion",product,ct) is {} design)return Results.Bytes(design.Bytes,design.MimeType);
            return await catalog.ReadMapPromotionImageAsync(product,ct) is {} image ? Results.File(image.Path,image.MimeType) : Results.NotFound();
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
        var edit=routes.MapGroup("/settings").RequireAuthorization("ShopApplicant");
        edit.AddEndpointFilter(async(request,next)=>
        {
            var c=request.HttpContext;
            if(await PlatformMessageAccess.CheckAsync(c) is {} denied)return denied;
            var id=int.Parse(c.Request.RouteValues["id"]!.ToString()!);
            var repo=c.RequestServices.GetRequiredService<PlatformAdminRepository>();
            var auth=c.RequestServices.GetRequiredService<IAuthorizationService>();
            if(!(await auth.AuthorizeAsync(c.User,await repo.GetShopOwnershipAsync(id,c.RequestAborted),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
            return await next(request);
        });
        edit.MapGet("",(int id,PlatformAdminRepository repo,CancellationToken ct)=>repo.ReadMapPromotionSettingsAsync(id,ct));
        edit.MapGet("/card-style",(int id,PlatformAdminRepository repo,CancellationToken ct)=>repo.ReadCardStyleAsync(id,ct));
        edit.MapPut("/card-style",async(int id,eShop.ShopCards.ShopCardStyle input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Results.Ok(await repo.SaveCardStyleAsync(id,input,Guid.Parse(c.User.FindFirstValue("global_person_id")!),ct)));
        edit.MapGet("/products",async(int id,HostedShopRuntime runtime,CancellationToken ct)=>Results.Ok(await(await runtime.OpenAsync(id,ct)).ReadMapPromotionProductsAsync(null,ct)));
        edit.MapPut("",async(int id,ShopMapPromotionSettings input,HttpContext c,PlatformAdminRepository platform,HostedShopRuntime runtime,CancellationToken ct)=>
        {
            return Results.Ok(await platform.SaveMapPromotionSettingsAsync(id,input,Guid.Parse(c.User.FindFirstValue("global_person_id")!),
                c.User.FindFirstValue("sub")??c.User.FindFirstValue(ClaimTypes.NameIdentifier)!,runtime,ct));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16*1024));
    }
}
