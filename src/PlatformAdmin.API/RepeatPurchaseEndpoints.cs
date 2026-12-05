using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

internal static class RepeatPurchaseEndpoints
{
    internal static void MapRepeatPurchase(RouteGroupBuilder commerce)
    {
        var routes = commerce.MapGroup("/orders/{orderId:guid}/repeat-purchase");
        routes.MapGet("", ReadAsync);
        routes.MapPost("", AddAsync);
    }

    private static Task<IResult> ReadAsync(HttpContext context, int shopId, Guid orderId, CancellationToken ct) =>
        ReviewAsync(context, shopId, orderId, null, ct);

    private static Task<IResult> AddAsync(HttpContext context, int shopId, Guid orderId, RepeatPurchaseConfirmation input, CancellationToken ct)
    {
        if (input.Confirmation is not { Length: 64 } || input.Confirmation.Any(character => !char.IsAsciiHexDigit(character)))
            return Task.FromResult<IResult>(Results.Problem("请先核对当前清单。", statusCode: 400));
        return ReviewAsync(context, shopId, orderId, input.Confirmation, ct);
    }

    internal static async Task<int[]> PilotProductsAsync(HttpContext context, int shopId, CancellationToken ct)
    {
        var services = context.RequestServices;
        var settings = services.GetRequiredService<IConfiguration>();
        if (!settings.GetValue<bool>("RepeatPurchase:Enabled")) return [];
        var products = (settings[$"RepeatPurchase:Shops:{shopId}:ProductIds"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => int.TryParse(value, out var id) ? id : 0).Where(id => id > 0).Distinct().ToArray();
        if (products.Length == 0) return [];
        var community = services.GetRequiredService<CommunityCaptainService>();
        try
        {
            return (await community.TradeReminderShopsAsync(context.User, ct))?.Contains(shopId) == true ? products : [];
        }
        catch (ShopRegistrationException failure) when (failure.StatusCode == 403)
        {
            return [];
        }
    }

    internal static bool IsSupportedOrder(StoreOrder order) =>
        order.OrderStatus == 6 && order.PaymentStatus == 2 && !order.IsDownload && !order.IsOccasion && !order.IsCleaning &&
        !order.IsMoving && !order.IsRepair && !order.IsCrew && !order.IsDocumentService &&
        !order.IsReferral && !order.IsEventRegistration && order.CourierState is null;

    internal static StoreOrder MarkAvailable(StoreOrder order, int[] products) =>
        order with { CanRepeatPurchase = IsSupportedOrder(order) &&
            order.Items.Any(item => products.Contains(item.ProductId) && item.PhysicalGood is null) };

    private static async Task<IResult> ReviewAsync(HttpContext context, int shopId, Guid orderId, string? confirmation, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var products = await PilotProductsAsync(context, shopId, ct);
        if (products.Length == 0) return Results.NotFound();
        if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var person) || person == Guid.Empty)
            return Results.Forbid();
        var subject = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(subject)) return Results.Forbid();

        var repository = context.RequestServices.GetRequiredService<PlatformAdminRepository>();
        var shop = await repository.GetShopAsync(shopId, ct);
        var business = await repository.BusinessStatusAsync(shopId, false, ct);
        if (shop is null || business is null || !business.AcceptingOrders) return Results.NotFound();
        var pickup = await repository.PickupEnabledAsync(shopId, ct);
        var settings = context.RequestServices.GetRequiredService<IConfiguration>();
        var localProducts = settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled") &&
            settings.GetValue<bool>("LocalCommerce:SpecializedPhysicalGoodsEnabled");
        var service = (HostedShopCommerce)context.Items[typeof(HostedShopCommerce)]!;
        var result = await service.RepeatPurchaseAsync(subject, person, orderId,
            new(shopId, shop.Name, products, business, pickup, localProducts), confirmation, ct);
        return confirmation is null ? Results.Ok(result) : Results.Ok(true);
    }
}
