using System.Security.Claims;
using eShop.LocalCommerce;

namespace eShop.PlatformAdmin.API;

internal static class LocalListingEndpoints
{
    internal static void MapLocalListings(this IEndpointRouteBuilder routes)
    {
        var listings = routes.MapGroup("/api/local-listings")
            .AddEndpointFilter(async (invocation, next) =>
            {
                var context = invocation.HttpContext;
                context.Response.Headers.CacheControl = "no-store";
                if (!context.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("LocalCommerce:ListingsEnabled"))
                    return Results.NotFound();
                try { return await next(invocation); }
                catch (ShopRegistrationException error)
                {
                    return Results.Problem(error.Message, statusCode: error.StatusCode);
                }
            });

        listings.MapGet("/availability", () => Results.Ok(true)).AllowAnonymous().RequireRateLimiting("public-nearby");
        listings.MapGet("", async (string? region, string? category, int? page, LocalListings store, CancellationToken ct) =>
            Results.Ok(await store.ListAsync(null, region, category, page ?? 0, ct)))
            .AllowAnonymous().RequireRateLimiting("public-nearby");
        listings.MapGet("/{id:guid}", async (Guid id, LocalListings store, CancellationToken ct) =>
            await store.ReadPublicAsync(id, ct) is { } item ? Results.Ok(item) : Results.NotFound())
            .AllowAnonymous().RequireRateLimiting("public-nearby");

        var publisher = listings.MapGroup("").RequireAuthorization("ShopApplicant");
        publisher.MapGet("/mine", async (int? page, HttpContext context, LocalListings store, PlatformAdminRepository repo, CancellationToken ct) =>
            Person(context) is { } actor && await repo.IsActivePersonAsync(actor, ct)
                ? Results.Ok(await store.ListAsync(actor, null, null, page ?? 0, ct)) : Results.Forbid());
        publisher.MapPost("", async (LocalListingInput input, HttpContext context, LocalListings store, CancellationToken ct) =>
        {
            if (Person(context) is not { } actor || Actor(context) is not { Length: > 0 } subject) return Results.Forbid();
            var published = await store.PublishAsync(actor, subject, input, ct);
            return Results.Created($"/api/local-listings/{published.Id}", published);
        });
        publisher.MapPost("/{id:guid}/contact", async (Guid id, HttpContext context, TimeProvider clock,
            PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (Person(context) is not { } person || Actor(context) is not { Length: > 0 } actor)
                return Results.Forbid();
            if (await PlatformMessageAccess.CheckAsync(context) is { } denied) return denied;
            return Results.Ok(await repo.RequestListingContactAsync(id, actor, person,
                context.User.FindFirst("preferred_username")?.Value ?? "街商汇会员", clock.GetUtcNow(), context, ct));
        }).RequireRateLimiting("public-nearby");
        publisher.MapPost("/{id:guid}/withdraw", async (Guid id, HttpContext context, LocalListings store, PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (Person(context) is not { } actor || !await repo.IsActivePersonAsync(actor, ct)) return Results.Forbid();
            return await store.WithdrawAsync(actor, id, ct) ? Results.NoContent() : Results.NotFound();
        });

        var review = listings.MapGroup("/authorizations").RequireAuthorization("PlatformAdmin");
        review.MapPost("", async (LocalListingAuthorizationInput input, HttpContext context, LocalListings store, PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (Person(context) is not { } actor || !await repo.IsPlatformAdminAsync(actor, ct)) return Results.Forbid();
            return Results.Ok(new { id = await store.GrantAsync(actor, input, ct) });
        });
        review.MapPost("/{id:guid}/revoke", async (Guid id, HttpContext context, LocalListings store, PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (Person(context) is not { } actor || !await repo.IsPlatformAdminAsync(actor, ct)) return Results.Forbid();
            return await store.RevokeAsync(actor, id, ct) ? Results.NoContent() : Results.NotFound();
        });
    }

    private static Guid? Person(HttpContext context) => Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var id)
        && id != Guid.Empty ? id : null;
    private static string? Actor(HttpContext context) =>
        context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
}
