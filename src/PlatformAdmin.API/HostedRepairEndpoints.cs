using System.Security.Claims;
using eShop.Chat;

namespace eShop.PlatformAdmin.API;

internal static class HostedRepairEndpoints
{
    internal static void MapHostedRepair(this RouteGroupBuilder routes,RouteGroupBuilder hosted)
    {
        var seller=Group(routes,"/api/repair").WithMetadata(new HostedManagementOperation());
        seller.MapPost("/quotes",async(RepairQuoteInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).PublishRepairQuoteAsync(input,actor,ct)) : Results.Forbid());
        seller.MapGet("/orders/{orderKey:guid}",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            OrderView(await Shop(c).ReadRepairOrderAsync(orderKey,null,ct)));
        seller.MapGet("/orders/{orderKey:guid}/witness-context",(int shopId,Guid orderKey,HttpContext c,
            PlatformAdminRepository r,CancellationToken ct)=>ReadWitnessContextAsync(shopId,orderKey,c,r,true,ct));
        seller.MapPost("/orders/{orderKey:guid}/start",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).StartRepairAsync(orderKey,actor,ct)) : Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/start-repair",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).StartRepairWorkAsync(orderKey,actor,ct,RequireOrderWitness(c))) : Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/change",async(Guid orderKey,RepairChangeInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).ProposeRepairChangeAsync(orderKey,actor,input,ct)) : Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/report",async(Guid orderKey,RepairReportInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor ? Results.Ok(await Shop(c).ReportRepairAsync(orderKey,actor,input,ct,RequireOrderWitness(c))) : Results.Forbid());

        var inspection=Group(routes,"/commerce/repair-inspection/{draftKey:guid}");
        inspection.MapGet("",async(int shopId,Guid draftKey,HttpContext c,CancellationToken ct)=>
            AllowedInspection(c,shopId,draftKey) && Person(c) is not null
                ? Results.Ok(await Shop(c).ReadRepairInspectionAsync(draftKey,ct)) : Results.NotFound());
        inspection.MapGet("/cover",async(int shopId,Guid draftKey,HttpContext c,CancellationToken ct)=>
            AllowedInspection(c,shopId,draftKey) && Person(c) is not null &&
            await Shop(c).ReadRepairInspectionCoverAsync(draftKey,ct) is { } asset
                ? Results.Bytes(asset.Content,asset.MimeType) : Results.NotFound());
        inspection.MapPost("/checkout",async(int shopId,Guid draftKey,RepairInspectionCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(!AllowedInspection(c,shopId,draftKey)) return Results.NotFound();
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutRepairInspectionAsync(draftKey,buyer,subject,input,ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });

        var quotes=Group(routes,"/commerce/repair-quotes/{quoteId:guid}");
        quotes.MapGet("",async(Guid quoteId,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer && await Shop(c).ReadRepairQuoteAsync(quoteId,buyer,ct) is {} quote
                ? Results.Ok(quote) : Results.NotFound());
        quotes.MapPost("/checkout",async(int shopId,Guid quoteId,RepairCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            var order=await shop.CheckoutRepairAsync(quoteId,buyer,subject,input,ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });

        var orders=Group(routes,"/commerce/repair-orders/{orderKey:guid}",true);
        orders.MapGet("",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? OrderView(await Shop(c).ReadRepairOrderAsync(orderKey,buyer,ct)) : Results.Forbid());
        orders.MapGet("/witness-context",(int shopId,Guid orderKey,HttpContext c,
            PlatformAdminRepository r,CancellationToken ct)=>ReadWitnessContextAsync(shopId,orderKey,c,r,false,ct));
        orders.MapGet("/change",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer && await Shop(c).ReadRepairChangeAsync(orderKey,buyer,ct) is {} change
                ? Results.Ok(change) : Results.NotFound());
        orders.MapPost("/change-checkout",async(int shopId,Guid orderKey,RepairChangeCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var gateway=RequireGateway(c);
            var shop=Shop(c);
            if(RequireOrderWitness(c)&&input.Witness is null)
                throw new ShopRegistrationException("请先完成本单加项的私聊及合约见证。",409);
            OrderWitnessProof? proof=null;
            if(input.Witness is {} reference)
            {
                var change=await shop.ReadRepairChangeAsync(orderKey,buyer,ct);
                if(change is null||change.ChangeId!=input.ChangeId||change.Total!=input.ExpectedTotal)
                    throw new ShopRegistrationException("请重新核对本单加项版本和金额。",409);
                var scope=new OrderWitnessScope("repair-change",shopId,orderKey,change.ChangeId);
                proof=await repo.VerifyOrderWitnessAsync(reference.ContactId,subject,buyer,
                    new(scope,reference.ExcerptId,reference.ContractId),ct);
                var owner=await repo.ReadOrderWitnessMerchantAsync(shopId,ct);
                var terms=OrderWitnessDocument.RepairTerms(change.Note,change.LaborMinutes,change.LaborRate,
                    change.PartName,change.PartCount,change.PartPrice,change.Total);
                if(buyer==owner||!proof.MatchesPeople(buyer,owner)||
                    proof.ContractDigest!=WitnessDocument.Digest([OrderWitnessDocument.Create(scope,proof.ExcerptId,proof.ExcerptDigest,terms)]))
                    throw new ShopRegistrationException("见证双方或合约正文与本单加项不一致。",409);
            }
            var order=await shop.CheckoutRepairChangeAsync(orderKey,buyer,subject,input,ct,proof);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });
        orders.MapGet("/report",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer && await Shop(c).ReadRepairReportAsync(orderKey,buyer,ct) is {} report
                ? Results.Ok(report) : Results.NotFound());
        orders.MapPost("/reports/{reportId:guid}/accept",async(Guid orderKey,Guid reportId,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer ? Results.Ok(await Shop(c).AcceptRepairAsync(orderKey,buyer,reportId,ct)) : Results.Forbid());

        var review=Group(hosted,"/api/repair-refunds",true).RequireAuthorization("PlatformAdmin");
        review.MapGet("/{orderKey:guid}",async(Guid orderKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} reviewer && await repo.IsPlatformAdminAsync(reviewer,ct)
                ? OrderView(await Shop(c).ReadRepairOrderAsync(orderKey,null,ct), requireDispute: true) : Results.Forbid());
        review.MapPost("/{orderKey:guid}",async(Guid orderKey,RepairResolution input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} reviewer || !await repo.IsPlatformAdminAsync(reviewer,ct)) return Results.Forbid();
            return Results.Ok(await Shop(c).ResolveRepairAsync(orderKey,reviewer,input,RequireGateway(c),ct));
        });
        review.MapPost("/{orderKey:guid}/inspection",async(Guid orderKey,RepairInspectionResolution input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} reviewer || !await repo.IsPlatformAdminAsync(reviewer,ct)) return Results.Forbid();
            return Results.Ok(await Shop(c).ResolveRepairInspectionAsync(orderKey,reviewer,input,RequireGateway(c),ct));
        });
    }

    private static IResult OrderView(RepairOrderView? order, bool requireDispute = false) =>
        order is null || (requireDispute && order.Dispute is null) ? Results.NotFound() : Results.Ok(order);

    private static async Task<IResult> ReadWitnessContextAsync(int shopId,Guid key,HttpContext c,
        PlatformAdminRepository repository,bool merchant,CancellationToken ct)
    {
        if(!RequireOrderWitness(c)||Person(c) is not {} actor||Subject(c) is not {} subject)return Results.NotFound();
        var owner=await repository.ReadOrderWitnessMerchantAsync(shopId,ct);
        if(merchant!=(actor==owner))return Results.NotFound();
        var commerce=Shop(c);
        var buyer=merchant?await commerce.ReadRepairBuyerAsync(key,ct):actor;
        if(buyer is null||buyer==owner || await commerce.ReadRepairOrderAsync(key,buyer,ct)
            is not {State:"Working",Change:{} change,Dispute:null,Extra:null})return Results.NotFound();
        var contact=await repository.OrderWitnessContactAsync(subject,actor,ct,peerPerson:merchant?buyer:owner);
        var terms=OrderWitnessDocument.RepairTerms(change.Note,change.LaborMinutes,change.LaborRate,
            change.PartName,change.PartCount,change.PartPrice,change.Total);
        return Results.Ok(new OrderWitnessContext(new("repair-change",shopId,key,change.ChangeId),contact,terms));
    }

    private static RouteGroupBuilder Group(RouteGroupBuilder parent,string prefix,bool history=false) => parent.MapGroup(prefix)
        .WithMetadata(new HostedCustomerOperation(history)).AddEndpointFilter((call,next)=>
        {
            var settings=call.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            return settings.GetValue<bool>("LocalCommerce:RepairEnabled") && settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled")
                ? next(call) : ValueTask.FromResult<object?>(Results.NotFound());
        });

    private static Guid? Person(HttpContext c) => Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var person)
        && person!=Guid.Empty ? person : null;
    private static string? Subject(HttpContext c) => c.User.FindFirst("sub")?.Value ?? c.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private static bool AllowedInspection(HttpContext c,int shopId,Guid draftKey)
    {
        var config=c.RequestServices.GetRequiredService<IConfiguration>();
        return c.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment()
            && c.Connection.RemoteIpAddress is { } address && System.Net.IPAddress.IsLoopback(address)
            && shopId==config.GetValue<int>("LocalCommerce:RepairInspectionShopId")
            && draftKey!=Guid.Empty && draftKey==config.GetValue<Guid>("LocalCommerce:RepairInspectionDraftKey");
    }
    private static Uri RequireGateway(HttpContext c) => HostedCheckoutPayment.BaseUrl(c)
        ?? throw new ShopRegistrationException("本店线上收付款暂不可用。",503);
    private static HostedShopCommerce Shop(HttpContext c) => (HostedShopCommerce)c.Items[typeof(HostedShopCommerce)]!;
    private static bool RequireOrderWitness(HttpContext c) =>
        c.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("LocalCommerce:RepairOrderWitnessEnabled");
}
