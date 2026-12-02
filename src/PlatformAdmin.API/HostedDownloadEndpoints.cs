using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;

namespace eShop.PlatformAdmin.API;

internal static class HostedDownloadEndpoints
{
    internal static void MapHostedDownloads(this RouteGroupBuilder routes, RouteGroupBuilder hosted)
    {
        var offers = Group(routes, "/commerce/downloads");
        offers.MapGet("/{offerId:guid}", async (Guid offerId, HttpContext context, CancellationToken ct) =>
            await Shop(context).ReadDownloadOfferAsync(offerId, ct) is { } offer ? Results.Ok(offer) : Results.NotFound());
        offers.MapPost("/{offerId:guid}/checkout", async (int shopId, Guid offerId, DownloadCheckoutInput input,
            HttpContext context, ILogger<HostedShopCommerce> logger, CancellationToken ct) =>
        {
            if (Person(context) is not { } buyer || (context.User.FindFirst("sub")?.Value
                    ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value) is not { } subject)
                return Results.Forbid();
            var gateway = HostedCheckoutPayment.BaseUrl(context)
                ?? throw new ShopRegistrationException("本店线上收款暂不可用。", 503);
            var shop = Shop(context);
            var order = await shop.CheckoutDownloadAsync(subject, buyer, offerId, input, ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop, shopId, order, gateway, logger, ct));
        });

        var purchases = Group(routes, "/commerce/download-orders", history: true);
        purchases.MapGet("/{orderKey:guid}", async (Guid orderKey, HttpContext context, CancellationToken ct) =>
        {
            if (Person(context) is not { } buyer) return Results.Forbid();
            var terms = await Shop(context).ReadDownloadTermsAsync(orderKey, buyer, ct);
            return terms is null ? Results.NotFound() : Results.Ok(terms);
        });
        purchases.MapPost("/{orderKey:guid}/file", async (Guid orderKey, HttpContext context, CancellationToken ct) =>
        {
            if (Person(context) is not { } buyer) return Results.Forbid();
            var file = await Shop(context).AccessDownloadAsync(orderKey, buyer, ct);
            context.Response.Headers["X-Download-Access-Id"] = file.AccessId.ToString("D");
            return Results.File(file.Body, "application/octet-stream", file.Name);
        });

        var management = Group(routes, "/api/downloads").WithMetadata(new HostedManagementOperation());
        management.MapPost("", async (DownloadOfferInput input, HttpContext context, CancellationToken ct) =>
            Person(context) is { } actor ? Results.Ok(await Shop(context).PublishDownloadAsync(actor, input, ct)) : Results.Forbid())
            .WithMetadata(new RequestSizeLimitAttribute(3_000_000));

        var review = Group(hosted, "/api/download-refunds", history: true).RequireAuthorization("PlatformAdmin");
        review.MapPost("/{orderKey:guid}", async (Guid orderKey, HttpContext context, PlatformAdminRepository repository,
            CancellationToken ct) =>
        {
            if (!context.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("LocalCommerce:OrderDisputesEnabled"))
                return Results.NotFound();
            if (Person(context) is not { } reviewer || !await repository.IsPlatformAdminAsync(reviewer, ct)) return Results.Forbid();
            var gateway = HostedCheckoutPayment.BaseUrl(context)
                ?? throw new ShopRegistrationException("本店退款渠道暂不可用。", 503);
            return Results.Ok(await Shop(context).RequestDownloadRefundAsync(orderKey, reviewer, gateway, ct));
        });
    }

    private static RouteGroupBuilder Group(RouteGroupBuilder parent, string prefix, bool history = false) => parent.MapGroup(prefix)
        .WithMetadata(new HostedCustomerOperation(history))
        .AddEndpointFilter((invocation, next) => invocation.HttpContext.RequestServices.GetRequiredService<IConfiguration>()
            .GetValue<bool>("LocalCommerce:DownloadsEnabled") ? next(invocation) : ValueTask.FromResult<object?>(Results.NotFound()));

    private static Guid? Person(HttpContext context) => Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var id)
        && id != Guid.Empty ? id : null;

    private static HostedShopCommerce Shop(HttpContext context) => (HostedShopCommerce)context.Items[typeof(HostedShopCommerce)]!;
}
