using eShop.ServiceDefaults;
using eShop.Shop.API;
using eShop.Shop.Backups;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

eShop.Shop.API.ShopSchemaMigrator.ValidateResources(typeof(eShop.Shop.API.ShopSchemaMigrator).Assembly);

if(args.Length==2&&args[0]=="--initialize")
{
    await eShop.ShopHost.Runtime.DatabaseBootstrap.InitializeAsync(args[1],CancellationToken.None);
    return;
}
var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddDefaultAuthentication();
builder.Services.PostConfigure<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme,
    options=>{options.TokenValidationParameters.ValidateAudience=true;options.TokenValidationParameters.ValidAudiences=["shops","platform-admin"];});
builder.Services.AddOwnedResourceAuthorization();
builder.Services.AddProblemDetails();
builder.Services.Configure<ShopStorageOptions>(builder.Configuration.GetSection(ShopStorageOptions.SectionName));
builder.Services.AddScoped<ShopCatalogRepository>();
builder.AddSingleShopRecovery();

var app = builder.Build();
app.MapDefaultEndpoints();
app.MapShopOperations();
app.MapShopCatalogMetadata();
app.MapShopCatalogGallery();
app.MapShopSuppliers();
app.UseExceptionHandler();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status423Locked)
    { await Results.Problem(ex.Message, statusCode: ex.StatusCode).ExecuteAsync(context); }
});
app.UseAuthorization();
app.MapSingleShopRecovery();

// This service is the write boundary for one isolated shop database. Public
// catalog reads remain in Shop.API.
app.MapGet("/api/shop", async (ShopCatalogRepository repository, CancellationToken cancellationToken) =>
    await repository.GetShopAsync(cancellationToken) is { } shop ? Results.Ok(shop) : Results.NotFound());

app.MapGet("/api/catalog/items", async (int? pageIndex, int? pageSize, string? name, bool? includeUnpublished, bool? published, string? category, string? brand, string? tag, int? productId,
    HttpContext httpContext, ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (includeUnpublished == true && !await IsShopOwnerAsync(httpContext, repository, cancellationToken))
        return httpContext.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();

    return Results.Ok(await repository.GetItemsAsync(
        Math.Max(0, pageIndex ?? 0), Math.Clamp(pageSize ?? 10, 1, 100), name,
        includeUnpublished ?? false, cancellationToken,published,category,brand,tag,productId));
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
}).RequireAuthorization().AddEndpointFilter(ShopSupplierEndpoints.ProductFilterAsync);

app.MapPut("/api/catalog/items/{id:int}", async (int id, ShopCatalogItem item, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return await repository.UpdateItemAsync(id, item, cancellationToken) is { } updated
        ? Results.Ok(updated)
        : Results.NotFound();
}).RequireAuthorization().AddEndpointFilter(ShopSupplierEndpoints.ProductFilterAsync);

app.MapDelete("/api/catalog/items/{id:int}", async (int id, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return await ShopProductDeletion.ExecuteAsync(()=>repository.DeleteItemAsync(id,cancellationToken));
}).RequireAuthorization();
app.MapPost("/api/catalog/items/{id:int}/unpublish", async (int id, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return await repository.UnpublishItemAsync(id,cancellationToken) ? Results.NoContent() : Results.NotFound();
}).RequireAuthorization();
app.MapPost("/api/catalog/items/{id:int}/publish", async (int id, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return await repository.SetPublicationAsync(id,true,cancellationToken) ? Results.NoContent() : Results.NotFound();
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
    var resource = await repository.GetOwnershipAsync(cancellationToken);
    return (await context.RequestServices.GetRequiredService<IAuthorizationService>()
        .AuthorizeAsync(context.User, resource, OwnershipRequirement.Shop)).Succeeded;
}
