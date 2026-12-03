using System.Security.Claims;

namespace eShop.PlatformAdmin.API;

internal static class HostedCrewEndpoints
{
    internal static void MapHostedCrew(this RouteGroupBuilder routes,RouteGroupBuilder hosted)
    {
        var seller=Group(routes,"/api/crew").WithMetadata(new HostedManagementOperation());
        seller.MapPost("/quotes",async(CrewQuoteInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).PublishCrewAsync(input,actor,Now(c),ct)) : Results.Forbid());
        seller.MapPost("/orders/{key:guid}/extra",async(Guid key,CrewExtraInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).ProposeCrewExtraAsync(key,actor,input,Now(c),ct)) : Results.Forbid());
        seller.MapPost("/orders/{key:guid}/absences/{worker:guid}",async(Guid key,Guid worker,CrewAbsence input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).ReportCrewAsync(key,actor,worker,new(0,0,input.Note),true,Now(c),ct)) : Results.Forbid());

        var quotes=Group(routes,"/commerce/crew-quotes/{quoteId:guid}");
        quotes.MapGet("",async(Guid quoteId,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer && await Shop(c).ReadCrewQuoteAsync(quoteId,buyer,ct) is {} quote ? Results.Ok(quote) : Results.NotFound());
        quotes.MapPost("/checkout",async(int shopId,Guid quoteId,CrewCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutCrewAsync(quoteId,buyer,subject,input,Now(c),ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });

        var orders=Group(routes,"/commerce/crew-orders/{key:guid}",true);
        orders.MapGet("",async(Guid key,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).ReadCrewAsync(key,actor,ct)) : Results.Forbid());
        orders.MapPost("/extra-checkout",async(int shopId,Guid key,CrewExtraCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutCrewExtraAsync(key,buyer,subject,input,Now(c),ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });
        orders.MapPost("/check-in",async(Guid key,HttpContext c,CancellationToken ct)=>
            Person(c) is {} worker ? Results.Ok(new{checkedInAt=await Shop(c).StampCrewAsync(key,worker,false,Now(c),ct)}) : Results.Forbid());
        orders.MapPost("/check-out",async(Guid key,HttpContext c,CancellationToken ct)=>
            Person(c) is {} worker ? Results.Ok(new{checkedOutAt=await Shop(c).StampCrewAsync(key,worker,true,Now(c),ct)}) : Results.Forbid());
        orders.MapPost("/report",async(Guid key,CrewReportInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} worker ? Results.Ok(await Shop(c).ReportCrewAsync(key,worker,worker,input,false,Now(c),ct)) : Results.Forbid());
        orders.MapPost("/reports/{reportKey:guid}/confirm",async(Guid key,Guid reportKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(new{reportKey=await Shop(c).ConfirmCrewAsync(key,buyer,reportKey,ct)}) : Results.Forbid());
        orders.MapPost("/settle",async(Guid key,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(await Shop(c).SettleCrewAsync(key,buyer,RequireGateway(c),ct)) : Results.Forbid());

        orders.MapPost("/cancel-consultation",async(Guid key,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(await Shop(c).CancelConsultationAsync(key,buyer,Now(c),RequireGateway(c),ct)) : Results.Forbid());

        var consult=Group(hosted,"/api/consultation-providers",true).RequireAuthorization("PlatformAdmin");
        consult.MapPost("",async(ConsultationProviderInput input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} reviewer || !await repo.IsPlatformAdminAsync(reviewer,ct)) return Results.Forbid();
            return Results.Ok(await Shop(c).ReviewConsultantAsync(reviewer,input,Now(c),ct));
        });

        var review=Group(hosted,"/api/crew-review",true).RequireAuthorization("PlatformAdmin");
        review.MapPost("/{key:guid}",async(Guid key,CrewResolution input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} reviewer || !await repo.IsPlatformAdminAsync(reviewer,ct)) return Results.Forbid();
            return Results.Ok(await Shop(c).ResolveCrewAsync(key,reviewer,input,RequireGateway(c),ct));
        });
    }

    private static RouteGroupBuilder Group(RouteGroupBuilder parent,string prefix,bool history=false)=>parent.MapGroup(prefix)
        .WithMetadata(new HostedCustomerOperation(history)).AddEndpointFilter((call,next)=>
        {
            var settings=call.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            return settings.GetValue<bool>("LocalCommerce:CrewEnabled") && settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled")
                ? next(call) : ValueTask.FromResult<object?>(Results.NotFound());
        });

    private static Guid? Person(HttpContext c)=>Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var person)
        && person!=Guid.Empty ? person : null;
    private static string? Subject(HttpContext c)=>c.User.FindFirst("sub")?.Value??c.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private static DateTimeOffset Now(HttpContext c)=>
        (c.RequestServices.GetService<TimeProvider>()??TimeProvider.System).GetUtcNow();
    private static Uri RequireGateway(HttpContext c)=>HostedCheckoutPayment.BaseUrl(c)
        ?? throw new ShopRegistrationException("本店线上收付款暂不可用。",503);
    private static HostedShopCommerce Shop(HttpContext c)=>(HostedShopCommerce)c.Items[typeof(HostedShopCommerce)]!;
    internal sealed record CrewAbsence(string Note);
}
