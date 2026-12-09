using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace eShop.Shop.API;

public static class ShopStorefrontEndpoints
{
    public static void MapDirectStorefront(this WebApplication app)
    {
        static Task<ShopCatalogRepository> Repository(HttpContext c, CancellationToken _) =>
            Task.FromResult(c.RequestServices.GetRequiredService<ShopCatalogRepository>());
        var shop = app.MapGroup("/api/shop");
        shop.MapStorefrontRead(Repository);
        shop.MapStorefrontOwner(Repository);
    }

    public static void MapStorefrontRead(this IEndpointRouteBuilder routes,
        Func<HttpContext,CancellationToken,Task<ShopCatalogRepository>> repository)
    {
        var group = routes.MapGroup("/storefront").AllowAnonymous();
        group.MapGet("", async Task<IResult> (HttpContext c) => await Run(c, async ct =>
            Results.Ok(await (await repository(c, ct)).ReadStorefrontAsync(false, ct))));
        group.MapGet("/images/{key:guid}", async (HttpContext c, Guid key) => await Run(c, async ct =>
        {
            var result = await (await repository(c, ct)).ReadStorefrontImageAsync(key, false, ct);
            if (result is null) return Results.NotFound();
            c.Response.Headers.CacheControl = "public, max-age=300";
            return Results.File(result.Bytes, result.MimeType);
        }));
    }

    public static void MapStorefrontOwner(this IEndpointRouteBuilder routes,
        Func<HttpContext,CancellationToken,Task<ShopCatalogRepository>> repository)
    {
        var group = routes.MapGroup("/storefront/edit").RequireAuthorization();
        group.MapGet("/featured-products",async Task<IResult>(HttpContext c,string? search)=>await RunOwner(c,repository,async(repo,_,ct)=>
            Results.Ok(await repo.ReadFeaturedOptionsAsync(search,ct))));
        group.MapPut("/featured-products",async Task<IResult>(HttpContext c)=>await RunOwner(c,repository,async(repo,actor,ct)=>
            Results.Ok(await repo.SaveFeaturedProductsAsync(actor,await ShopProcurementEndpoints.BodyAsync<StorefrontFeaturedSave>(c,ct,"特色商品轮播"),ct))));
        group.MapGet("", async Task<IResult> (HttpContext c) => await RunOwner(c, repository, async (repo, _, ct) =>
            Results.Ok(await repo.ReadStorefrontAsync(true, ct))));
        group.MapPut("", async Task<IResult> (HttpContext c) => await RunOwner(c, repository, async (repo, actor, ct) =>
        {
            const int requestLimit = 6 * 1024 * 1024;
            if (c.Request.ContentLength > requestLimit) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (c.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = requestLimit;
            var input = await ShopProcurementEndpoints.BodyAsync<StorefrontSave>(c, ct, "店铺装修");
            return Results.Ok(await repo.SaveStorefrontAsync(actor, input, ct));
        }));
        group.MapGet("/images/{key:guid}", async (HttpContext c, Guid key) => await RunOwner(c, repository, async (repo, _, ct) =>
            await repo.ReadStorefrontImageAsync(key, true, ct) is {} image
                ? Results.File(image.Bytes, image.MimeType) : Results.NotFound()));
    }

    private static Task<IResult> RunOwner(HttpContext c, Func<HttpContext,CancellationToken,Task<ShopCatalogRepository>> repository,
        Func<ShopCatalogRepository,Guid,CancellationToken,Task<IResult>> action) => Run(c, async ct =>
    {
        if (!Guid.TryParse(c.User.FindFirst("global_person_id")?.Value, out var actor))
            return Results.Forbid();
        var repo = await repository(c, ct);
        var ownership = await repo.GetOwnershipAsync(ct);
        var authorization = c.RequestServices.GetRequiredService<IAuthorizationService>();
        if (!(await authorization.AuthorizeAsync(c.User, ownership, OwnershipRequirement.Shop)).Succeeded)
            return Results.Forbid();
        return await action(repo, actor, ct);
    });

    public static async Task<IResult> Run(HttpContext c, Func<CancellationToken,Task<IResult>> action)
    {
        c.Response.Headers.CacheControl = "no-store";
        c.Response.Headers.XContentTypeOptions = "nosniff";
        try { return await action(c.RequestAborted); }
        catch (ShopOperationException error) { return Results.Problem(error.Message,statusCode:error.StatusCode,type:error.Type); }
        catch (BadHttpRequestException error) { return Results.Problem(error.Message,statusCode:error.StatusCode); }
    }
}
