using System.Net;
using Microsoft.AspNetCore.Antiforgery;
using eShop.Shop.API;
using MockPay;

var builder = WebApplication.CreateBuilder(args);
if (builder.Environment.IsProduction())
    throw new InvalidOperationException("MockPay is disabled in Production.");

var settings = GatewaySettings.Read(builder.Configuration);
var allowNonLoopback = builder.Configuration.GetValue<bool>("MockPay:AllowNonLoopback");
builder.WebHost.ConfigureKestrel(server => server.Listen(settings.BindAddress, settings.BaseUrl.Port));
builder.Services.AddAntiforgery();
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<Gateway>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<Gateway>());
using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
using var callbacks = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
builder.Services.AddSingleton(callbacks);

var app = builder.Build();
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (context.Connection.RemoteIpAddress is not { } remote || (!allowNonLoopback && !IPAddress.IsLoopback(remote)) ||
        !string.Equals(context.Request.Host.Host, settings.BaseUrl.Host, StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = 400;
        return;
    }

    await next();
});
app.MapPost("/api/payments", (CreatePayment input, Gateway gateway) => gateway.Create(input));
app.MapGet("/api/payments/{id:guid}", (Guid id, Gateway gateway) => gateway.Read(id));
if(settings.RequireSignedRefunds)
{
    app.MapPost("/api/payments/{id:guid}/refunds",async (Guid id,HttpContext http,Gateway gateway)=>
    {
        var shops=http.Request.Headers["X-MockPay-Shop-Id"];
        if(shops.Count!=1||!long.TryParse(shops[0],out var shop)||!settings.Secrets.TryGetValue(shop,out var secret))
            return Results.Unauthorized();
        var (trusted,input)=await ShopRefundSignature.ReadPayloadAsync<RefundPayment>(http.Request,secret,
            "mockpay-refund-command-v1",ShopRefundSignature.TimestampHeader,ShopRefundSignature.SignatureHeader,http.RequestAborted);
        if(!trusted)return Results.Unauthorized();
        return input is null?Results.BadRequest():gateway.Refund(id,input,shop);
    });
}
else
{
    app.MapPost("/api/payments/{id:guid}/refunds",(Guid id,RefundPayment input,Gateway gateway)=>gateway.Refund(id,input));
}
app.MapGet("/pay/{id:guid}", (Guid id, Gateway gateway, HttpContext context, IAntiforgery antiforgery) =>
    gateway.Cashier(id, Token(context, antiforgery)));
app.MapPost("/pay/{id:guid}/confirm", async (Guid id, Gateway gateway, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
    var form = await context.Request.ReadFormAsync();
    if (!DeliveryOptions.TryRead(form, out var delivery)) return Results.BadRequest("Invalid delivery options.");
    return gateway.Confirm(id, form["outcome"].ToString(), delivery);
});
app.MapGet("/admin", (Gateway gateway, HttpContext context, IAntiforgery antiforgery) =>
    gateway.Admin(Token(context, antiforgery)));
app.MapPost("/admin/events/{id:guid}/replay", async (Guid id, Gateway gateway, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
    var form = await context.Request.ReadFormAsync();
    if (!DeliveryOptions.TryRead(form, out var delivery)) return Results.BadRequest("Invalid delivery options.");
    return gateway.Replay(id, delivery, form.ContainsKey("stale"));
});

await app.RunAsync();

static string Token(HttpContext context, IAntiforgery antiforgery) =>
    System.Net.WebUtility.HtmlEncode(antiforgery.GetAndStoreTokens(context).RequestToken)!;
