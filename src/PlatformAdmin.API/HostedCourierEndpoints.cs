using System.Security.Claims;

namespace eShop.PlatformAdmin.API;

internal static class HostedCourierEndpoints
{
    internal static void MapHostedCouriers(this RouteGroupBuilder routes,RouteGroupBuilder hosted)
    {
        var offers=Group(routes,"/commerce/couriers");
        offers.MapGet("/{offerId:guid}",async(Guid offerId,HttpContext c,CancellationToken ct)=>
            await Shop(c).ReadCourierOfferAsync(offerId,ct) is {} offer ? Results.Ok(offer) : Results.NotFound());
        offers.MapPost("/{offerId:guid}/checkout",async(int shopId,Guid offerId,CourierCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || (c.User.FindFirst("sub")?.Value ?? c.User.FindFirst(ClaimTypes.NameIdentifier)?.Value) is not {} subject)
                return Results.Forbid();
            var gateway=HostedCheckoutPayment.BaseUrl(c)
                ?? throw new ShopRegistrationException("本店线上收款暂不可用。",503);
            var shop=Shop(c);
            var order=await shop.CheckoutCourierAsync(subject,buyer,offerId,input,ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });

        var seller=Group(routes,"/api/couriers").WithMetadata(new HostedManagementOperation());
        seller.MapPost("",async(CourierOfferInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).PublishCourierAsync(input,actor,ct)) : Results.Forbid());
        seller.MapPost("/{offerId:guid}/withdraw",async(Guid offerId,HttpContext c,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor) return Results.Forbid();
            return await Shop(c).WithdrawCourierOfferAsync(offerId,actor,ct) ? Results.NoContent() : Results.NotFound();
        });
        seller.MapPost("/orders/{orderKey:guid}/assign",async(Guid orderKey,CourierAssignment input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).AssignCourierAsync(orderKey,actor,input.Rider,ct)) : Results.Forbid());

        var orders=Group(routes,"/commerce/courier-orders/{orderKey:guid}",history:true);
        orders.MapGet("",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor && await Shop(c).ReadCourierAsync(orderKey,actor,ct) is {} order ? Results.Ok(order) : Results.NotFound());
        orders.MapPost("/code",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(new{code=await Shop(c).CourierCodeAsync(orderKey,buyer,ct)}) : Results.Forbid());
        orders.MapPost("/cancel-before-pickup",async(Guid orderKey,CourierCancellation input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(await Shop(c).CancelCourierBeforePickupAsync(orderKey,buyer,input,ct)) : Results.Forbid());
        orders.MapPost("/handover",async(Guid orderKey,CourierStep input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} rider ? Results.Ok(await Shop(c).AdvanceCourierAsync(orderKey,rider,input,ct)) : Results.Forbid());

        var review=Group(hosted,"/api/courier-refunds",history:true).RequireAuthorization("PlatformAdmin");
        review.MapPost("/{orderKey:guid}",async(Guid orderKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} reviewer || !await repo.IsPlatformAdminAsync(reviewer,ct)) return Results.Forbid();
            var gateway=HostedCheckoutPayment.BaseUrl(c)
                ?? throw new ShopRegistrationException("本店退款渠道暂不可用。",503);
            return Results.Ok(await Shop(c).RequestCourierRefundAsync(orderKey,reviewer,gateway,ct));
        });
    }

    private static RouteGroupBuilder Group(RouteGroupBuilder parent,string prefix,bool history=false) => parent.MapGroup(prefix)
        .WithMetadata(new HostedCustomerOperation(history))
        .AddEndpointFilter((call,next)=>
        {
            var settings=call.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            return settings.GetValue<bool>("LocalCommerce:CourierEnabled") && settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled")
                ? next(call) : ValueTask.FromResult<object?>(Results.NotFound());
        });

    private static Guid? Person(HttpContext c) => Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var person)
        && person!=Guid.Empty ? person : null;

    private static HostedShopCommerce Shop(HttpContext c) => (HostedShopCommerce)c.Items[typeof(HostedShopCommerce)]!;
}
