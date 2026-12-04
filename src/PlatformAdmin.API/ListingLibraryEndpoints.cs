using eShop.Shop.API;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.Mvc;

namespace eShop.PlatformAdmin.API;

internal static class ListingLibraryEndpoints
{
    internal static void MapListingLibrary(this IEndpointRouteBuilder routes)
    {
        var existing = routes.MapGroup("/api/platform/listing-templates").RequireAuthorization("PlatformAdmin");
        existing.AddEndpointFilter(RequireAdministratorAsync);
        existing.MapGet("", async (ListingTemplateLibrary library, CancellationToken ct) =>
            (await library.VersionsAsync(ct)).GroupBy(row => row.Template.Code).Select(group =>
                ListingTemplateCatalog.MaintenanceView((group.FirstOrDefault(row => row.Status == "Published") ?? group.First()).Template)));
        existing.MapGet("/{code}", async (string code, ListingTemplateLibrary library, CancellationToken ct) =>
        {
            var rows = (await library.VersionsAsync(ct)).Where(row => row.Template.Code == code).ToArray();
            var row = rows.FirstOrDefault(item => item.Status == "Published") ?? rows.FirstOrDefault();
            return row is null ? Results.NotFound() : Results.Ok(ListingTemplateCatalog.MaintenanceView(row.Template, details: true));
        });

        var libraryRoutes = routes.MapGroup("/api/platform/listing-library").RequireAuthorization("PlatformAdmin");
        libraryRoutes.AddEndpointFilter(RequireAdministratorAsync);
        libraryRoutes.MapGet("", (ListingTemplateLibrary library, CancellationToken ct) => library.VersionsAsync(ct));
        libraryRoutes.MapGet("/{code}/{version:int}", (string code, int version, ListingTemplateLibrary library, CancellationToken ct) =>
            library.VersionAsync(code, version, ct));
        libraryRoutes.MapPost("/copy", (ListingLibraryCopy input, HttpContext context, ListingTemplateLibrary library, CancellationToken ct) =>
            library.CopyAsync(input, Actor(context), ct));
        libraryRoutes.MapPut("/{code}/{version:int}", (string code, int version, ListingLibraryEdit input,
            HttpContext context, ListingTemplateLibrary library, CancellationToken ct) => library.EditAsync(code, version, input, Actor(context), ct));
        libraryRoutes.MapPost("/{code}/{version:int}/state", (string code, int version, ListingLibraryChange input,
            HttpContext context, ListingTemplateLibrary library, CancellationToken ct) => library.ChangeAsync(code, version, input, Actor(context), ct));
        libraryRoutes.MapGet("/{code}/{version:int}/images/{key:guid}", async (string code, int version, Guid key,
            HttpContext context, ListingTemplateLibrary library, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return await library.ImageAsync(code, version, key, ct) is { } image
                ? Results.Bytes(image.Content, image.MimeType) : Results.NotFound();
        });
        libraryRoutes.MapPost("/{code}/{version:int}/images", async (string code, int version, long revision,
            HttpContext context, ListingTemplateLibrary library, CancellationToken ct) =>
        {
            byte[] bytes;
            try { bytes = await ShopCatalogRepository.ReadWithLimitAsync(context.Request.Body, ct, ListingGallery.ImageByteLimit); }
            catch (InvalidDataException) { return Results.BadRequest("每张示例图最多 10 MB。"); }
            return Results.Ok(await library.AddImageAsync(code, version, revision, context.Request.Query["name"].ToString(), bytes, Actor(context), ct));
        }).WithMetadata(new RequestSizeLimitAttribute(ListingGallery.ImageByteLimit));
        libraryRoutes.MapDelete("/{code}/{version:int}/images/{key:guid}", (string code, int version, Guid key, long revision,
            HttpContext context, ListingTemplateLibrary library, CancellationToken ct) => library.RemoveImageAsync(code, version, revision, key, Actor(context), ct));
        libraryRoutes.MapPost("/{code}/{version:int}/images/{key:guid}/cover", (string code, int version, Guid key, long revision,
            HttpContext context, ListingTemplateLibrary library, CancellationToken ct) => library.SetCoverAsync(code, version, revision, key, Actor(context), ct));
    }

    private static async ValueTask<object?> RequireAdministratorAsync(EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var repository = context.RequestServices.GetRequiredService<PlatformAdminRepository>();
        var actor = Actor(context);
        if (actor == Guid.Empty || !await repository.IsPlatformAdminAsync(actor, context.RequestAborted))
            return Results.Forbid();
        try { return await next(invocation); }
        catch (ShopRegistrationException error) { return Results.Problem(error.Message, statusCode: error.StatusCode); }
    }

    private static Guid Actor(HttpContext context) =>
        Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) ? actor : Guid.Empty;
}
