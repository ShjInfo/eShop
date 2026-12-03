using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.PlatformAdmin.API;

internal static class HostedReferralEndpoints
{
    internal static void MapHostedReferrals(this RouteGroupBuilder routes,RouteGroupBuilder hosted)
    {
        var seller=Group(routes,"/api/referral-quotes").WithMetadata(new HostedManagementOperation());
        seller.MapPost("",async(ReferralQuoteInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).PublishReferralAsync(actor,input,Now(c),ct)):Results.Forbid());

        var offers=Group(routes,"/commerce/referral-quotes/{quoteKey:guid}",true);
        offers.MapGet("",async(Guid quoteKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).ReadReferralAsync(quoteKey,actor,ct)):Results.Forbid());
        offers.MapGet("/authorization",async(Guid quoteKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).ReadReferralAuthorizationAsync(quoteKey,actor,ct)):Results.Forbid());
        offers.MapPost("/authorization",async(Guid quoteKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).SetReferralAuthorizationAsync(quoteKey,actor,true,Now(c),ct)):Results.Forbid());
        offers.MapDelete("/authorization",async(Guid quoteKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).SetReferralAuthorizationAsync(quoteKey,actor,false,Now(c),ct)):Results.Forbid());
        offers.MapPost("/approve",async(Guid quoteKey,ReferralApproval input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).ApproveReferralAsync(quoteKey,actor,input,Now(c),ct)):Results.Forbid());
        offers.MapPost("/checkout",async(int shopId,Guid quoteKey,ReferralCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutReferralBaseAsync(quoteKey,buyer,subject,input,Now(c),ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });

        var orders=Group(routes,"/commerce/referral-orders/{orderKey:guid}",true);
        orders.MapPost("/proof",async(Guid orderKey,ReferralProofInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).RecordReferralProofAsync(orderKey,actor,input,Now(c),ct)):Results.Forbid());
        orders.MapPost("/proof/{proofKey:guid}/accept",async(Guid orderKey,Guid proofKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).AcceptReferralProofAsync(orderKey,proofKey,actor,ct)):Results.Forbid());
        orders.MapPost("/evidence",async(Guid orderKey,ReferralEvidenceInput input,HttpContext c,IDataProtectionProvider protection,CancellationToken ct)=>
            Person(c) is {} actor
                ?Results.Ok(await Shop(c).SubmitReferralEvidenceAsync(orderKey,actor,input,Now(c),protection,ct)):Results.Forbid());
        orders.MapGet("/evidence/{evidenceKey:guid}",async(Guid orderKey,Guid evidenceKey,HttpContext c,
            IDataProtectionProvider protection,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor) return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            return Results.Ok(await Shop(c).ReadReferralEvidenceAsync(orderKey,evidenceKey,actor,false,protection,ct));
        });
        orders.MapPost("/evidence/{evidenceKey:guid}/confirm",async(Guid orderKey,Guid evidenceKey,ReferralEvidenceConfirmation input,
            HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).ConfirmReferralEvidenceAsync(orderKey,evidenceKey,actor,input,ct)):Results.Forbid());
        orders.MapPost("/result-checkout",async(int shopId,Guid orderKey,ReferralResultCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutReferralResultAsync(orderKey,buyer,subject,input,ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });
        orders.MapPost("/settle",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).SettleReferralAsync(orderKey,buyer,Now(c),RequireGateway(c),ct)):Results.Forbid());

        var review=Group(hosted,"/api/referral-review/{orderKey:guid}",true).RequireAuthorization("PlatformAdmin");
        review.MapGet("/evidence/{evidenceKey:guid}",async(Guid orderKey,Guid evidenceKey,HttpContext c,PlatformAdminRepository repo,
            IDataProtectionProvider protection,CancellationToken ct)=>
        {
            if(await ReviewerAsync(c,repo,ct) is not {} reviewer) return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            return Results.Ok(await Shop(c).ReadReferralEvidenceAsync(orderKey,evidenceKey,reviewer,true,protection,ct));
        });
        review.MapPost("/evidence/{evidenceKey:guid}/verify",async(Guid orderKey,Guid evidenceKey,ReferralEvidenceVerification input,
            HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            await ReviewerAsync(c,repo,ct) is {} reviewer
                ?Results.Ok(await Shop(c).VerifyReferralEvidenceAsync(orderKey,evidenceKey,reviewer,input,ct)):Results.Forbid());
        review.MapPost("/resolve",async(Guid orderKey,ReferralResolution input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            await ReviewerAsync(c,repo,ct) is {} reviewer
                ?Results.Ok(await Shop(c).ResolveReferralAsync(orderKey,reviewer,input,Now(c),RequireGateway(c),ct)):Results.Forbid());
    }

    private static RouteGroupBuilder Group(RouteGroupBuilder parent,string prefix,bool history=false)=>parent.MapGroup(prefix)
        .WithMetadata(new HostedCustomerOperation(history)).AddEndpointFilter((call,next)=>
        {
            var settings=call.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            return settings.GetValue<bool>("LocalCommerce:ReferralsEnabled") && settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled")
                ? next(call) : ValueTask.FromResult<object?>(Results.NotFound());
        });

    private static Guid? Person(HttpContext c)=>Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var id)
        && id!=Guid.Empty?id:null;
    private static string? Subject(HttpContext c)=>c.User.FindFirst("sub")?.Value??c.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private static async Task<Guid?> ReviewerAsync(HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        Person(c) is {} actor && await repo.IsPlatformAdminAsync(actor,ct)?actor:null;
    private static DateTimeOffset Now(HttpContext c)=>
        (c.RequestServices.GetService<TimeProvider>()??TimeProvider.System).GetUtcNow();
    private static Uri RequireGateway(HttpContext c)=>HostedCheckoutPayment.BaseUrl(c)
        ?? throw new ShopRegistrationException("本店线上收付款暂不可用。",503);
    private static HostedShopCommerce Shop(HttpContext c)=>(HostedShopCommerce)c.Items[typeof(HostedShopCommerce)]!;
}
