using System.Security.Claims;

namespace eShop.PlatformAdmin.API;

internal static class HostedOccasionEndpoints
{
    internal static void MapHostedOccasions(this RouteGroupBuilder routes,RouteGroupBuilder hosted)
    {
        var seller=Group(routes,"/api/occasion").WithMetadata(new HostedManagementOperation());
        seller.MapPost("/quotes",async(OccasionQuoteInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).PublishOccasionAsync(actor,input,Now(c),ct)):Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/lines/{lineKey:guid}/substitute",
            async(Guid orderKey,Guid lineKey,OccasionSubstitutionInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} actor?Results.Ok(await Shop(c).ProposeOccasionSubstituteAsync(orderKey,lineKey,actor,input,Now(c),ct)):Results.Forbid());

        var quotes=Group(routes,"/commerce/occasion-quotes/{quoteKey:guid}");
        quotes.MapGet("",async(Guid quoteKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ReadOccasionQuoteAsync(quoteKey,buyer,ct)):Results.Forbid());
        quotes.MapPost("/approve",async(Guid quoteKey,OccasionApproval input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ApproveOccasionAsync(quoteKey,buyer,input,Now(c),ct)):Results.Forbid());
        quotes.MapPost("/checkout",async(int shopId,Guid quoteKey,OccasionCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=Gateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutOccasionAsync(quoteKey,buyer,subject,input,Now(c),ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });

        var orders=Group(routes,"/commerce/occasion-orders/{orderKey:guid}",true);
        orders.MapGet("",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ReadOccasionOrderAsync(orderKey,buyer,ct)):Results.Forbid());
        orders.MapGet("/changes/{changeKey:guid}",async(Guid orderKey,Guid changeKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ReadOccasionSubstituteAsync(orderKey,changeKey,buyer,ct)):Results.Forbid());
        orders.MapPost("/changes/{changeKey:guid}",async(Guid orderKey,Guid changeKey,OccasionSubstitutionDecision input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).DecideOccasionSubstituteAsync(orderKey,changeKey,buyer,input,Now(c),ct)):Results.Forbid());
        orders.MapPost("/lines/{lineKey:guid}/proof",async(Guid orderKey,Guid lineKey,OccasionProofInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} worker?Results.Ok(await Shop(c).ReportOccasionProofAsync(orderKey,lineKey,worker,input,Now(c),ct)):Results.Forbid());
        orders.MapGet("/lines/{lineKey:guid}/proof",async(Guid orderKey,Guid lineKey,HttpContext c,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer) return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            return Results.Ok(await Shop(c).ReadOccasionProofAsync(orderKey,lineKey,buyer,ct));
        });
        orders.MapPost("/lines/{lineKey:guid}/accept",async(Guid orderKey,Guid lineKey,OccasionProofAcceptance input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).AcceptOccasionProofAsync(orderKey,lineKey,buyer,input,ct)):Results.Forbid());
        orders.MapPost("/settle",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).CompleteOccasionAsync(orderKey,buyer,null,Now(c),Gateway(c),ct)):Results.Forbid());

        var review=Group(hosted,"/api/occasion-review/{orderKey:guid}",true).RequireAuthorization("PlatformAdmin");
        review.MapGet("",async(Guid orderKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} actor && await repo.IsPlatformAdminAsync(actor,ct)
                ?Results.Ok(await Shop(c).ReadOccasionOrderAsync(orderKey,actor,ct,review:true)):Results.Forbid());
        review.MapGet("/lines/{lineKey:guid}/proof",async(Guid orderKey,Guid lineKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor || !await repo.IsPlatformAdminAsync(actor,ct)) return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            return Results.Ok(await Shop(c).ReadOccasionProofAsync(orderKey,lineKey,actor,ct,review:true));
        });
        review.MapPost("/resolve",async(Guid orderKey,OccasionReview input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} actor && await repo.IsPlatformAdminAsync(actor,ct)
                ?Results.Ok(await Shop(c).CompleteOccasionAsync(orderKey,actor,input,Now(c),Gateway(c),ct)):Results.Forbid());
    }

    private static RouteGroupBuilder Group(RouteGroupBuilder parent,string path,bool history=false)=>parent.MapGroup(path)
        .WithMetadata(new HostedCustomerOperation(history)).AddEndpointFilter((call,next)=>
        {
            var settings=call.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            return settings.GetValue<bool>("LocalCommerce:OccasionsEnabled") && settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled")
                ?next(call):ValueTask.FromResult<object?>(Results.NotFound());
        });

    private static Guid? Person(HttpContext c)=>Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var id)
        && id!=Guid.Empty?id:null;
    private static string? Subject(HttpContext c)=>c.User.FindFirst("sub")?.Value??c.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private static DateTimeOffset Now(HttpContext c)=>
        (c.RequestServices.GetService<TimeProvider>()??TimeProvider.System).GetUtcNow();
    private static Uri Gateway(HttpContext c)=>HostedCheckoutPayment.BaseUrl(c)
        ?? throw new ShopRegistrationException("本店线上收付款暂不可用。",503);
    private static HostedShopCommerce Shop(HttpContext c)=>(HostedShopCommerce)c.Items[typeof(HostedShopCommerce)]!;
}
