using eShop.Ordering.API.Apis;
using eShop.Ordering.API.Services;
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddApplicationServices();
builder.Services.AddProblemDetails();
builder.Services.AddHostedService<ShopRefundRelay>();
builder.Services.AddHttpClient(ShopRefundRelay.ClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<eShop.Ordering.API.Application.Commands.IProductSaleValidator, eShop.Ordering.API.Application.Commands.ProductSaleValidator>(client =>
{ client.BaseAddress = new Uri(builder.Configuration["ProductSales:CatalogBaseUrl"] ?? "http://catalog-api"); client.Timeout = TimeSpan.FromSeconds(10); });

var withApiVersioning = builder.Services.AddApiVersioning(options =>
{
    // Include "api-supported-versions" and "api-deprecated-versions" headers in all responses
    options.ReportApiVersions = true;
});

builder.AddDefaultOpenApi(withApiVersioning);

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapRecurringPaymentsApi();

var orders = app.NewVersionedApi("Orders");
app.MapOrderGroupsApi();

orders.MapOrdersApiV1()
      .RequireAuthorization();

app.UseDefaultOpenApi();
app.Run();

