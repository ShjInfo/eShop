using System.Security.Claims;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace eShop.PlatformAdmin.API;

public static class ShopBusinessHoursEndpoints
{
    public static void MapShopBusinessHours(this WebApplication app)
    {
        var routes = app.MapGroup("/api/shops/{id:int}/business-hours");
        routes.AddEndpointFilter(async (request, next) =>
        {
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(request); }
            catch (ShopRegistrationException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
            catch (ArgumentException ex) { return Results.Problem(ex.Message, statusCode: 400); }
        });
        routes.MapGet("", async (int id, PlatformAdminRepository repo, CancellationToken ct) =>
            await repo.BusinessStatusAsync(id, true, ct) is { } status ? Results.Ok(status) : Results.NotFound()).AllowAnonymous();
        var settings = routes.MapGroup("/settings").RequireAuthorization("ShopApplicant");
        settings.AddEndpointFilter(async (request, next) =>
        {
            var c = request.HttpContext;
            if (await PlatformMessageAccess.CheckAsync(c) is { } denied) return denied;
            var id = int.Parse(c.Request.RouteValues["id"]!.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
            var repo = c.RequestServices.GetRequiredService<PlatformAdminRepository>();
            var auth = c.RequestServices.GetRequiredService<IAuthorizationService>();
            if (!(await auth.AuthorizeAsync(c.User, await repo.GetShopOwnershipAsync(id, c.RequestAborted), OwnershipRequirement.Shop)).Succeeded)
                return Results.Forbid();
            return await next(request);
        });
        settings.MapGet("", async (int id, PlatformAdminRepository repo, CancellationToken ct) =>
            await repo.BusinessStatusAsync(id, false, ct) is { } status ? Results.Ok(status.Hours) : Results.NotFound());
        settings.MapPut("", async (int id, ShopBusinessHours input, HttpContext c, PlatformAdminRepository repo, CancellationToken ct) =>
            Results.Ok(await repo.SaveBusinessHoursAsync(id, input,
                Guid.Parse(c.User.FindFirstValue("global_person_id")!),
                c.User.FindFirstValue("sub") ?? c.User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct)))
            .WithMetadata(new RequestSizeLimitAttribute(128 * 1024));
    }
}
