using Microsoft.Extensions.FileProviders;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddApplicationServices();
builder.Services.AddKeyedSingleton<IFileProvider>("pics", (services, _) =>
    new PhysicalFileProvider(Path.Combine(
        services.GetRequiredService<IWebHostEnvironment>().ContentRootPath, "Pics")));
builder.Services.AddProblemDetails();
builder.Services.AddHttpClient("shop-status", client => { client.BaseAddress = new Uri(builder.Configuration["ShopStatus:PlatformBaseUrl"] ?? "http://platform-admin-api"); client.Timeout = TimeSpan.FromSeconds(8); })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { UseProxy = false });

var withApiVersioning = builder.Services.AddApiVersioning(options =>
{
    // Include "api-supported-versions" and "api-deprecated-versions" headers in all responses
    options.ReportApiVersions = true;
});

builder.AddDefaultOpenApi(withApiVersioning);

var app = builder.Build();

app.MapDefaultEndpoints();

app.UseStatusCodePages();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/catalog"))
    {
        try
        {
            var client = context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("shop-status");
            var disabled = await client.GetFromJsonAsync<Guid[]>("/api/shops/disabled-keys", context.RequestAborted)
                ?? throw new HttpRequestException("店铺状态未返回。");
            context.RequestServices.GetRequiredService<eShop.Catalog.API.Infrastructure.CatalogContext>().DisabledShopKeys = disabled;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            await Results.Problem("店铺销售状态暂时无法核实，请稍后重试。", statusCode: 503).ExecuteAsync(context);
            return;
        }
    }
    await next(context);
});

app.MapCatalogApi();

app.UseDefaultOpenApi();
app.Run();
