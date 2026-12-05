using System.Security.Claims;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.PlatformAdmin.API;

internal static class HostedDocumentServiceEndpoints
{
    internal static void MapHostedDocumentServices(this RouteGroupBuilder routes,RouteGroupBuilder hosted)
    {
        var intake=Group(routes,"/commerce/listing-trials/S22/{draftKey:guid}/recording");
        intake.MapGet("",async(Guid draftKey,HttpContext c,CancellationToken ct)=>
            HostedOccasionEndpoints.SampleAllowed(c,"S22",draftKey) && Person(c) is not null
                ? Results.Ok(await Shop(c).ReadTranscriptIntakePlanAsync(draftKey,ct)):Results.NotFound());
        intake.MapGet("/{requestKey:guid}",async(Guid draftKey,Guid requestKey,HttpContext c,CancellationToken ct)=>
        {
            c.Response.Headers.CacheControl="private, no-store";
            return HostedOccasionEndpoints.SampleAllowed(c,"S22",draftKey) && Person(c) is { } buyer
                ? Results.Ok(await Shop(c).ReadTranscriptIntakeAsync(draftKey,requestKey,buyer,Now(c),ct)):Results.NotFound();
        });
        intake.MapPost("",async(Guid draftKey,TranscriptUpload input,HttpContext c,IDataProtectionProvider protection,CancellationToken ct)=>
        {
            if(!HostedOccasionEndpoints.SampleAllowed(c,"S22",draftKey) || Person(c) is not { } buyer) return Results.NotFound();
            var worker=c.RequestServices.GetRequiredService<IConfiguration>().GetValue<Guid?>("LocalCommerce:TranscriptAssignee");
            return Results.Ok(await Shop(c).UploadTranscriptAsync(draftKey,buyer,worker,input,Now(c),protection,ct));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4_000_000));

        var requests=Group(routes,"/commerce/document-requests");
        requests.MapPost("",async(DocumentRequestInput input,HttpContext c,IDataProtectionProvider protection,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer) return Results.Forbid();
            if(input.Category=="S22" && (input.DraftKey is not {} key || !HostedOccasionEndpoints.SampleAllowed(c,"S22",key)))
                return Results.NotFound();
            return Results.Ok(await Shop(c).SubmitDocumentRequestAsync(buyer,input,Now(c),protection,ct));
        });
        requests.MapGet("/{requestKey:guid}/source",async(Guid requestKey,HttpContext c,IDataProtectionProvider protection,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor) return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            return Results.Ok(await Shop(c).ReadDocumentSourceAsync(requestKey,actor,Now(c),protection,ct));
        });
        requests.MapDelete("/{requestKey:guid}/access",async(Guid requestKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(await Shop(c).RevokeDocumentSourceAsync(requestKey,buyer,ct)) : Results.Forbid());
        requests.MapPost("/{requestKey:guid}/quotes",async(Guid requestKey,DocumentQuoteInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} worker ? Results.Ok(await Shop(c).PublishDocumentQuoteAsync(requestKey,worker,input,Now(c),ct)) : Results.Forbid());

        var quotes=Group(routes,"/commerce/document-quotes/{quoteKey:guid}");
        quotes.MapGet("",async(Guid quoteKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).ReadDocumentQuoteAsync(quoteKey,actor,ct)) : Results.Forbid());
        quotes.MapPost("/approve",async(Guid quoteKey,DocumentQuoteApproval input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(await Shop(c).ApproveDocumentQuoteAsync(quoteKey,buyer,input,Now(c),ct)) : Results.Forbid());
        quotes.MapPost("/checkout",async(int shopId,Guid quoteKey,DocumentCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutDocumentAsync(quoteKey,buyer,subject,input,Now(c),ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });

        var orders=Group(routes,"/commerce/document-orders/{orderKey:guid}",true);
        orders.MapGet("",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).ReadDocumentOrderAsync(orderKey,actor,false,ct)) : Results.Forbid());
        orders.MapPost("/lines/{lineKey:guid}/deliver",async(Guid orderKey,Guid lineKey,DocumentFileInput input,HttpContext c,
            IDataProtectionProvider protection,CancellationToken ct)=>
            Person(c) is {} worker ? Results.Ok(await Shop(c).DeliverDocumentAsync(orderKey,lineKey,worker,input,Now(c),protection,ct)) : Results.Forbid());
        orders.MapGet("/lines/{lineKey:guid}/deliveries/{deliveryKey:guid}",async(Guid orderKey,Guid lineKey,Guid deliveryKey,
            HttpContext c,IDataProtectionProvider protection,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor) return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            return Results.Ok(await Shop(c).ReadDocumentDeliveryAsync(orderKey,lineKey,deliveryKey,actor,protection,ct));
        });
        orders.MapPost("/lines/{lineKey:guid}/revise",async(Guid orderKey,Guid lineKey,DocumentRevision input,HttpContext c,
            IDataProtectionProvider protection,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(await Shop(c).RequestDocumentRevisionAsync(orderKey,lineKey,buyer,input,Now(c),protection,ct)) : Results.Forbid());
        orders.MapGet("/lines/{lineKey:guid}/deliveries/{deliveryKey:guid}/revision",async(Guid orderKey,Guid lineKey,Guid deliveryKey,
            HttpContext c,IDataProtectionProvider protection,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor) return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            return Results.Ok(await Shop(c).ReadDocumentRevisionAsync(orderKey,lineKey,deliveryKey,actor,protection,ct));
        });
        orders.MapPost("/lines/{lineKey:guid}/deliveries/{deliveryKey:guid}/accept",async(Guid orderKey,Guid lineKey,Guid deliveryKey,
            HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(await Shop(c).AcceptDocumentAsync(orderKey,lineKey,deliveryKey,buyer,ct)) : Results.Forbid());
        orders.MapPost("/settle",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(await Shop(c).SettleDocumentsAsync(orderKey,buyer,Now(c),RequireGateway(c),ct)) : Results.Forbid());

        var providers=Group(hosted,"/api/document-providers",true).RequireAuthorization("PlatformAdmin");
        providers.MapPost("",async(DocumentProviderInput input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            await ReviewerAsync(c,repo,ct) is {} reviewer
                ? Results.Ok(await Shop(c).ReviewDocumentProviderAsync(reviewer,input,Now(c),ct)) : Results.Forbid());
        var review=Group(hosted,"/api/document-review/{orderKey:guid}",true).RequireAuthorization("PlatformAdmin");
        review.MapGet("",async(Guid orderKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            await ReviewerAsync(c,repo,ct) is {} reviewer
                ? Results.Ok(await Shop(c).ReadDocumentOrderAsync(orderKey,reviewer,true,ct)) : Results.Forbid());
        review.MapPost("",ResolveAsync);
        review.MapPost("/resolve",ResolveAsync);
    }

    private static async Task<IResult> ResolveAsync(Guid orderKey,DocumentResolution input,HttpContext c,
        PlatformAdminRepository repo,CancellationToken ct)=>await ReviewerAsync(c,repo,ct) is {} reviewer
            ? Results.Ok(await Shop(c).ResolveDocumentsAsync(orderKey,reviewer,input,Now(c),RequireGateway(c),ct)) : Results.Forbid();

    private static RouteGroupBuilder Group(RouteGroupBuilder parent,string prefix,bool history=false)=>parent.MapGroup(prefix)
        .WithMetadata(new HostedCustomerOperation(history)).AddEndpointFilter((call,next)=>
        {
            var settings=call.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            return settings.GetValue<bool>("LocalCommerce:DocumentServicesEnabled") && settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled")
                ? next(call) : ValueTask.FromResult<object?>(Results.NotFound());
        });

    private static Guid? Person(HttpContext c)=>Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var person)
        && person!=Guid.Empty ? person : null;
    private static async Task<Guid?> ReviewerAsync(HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        Person(c) is {} actor && await repo.IsPlatformAdminAsync(actor,ct) ? actor : null;
    private static string? Subject(HttpContext c)=>c.User.FindFirst("sub")?.Value??c.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private static DateTimeOffset Now(HttpContext c)=>
        (c.RequestServices.GetService<TimeProvider>()??TimeProvider.System).GetUtcNow();
    private static Uri RequireGateway(HttpContext c)=>HostedCheckoutPayment.BaseUrl(c)
        ?? throw new ShopRegistrationException("本店线上收付款暂不可用。",503);
    private static HostedShopCommerce Shop(HttpContext c)=>(HostedShopCommerce)c.Items[typeof(HostedShopCommerce)]!;
}
