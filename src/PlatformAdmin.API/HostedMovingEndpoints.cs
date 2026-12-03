using System.Security.Claims;

namespace eShop.PlatformAdmin.API;

internal static class HostedMovingEndpoints
{
    internal static void MapHostedMoving(this RouteGroupBuilder routes,RouteGroupBuilder hosted)
    {
        var seller=Group(routes,"/api/moving").WithMetadata(new HostedManagementOperation());
        seller.MapPost("/quotes",async(MovingQuoteInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).PublishMovingQuoteAsync(input,actor,ct)) : Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/start",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).StartMovingAsync(orderKey,actor,ct)) : Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/change",async(Guid orderKey,MovingChange input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).ProposeMovingChangeAsync(orderKey,actor,input,ct)) : Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/report",async(Guid orderKey,MovingReportInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).ReportMovingAsync(orderKey,actor,input,ct)) : Results.Forbid());

        var quotes=Group(routes,"/commerce/moving-quotes/{quoteId:guid}");
        quotes.MapGet("",async(Guid quoteId,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer && await Shop(c).ReadMovingQuoteAsync(buyer,quoteId,ct) is {} quote
                ? Results.Ok(quote) : Results.NotFound());
        quotes.MapPost("/checkout",async(int shopId,Guid quoteId,MovingCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutMovingAsync(subject,buyer,quoteId,input,ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });

        var orders=Group(routes,"/commerce/moving-orders/{orderKey:guid}",true);
        orders.MapGet("/change",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer && await Shop(c).ReadMovingChangeAsync(orderKey,buyer,ct) is {} change
                ? Results.Ok(change) : Results.NotFound());
        orders.MapPost("/change-checkout",async(int shopId,Guid orderKey,MovingChangeCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutMovingChangeAsync(subject,buyer,orderKey,input,ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });
        orders.MapGet("/report",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer && await Shop(c).ReadMovingReportAsync(orderKey,buyer,ct) is {} report
                ? Results.Ok(report) : Results.NotFound());
        orders.MapPost("/reports/{reportKey:guid}/accept",async(Guid orderKey,Guid reportKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(new{acceptedPieces=await Shop(c).AcceptMovingAsync(orderKey,buyer,reportKey,ct)}) : Results.Forbid());

        var review=Group(hosted,"/api/moving-refunds",true).RequireAuthorization("PlatformAdmin");
        review.MapPost("/{orderKey:guid}",async(Guid orderKey,MovingResolution input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} reviewer || !await repo.IsPlatformAdminAsync(reviewer,ct)) return Results.Forbid();
            return Results.Ok(await Shop(c).ResolveMovingAsync(orderKey,reviewer,input,RequireGateway(c),ct));
        });
    }

    private static RouteGroupBuilder Group(RouteGroupBuilder parent,string prefix,bool history=false) => parent.MapGroup(prefix)
        .WithMetadata(new HostedCustomerOperation(history)).AddEndpointFilter((call,next)=>
        {
            var settings=call.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            return settings.GetValue<bool>("LocalCommerce:MovingEnabled") && settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled")
                ? next(call) : ValueTask.FromResult<object?>(Results.NotFound());
        });

    private static Guid? Person(HttpContext c) => Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var person)
        && person!=Guid.Empty ? person : null;
    private static string? Subject(HttpContext c) => c.User.FindFirst("sub")?.Value ?? c.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private static Uri RequireGateway(HttpContext c) => HostedCheckoutPayment.BaseUrl(c)
        ?? throw new ShopRegistrationException("本店线上收付款暂不可用。",503);
    private static HostedShopCommerce Shop(HttpContext c) => (HostedShopCommerce)c.Items[typeof(HostedShopCommerce)]!;
}
