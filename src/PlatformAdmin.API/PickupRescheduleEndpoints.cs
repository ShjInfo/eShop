using System.Security.Claims;
using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

internal static class PickupRescheduleEndpoints
{
    internal static void MapPickupReschedule(this RouteGroupBuilder routes)
    {
        var seller = routes.MapGroup("/api/pickup-reschedules/{order:guid}")
            .WithMetadata(new HostedCustomerOperation(), new HostedManagementOperation());
        seller.MapGet("", ReadAsync);
        seller.MapPost("", async (HttpContext c, int shopId, Guid order, PickupRescheduleProposal input, CancellationToken ct) =>
        {
            if (await ScopeAsync(c, shopId, merchant: true, ct) is not { } scope) return Results.NotFound();
            return Results.Ok(await Shop(c).ProposePickupRescheduleAsync(order, scope.Actor, scope.Members, input,
                scope.Hours, Capacity(c), Now(c), ct));
        });
        routes.MapPost("/commerce/orders/{order:guid}/pickup-reschedule",
            async (HttpContext c, int shopId, Guid order, PickupRescheduleDecision input, CancellationToken ct) =>
            {
                if (await ScopeAsync(c, shopId, merchant: false, ct) is not { } scope) return Results.NotFound();
                return Results.Ok(await Shop(c).DecidePickupRescheduleAsync(order, scope.Subject!, scope.Actor,
                    scope.Members, input, scope.Hours, Capacity(c), Now(c), ct));
            }).WithMetadata(new HostedCustomerOperation());

        static async Task<IResult> ReadAsync(HttpContext c, int shopId, Guid order, CancellationToken ct) =>
            await CustomerOrMerchantScheduleAsync(c, shopId, order, merchant: true, ct) is { } schedule
                ? Results.Ok(schedule) : Results.NotFound();
    }

    internal static async Task<PickupSchedule?> CustomerOrMerchantScheduleAsync(HttpContext c, int shopId, Guid order,
        bool merchant, CancellationToken ct)
    {
        if (await ScopeAsync(c, shopId, merchant, ct) is not { } scope) return null;
        c.Response.Headers.CacheControl = "no-store";
        return await Shop(c).ReadPickupScheduleAsync(order, scope.Subject, scope.Actor, scope.Members, scope.Hours, Now(c), ct);
    }

    internal static async Task<bool> CanReadCustomerScheduleAsync(HttpContext c, int shopId, CancellationToken ct) =>
        await ScopeAsync(c, shopId, merchant: false, ct) is not null;

    private static async Task<PickupScope?> ScopeAsync(HttpContext c, int shopId, bool merchant, CancellationToken ct)
    {
        var settings = c.RequestServices.GetRequiredService<IConfiguration>();
        if (!settings.GetValue<bool>("PickupReschedule:Enabled") ||
            !Guid.TryParse(c.User.FindFirstValue("global_person_id"), out var actor) || actor == Guid.Empty ||
            !c.User.IsInRole("Registered") || c.User.IsInRole("Guests")) return null;
        var subject = merchant ? null : c.User.FindFirstValue("sub") ?? c.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!merchant && string.IsNullOrWhiteSpace(subject)) return null;
        var service = c.RequestServices.GetRequiredService<CommunityCaptainService>();
        var members = await service.PickupPilotMembersAsync(shopId, ct);
        if (members.Length == 0 || !merchant && !members.Contains(actor)) return null;
        var shop = await c.RequestServices.GetRequiredService<PlatformAdminRepository>().BusinessStatusAsync(shopId, false, ct);
        return shop?.AcceptingOrders == true ? new(actor, subject, members, shop.Hours) : null;
    }

    private static DateTimeOffset Now(HttpContext c) => (c.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
    private static int Capacity(HttpContext c) => c.RequestServices.GetRequiredService<IConfiguration>().GetValue<int>("LocalCommerce:HotDishCapacity");
    private static HostedShopCommerce Shop(HttpContext c) => (HostedShopCommerce)c.Items[typeof(HostedShopCommerce)]!;
    private sealed record PickupScope(Guid Actor, string? Subject, Guid[] Members, ShopBusinessHours Hours);
}
