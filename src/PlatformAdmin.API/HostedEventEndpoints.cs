using System.Security.Claims;

namespace eShop.PlatformAdmin.API;

internal static class HostedEventEndpoints
{
    internal static void MapHostedEvents(this RouteGroupBuilder routes,RouteGroupBuilder hosted)
    {
        var seller=Group(routes,"/api/event-sessions").WithMetadata(new HostedManagementOperation());
        seller.MapPost("",async(EventSessionInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).PublishEventSessionAsync(actor,input,Now(c),ct)):Results.Forbid());
        seller.MapPost("/{sessionKey:guid}/cancel",async(Guid sessionKey,EventCancellation input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).CancelEventSessionAsync(sessionKey,actor,input,Now(c),HostedCheckoutPayment.BaseUrl(c),ct)):Results.Forbid());
        seller.MapPost("/registrations/{registrationKey:guid}/seats/{seatKey:guid}/check-in",
            async(Guid registrationKey,Guid seatKey,EventAdmissionInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} actor?Results.Ok(await Shop(c).CheckInEventSeatAsync(registrationKey,seatKey,actor,input,Now(c),ct)):Results.Forbid());

        var sessions=Group(routes,"/commerce/event-sessions/{sessionKey:guid}");
        sessions.MapGet("",async(Guid sessionKey,HttpContext c,CancellationToken ct)=>
            Person(c).HasValue?Results.Ok(await Shop(c).ReadEventSessionAsync(sessionKey,ct)):Results.Forbid());
        sessions.MapPost("/register",async(int shopId,Guid sessionKey,EventRegistrationInput input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=HostedCheckoutPayment.BaseUrl(c);
            var shop=Shop(c);
            var registration=await shop.RegisterEventAsync(sessionKey,buyer,subject,input,Now(c),gateway is not null,ct);
            return Results.Ok(registration.Order is null?registration:
                registration with{Order=await HostedCheckoutPayment.StartAsync(shop,shopId,registration.Order,gateway,logger,ct)});
        });
        var registrations=Group(routes,"/commerce/event-registrations/{registrationKey:guid}",true);
        registrations.MapGet("",async(Guid registrationKey,HttpContext c,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            return Results.Ok(await Shop(c).ReadEventRegistrationAsync(registrationKey,buyer,subject,ct));
        });
        registrations.MapPost("/settle",async(Guid registrationKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).CompleteEventRegistrationAsync(registrationKey,buyer,null,Now(c),Gateway(c),ct)):Results.Forbid());

        var review=Group(hosted,"/api/event-registration-review/{registrationKey:guid}",true).RequireAuthorization("PlatformAdmin");
        review.MapPost("/resolve",async(Guid registrationKey,EventDisputeResolution input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} actor && await repo.IsPlatformAdminAsync(actor,ct)
                ?Results.Ok(await Shop(c).CompleteEventRegistrationAsync(registrationKey,actor,input,Now(c),Gateway(c),ct)):Results.Forbid());
    }

    private static RouteGroupBuilder Group(RouteGroupBuilder parent,string path,bool history=false)=>parent.MapGroup(path)
        .WithMetadata(new HostedCustomerOperation(history)).AddEndpointFilter((call,next)=>
        {
            var settings=call.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            return settings.GetValue<bool>("LocalCommerce:EventsEnabled") && settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled")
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
