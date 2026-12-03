using System.Security.Claims;

namespace eShop.PlatformAdmin.API;

internal static class HostedCleaningEndpoints
{
    internal static void MapHostedCleaning(this RouteGroupBuilder routes,RouteGroupBuilder hosted)
    {
        var seller=Group(routes,"/api/cleaning").WithMetadata(new HostedManagementOperation());
        seller.MapPost("",async(CleaningOfferInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).PublishCleaningAsync(input,actor,Now(c),ct)) : Results.Forbid());

        var offers=Group(routes,"/commerce/cleaning");
        offers.MapGet("/{offerId:guid}",async(Guid offerId,HttpContext c,CancellationToken ct)=>
            await Shop(c).ReadCleaningQuoteAsync(offerId,Now(c),ct) is {} quote ? Results.Ok(quote) : Results.NotFound());
        offers.MapPost("/{offerId:guid}/checkout",async(int shopId,Guid offerId,CleaningCheckoutInput input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutCleaningAsync(subject,buyer,offerId,input,Now(c),ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });

        var orders=Group(routes,"/commerce/cleaning-orders/{orderKey:guid}",true);
        orders.MapGet("",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor && await Shop(c).ReadCleaningAsync(orderKey,actor,ct) is {} order ? Results.Ok(order) : Results.NotFound());
        orders.MapPost("/start",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(new{startedAt=await Shop(c).StartCleaningAsync(orderKey,actor,Now(c),ct)}) : Results.Forbid());
        orders.MapPost("/extra-offer",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(new{extraKey=await Shop(c).OfferCleaningExtraAsync(orderKey,actor,Now(c),ct)}) : Results.Forbid());
        orders.MapPost("/extra-checkout",async(int shopId,Guid orderKey,CleaningExtraCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutCleaningExtraAsync(subject,buyer,orderKey,input,Now(c),ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });
        orders.MapPost("/report",async(Guid orderKey,CleaningReportInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).ReportCleaningAsync(orderKey,actor,input,Now(c),ct)) : Results.Forbid());
        orders.MapPost("/reports/{reportKey:guid}/accept",async(Guid orderKey,Guid reportKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(new{acceptedMinutes=await Shop(c).AcceptCleaningAsync(orderKey,buyer,reportKey,ct)}) : Results.Forbid());

        var review=Group(hosted,"/api/cleaning-refunds",true).RequireAuthorization("PlatformAdmin");
        review.MapPost("/{orderKey:guid}",async(Guid orderKey,CleaningResolution input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} reviewer || !await repo.IsPlatformAdminAsync(reviewer,ct)) return Results.Forbid();
            return Results.Ok(await Shop(c).ResolveCleaningAsync(orderKey,reviewer,input,RequireGateway(c),ct));
        });
    }

    private static RouteGroupBuilder Group(RouteGroupBuilder parent,string prefix,bool history=false) => parent.MapGroup(prefix)
        .WithMetadata(new HostedCustomerOperation(history)).AddEndpointFilter((call,next)=>
        {
            var settings=call.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            return settings.GetValue<bool>("LocalCommerce:CleaningEnabled") && settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled")
                ? next(call) : ValueTask.FromResult<object?>(Results.NotFound());
        });

    private static Guid? Person(HttpContext c) => Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var person)
        && person!=Guid.Empty ? person : null;
    private static string? Subject(HttpContext c) => c.User.FindFirst("sub")?.Value ?? c.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private static DateTimeOffset Now(HttpContext c) =>
        (c.RequestServices.GetService<TimeProvider>()??TimeProvider.System).GetUtcNow();
    private static Uri RequireGateway(HttpContext c) => HostedCheckoutPayment.BaseUrl(c)
        ?? throw new ShopRegistrationException("本店线上收付款暂不可用。",503);
    private static HostedShopCommerce Shop(HttpContext c) => (HostedShopCommerce)c.Items[typeof(HostedShopCommerce)]!;
}
