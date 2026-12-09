using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;

namespace eShop.Shop.API;

public static class ShopOwnerAuthorization
{
    private sealed record ShopOwnerRequired;

    public static RouteHandlerBuilder RequireShopOwner(this RouteHandlerBuilder endpoint)
        => endpoint.RequireAuthorization().WithMetadata(new ShopOwnerRequired());

    public static void UseShopOwnerAuthorization(this WebApplication app)
    {
        // Keep the whole administrative prefix closed, including future endpoints.
        // Other management routes opt into the same boundary using endpoint metadata.
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/api/platform")
                && context.GetEndpoint()?.Metadata.GetMetadata<ShopOwnerRequired>() is null)
            {
                await next(context);
                return;
            }

            if (context.User.Identity?.IsAuthenticated != true)
            {
                await Results.Unauthorized().ExecuteAsync(context);
                return;
            }

            var repository = context.RequestServices.GetRequiredService<ShopCatalogRepository>();
            var resource = await repository.GetOwnershipAsync(context.RequestAborted);
            var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
            if (!(await authorization.AuthorizeAsync(context.User, resource, OwnershipRequirement.Shop)).Succeeded)
            {
                await Results.Forbid().ExecuteAsync(context);
                return;
            }

            await next(context);
        });
    }
}
