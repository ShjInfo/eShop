using eShop.ServiceDefaults;
using eShop.Shop.API;
using Microsoft.AspNetCore.Mvc;

ShopSchemaMigrator.ValidateResources(typeof(Program).Assembly);

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddDefaultAuthentication();
builder.Services.AddProblemDetails();
builder.Services.Configure<ShopStorageOptions>(builder.Configuration.GetSection(ShopStorageOptions.SectionName));
builder.Services.AddScoped<ShopCatalogRepository>();

var app = builder.Build();
app.MapDefaultEndpoints();
app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();

// This service is the write boundary for one isolated shop database. Public
// catalog reads remain in Shop.API.
app.MapGet("/api/shop", async (ShopCatalogRepository repository, CancellationToken cancellationToken) =>
    await repository.GetShopAsync(cancellationToken) is { } shop ? Results.Ok(shop) : Results.NotFound());

app.MapGet("/api/catalog/items", async (int? pageIndex, int? pageSize, string? name, bool? includeUnpublished,
    HttpContext httpContext, ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (includeUnpublished == true && !await IsShopOwnerAsync(httpContext, repository, cancellationToken))
        return httpContext.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();

    return Results.Ok(await repository.GetItemsAsync(
        Math.Max(0, pageIndex ?? 0), Math.Clamp(pageSize ?? 10, 1, 100), name,
        includeUnpublished ?? false, cancellationToken));
}).RequireAuthorization();

app.MapGet("/api/catalog/catalogbrands", () => Results.Ok(new[] { new CatalogBrand(1, "本店") }))
    .RequireAuthorization();
app.MapGet("/api/catalog/catalogtypes", () => Results.Ok(new[] { new CatalogType(1, "分店商品") }))
    .RequireAuthorization();

app.MapPost("/api/catalog/items", async (ShopCatalogItem item, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return Results.Ok(await repository.CreateItemAsync(item, cancellationToken));
}).RequireAuthorization();

app.MapPut("/api/catalog/items/{id:int}", async (int id, ShopCatalogItem item, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return await repository.UpdateItemAsync(id, item, cancellationToken) is { } updated
        ? Results.Ok(updated)
        : Results.NotFound();
}).RequireAuthorization();

app.MapDelete("/api/catalog/items/{id:int}", async (int id, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return await repository.DeleteItemAsync(id, cancellationToken) ? Results.NoContent() : Results.NotFound();
}).RequireAuthorization();

app.MapPut("/api/catalog/items/{id:int}/pic", async (int id, HttpRequest request, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    var variant = request.Headers["X-Image-Variant"].ToString().Trim().ToLowerInvariant();
    try
    {
        var item = await repository.SaveImageAsync(id, variant, request.Body,
            request.ContentType ?? "application/octet-stream", cancellationToken);
        return item is null ? Results.NotFound() : Results.Ok(item);
    }
    catch (Exception exception) when (exception is ArgumentException or InvalidDataException)
    {
        return Results.BadRequest(new ProblemDetails { Detail = exception.Message });
    }
}).RequireAuthorization();

app.Run();

static async Task<bool> IsShopOwnerAsync(HttpContext context, ShopCatalogRepository repository, CancellationToken cancellationToken)
{
    var globalPersonIdValue = context.User.FindFirst("global_person_id")?.Value;
    return Guid.TryParse(globalPersonIdValue, out var globalPersonId)
        && globalPersonId != Guid.Empty
        && await repository.IsShopOwnerAsync(globalPersonId, cancellationToken);
}
