using System.Security.Claims;
using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

internal static class HostedOccasionEndpoints
{
    internal static void MapHostedOccasions(this RouteGroupBuilder routes,RouteGroupBuilder hosted)
    {
        var seller=Group(routes,"/api/occasion").WithMetadata(new HostedManagementOperation());
        seller.MapPost("/quotes",async(OccasionQuoteInput input,HttpContext c,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor) return Results.Forbid();
            if(HostedShopCommerce.IsSampleService(input.Category) &&
                (input.DraftKey is not {} draftKey || !SampleAllowed(c,input.Category,draftKey))) return Results.NotFound();
            return Results.Ok(await Shop(c).PublishOccasionAsync(actor,input,Now(c),ct));
        });
        seller.MapGet("/orders/{orderKey:guid}/maintenance-faults/{faultKey:guid}",
            async(Guid orderKey,Guid faultKey,HttpContext c,CancellationToken ct)=>
                Person(c) is {} worker?Results.Ok(await Shop(c).ReadMaintenanceFaultAsync(orderKey,faultKey,worker,true,Now(c),ct)):Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/maintenance-faults/{faultKey:guid}/respond",
            async(Guid orderKey,Guid faultKey,MaintenanceFaultResponse input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} worker?Results.Ok(await Shop(c).RespondMaintenanceFaultAsync(orderKey,faultKey,worker,input,Now(c),ct)):Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/lines/{lineKey:guid}/handoff",
            async(Guid orderKey,Guid lineKey,SampleServiceHandoffInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} actor?Results.Ok(await Shop(c).RecordSampleHandoffAsync(orderKey,lineKey,actor,input,Now(c),ct)):Results.Forbid());
        seller.MapGet("/orders/{orderKey:guid}/lines/{lineKey:guid}/handoff",async(Guid orderKey,Guid lineKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).ReadSampleHandoffAsync(orderKey,lineKey,actor,true,ct)):Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/lines/{lineKey:guid}/work",
            async(Guid orderKey,Guid lineKey,SampleServiceWorkInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} actor?Results.Ok(await Shop(c).RecordSampleWorkAsync(orderKey,lineKey,actor,input,Now(c),ct)):Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/lines/{lineKey:guid}/supplement",
            async(Guid orderKey,Guid lineKey,SampleServiceSupplementInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} actor?Results.Ok(await Shop(c).ProposeSampleSupplementAsync(orderKey,lineKey,actor,input,Now(c),ct)):Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/lines/{lineKey:guid}/substitute",
            async(Guid orderKey,Guid lineKey,OccasionSubstitutionInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} actor?Results.Ok(await Shop(c).ProposeOccasionSubstituteAsync(orderKey,lineKey,actor,input,Now(c),ct)):Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/garden-terminations",
            async(Guid orderKey,GardenTerminationProposal input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} owner?Results.Ok(await Shop(c).ProposeGardenTerminationAsync(orderKey,owner,input,Now(c),ct)):Results.Forbid());
        seller.MapGet("/orders/{orderKey:guid}/garden-terminations/{agreementKey:guid}",
            async(Guid orderKey,Guid agreementKey,HttpContext c,CancellationToken ct)=>
                Person(c) is {} owner?Results.Ok(await Shop(c).ReadGardenTerminationAsync(orderKey,agreementKey,owner,true,ct)):Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/lines/{lineKey:guid}/garden-reschedule",
            async(Guid orderKey,Guid lineKey,GardenRescheduleInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} actor?Results.Ok(await Shop(c).ProposeGardenRescheduleAsync(orderKey,lineKey,actor,input,Now(c),ct)):Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/delegation-files/receipt",async(Guid orderKey,DelegationFileInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).SaveDelegationFileAsync(orderKey,actor,input,true,Now(c),Custody(c),ct)):Results.Forbid())
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2*HostedShopCommerce.DelegationFileLimit));
        seller.MapGet("/orders/{orderKey:guid}/delegation-files/{fileKey:guid}",async(Guid orderKey,Guid fileKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?CustodyDownload(c,await Shop(c).ReadDelegationFileAsync(orderKey,actor,fileKey,Now(c),Custody(c),ct,worker:true)):Results.Forbid());
        seller.MapGet("/orders/{orderKey:guid}/fulfillment", (Guid orderKey, HttpContext c, CancellationToken ct) =>
            ServiceFulfillmentViewAsync(orderKey, c, true, ct));

        var delegation = Group(routes,"/api/delegation-assigned/{orderKey:guid}");
        delegation.MapPost("/lines/{lineKey:guid}/handoff",
            async(Guid orderKey,Guid lineKey,SampleServiceHandoffInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} actor?Results.Ok(await Shop(c).RecordSampleHandoffAsync(orderKey,lineKey,actor,input,Now(c),ct,requiredCategory:"S20")):Results.Forbid());
        delegation.MapPost("/lines/{lineKey:guid}/work",
            async(Guid orderKey,Guid lineKey,SampleServiceWorkInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} actor?Results.Ok(await Shop(c).RecordSampleWorkAsync(orderKey,lineKey,actor,input,Now(c),ct,requiredCategory:"S20")):Results.Forbid());
        delegation.MapPost("/delegation-files/receipt",async(Guid orderKey,DelegationFileInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).SaveDelegationFileAsync(orderKey,actor,input,true,Now(c),Custody(c),ct)):Results.Forbid())
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2*HostedShopCommerce.DelegationFileLimit));
        delegation.MapGet("/delegation-files/{fileKey:guid}",async(Guid orderKey,Guid fileKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?CustodyDownload(c,await Shop(c).ReadDelegationFileAsync(orderKey,actor,fileKey,Now(c),Custody(c),ct,worker:true)):Results.Forbid());

        var quotes=Group(routes,"/commerce/occasion-quotes/{quoteKey:guid}");
        quotes.MapPost("/decline",async(Guid quoteKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).DeclineSampleSupplementAsync(quoteKey,buyer,ct)):Results.Forbid());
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
        orders.MapPost("/maintenance-faults",
            async(Guid orderKey,MaintenanceFaultInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} buyer?Results.Ok(await Shop(c).ReportMaintenanceFaultAsync(orderKey,buyer,input,Now(c),ct)):Results.Forbid());
        orders.MapGet("/maintenance-faults/{faultKey:guid}",
            async(Guid orderKey,Guid faultKey,HttpContext c,CancellationToken ct)=>
                Person(c) is {} buyer?Results.Ok(await Shop(c).ReadMaintenanceFaultAsync(orderKey,faultKey,buyer,false,Now(c),ct)):Results.Forbid());
        orders.MapGet("/fulfillment", (Guid orderKey, bool? assigned, HttpContext c, CancellationToken ct) =>
            ServiceFulfillmentViewAsync(orderKey, c, assigned == true, ct));
        orders.MapPost("/delegation-files/material",async(Guid orderKey,DelegationFileInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).SaveDelegationFileAsync(orderKey,buyer,input,false,Now(c),Custody(c),ct)):Results.Forbid())
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2*HostedShopCommerce.DelegationFileLimit));
        orders.MapGet("/delegation-files/{fileKey:guid}",async(Guid orderKey,Guid fileKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?CustodyDownload(c,await Shop(c).ReadDelegationFileAsync(orderKey,buyer,fileKey,Now(c),Custody(c),ct)):Results.Forbid());
        var boarding=orders.MapGroup("/boarding");
        boarding.MapGet("",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor) return Results.Forbid();
            c.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(await Shop(c).ReadBoardingAsync(orderKey,actor,ct));
        });
        boarding.MapPost("/authorization",async(Guid orderKey,BoardingAuthorizationInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).AuthorizeBoardingAsync(orderKey,buyer,input,Now(c),ct)):Results.Forbid());
        boarding.MapPost("/pickup-authorization",async(Guid orderKey,BoardingPickupInput input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} buyer) return Results.Forbid();
            var activeDelegate=await repo.IsActivePersonAsync(input.DelegatePersonId,ct);
            return Results.Ok(await Shop(c).AuthorizeBoardingPickupAsync(orderKey,buyer,input,activeDelegate,Now(c),ct));
        });
        boarding.MapDelete("/pickup-authorization/{authorizationKey:guid}",async(Guid orderKey,Guid authorizationKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).RevokeBoardingPickupAsync(orderKey,authorizationKey,buyer,Now(c),ct)):Results.Forbid());
        boarding.MapPost("/intake",async(Guid orderKey,BoardingTransferInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} worker?Results.Ok(await Shop(c).OfferBoardingTransferAsync(orderKey,worker,input,Now(c),false,Custody(c),ct)):Results.Forbid())
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2*HostedShopCommerce.InspectionPhotoLimit));
        boarding.MapPost("/intake/{transferKey:guid}/confirm",async(Guid orderKey,Guid transferKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ConfirmBoardingTransferAsync(orderKey,transferKey,buyer,Now(c),false,ct)):Results.Forbid());
        boarding.MapPost("/return",async(Guid orderKey,BoardingTransferInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} worker?Results.Ok(await Shop(c).OfferBoardingTransferAsync(orderKey,worker,input,Now(c),true,Custody(c),ct)):Results.Forbid())
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2*HostedShopCommerce.InspectionPhotoLimit));
        boarding.MapPost("/return/{transferKey:guid}/confirm",async(Guid orderKey,Guid transferKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ConfirmBoardingTransferAsync(orderKey,transferKey,buyer,Now(c),true,ct)):Results.Forbid());
        boarding.MapGet("/return/{transferKey:guid}/pickup",async(Guid orderKey,Guid transferKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor || !await repo.IsActivePersonAsync(actor,ct)) return Results.Forbid();
            c.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(await Shop(c).ReadOrConfirmBoardingPickupAsync(orderKey,transferKey,actor,Now(c),false,ct));
        });
        boarding.MapPost("/return/{transferKey:guid}/pickup",async(Guid orderKey,Guid transferKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} actor && await repo.IsActivePersonAsync(actor,ct)
                ?Results.Ok(await Shop(c).ReadOrConfirmBoardingPickupAsync(orderKey,transferKey,actor,Now(c),true,ct)):Results.Forbid());
        boarding.MapGet("/transfers/{transferKey:guid}/photo",async(Guid orderKey,Guid transferKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?CustodyDownload(c,await Shop(c).ReadBoardingPhotoAsync(orderKey,transferKey,actor,Now(c),Custody(c),ct)):Results.Forbid());
        boarding.MapGet("/return/{transferKey:guid}/pickup/photo",async(Guid orderKey,Guid transferKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} actor && await repo.IsActivePersonAsync(actor,ct)
                ?CustodyDownload(c,await Shop(c).ReadBoardingPhotoAsync(orderKey,transferKey,actor,Now(c),Custody(c),ct,pickup:true)):Results.Forbid());
        boarding.MapPost("/days/{lineKey:guid}",async(Guid orderKey,Guid lineKey,BoardingDailyInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} worker?Results.Ok(await Shop(c).ReportBoardingDayAsync(orderKey,lineKey,worker,input,Now(c),ct)):Results.Forbid());
        orders.MapGet("/lines/{lineKey:guid}/visit-access",async(Guid orderKey,Guid lineKey,HttpContext c,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor) return Results.Forbid();
            c.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(await Shop(c).ReadCareVisitAccessAsync(orderKey,lineKey,actor,Now(c),ct));
        });
        orders.MapPost("/lines/{lineKey:guid}/visit-check-in",
            async(Guid orderKey,Guid lineKey,SampleServiceHandoffInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} worker?Results.Ok(await Shop(c).RecordSampleHandoffAsync(orderKey,lineKey,worker,input,Now(c),ct,requiredCategory:"S21")):Results.Forbid());
        orders.MapPost("/lines/{lineKey:guid}/visit-work",
            async(Guid orderKey,Guid lineKey,SampleServiceWorkInput input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} worker?Results.Ok(await Shop(c).RecordSampleWorkAsync(orderKey,lineKey,worker,input,Now(c),ct,requiredCategory:"S21")):Results.Forbid());
        orders.MapGet("/lines/{lineKey:guid}/handoff",async(Guid orderKey,Guid lineKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ReadSampleHandoffAsync(orderKey,lineKey,buyer,false,ct)):Results.Forbid());
        orders.MapPost("/lines/{lineKey:guid}/handoff/{handoffKey:guid}/confirm",
            async(Guid orderKey,Guid lineKey,Guid handoffKey,HttpContext c,CancellationToken ct)=>
                Person(c) is {} buyer?Results.Ok(await Shop(c).ConfirmSampleHandoffAsync(orderKey,lineKey,buyer,handoffKey,Now(c),ct)):Results.Forbid());
        orders.MapGet("",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ReadOccasionOrderAsync(orderKey,buyer,ct)):Results.Forbid());
        orders.MapGet("/changes/{changeKey:guid}",async(Guid orderKey,Guid changeKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ReadOccasionSubstituteAsync(orderKey,changeKey,buyer,ct)):Results.Forbid());
        orders.MapPost("/changes/{changeKey:guid}",async(Guid orderKey,Guid changeKey,OccasionSubstitutionDecision input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).DecideOccasionSubstituteAsync(orderKey,changeKey,buyer,input,Now(c),ct)):Results.Forbid());
        orders.MapGet("/garden-terminations/{agreementKey:guid}",
            async(Guid orderKey,Guid agreementKey,HttpContext c,CancellationToken ct)=>
                Person(c) is {} buyer?Results.Ok(await Shop(c).ReadGardenTerminationAsync(orderKey,agreementKey,buyer,false,ct)):Results.Forbid());
        orders.MapPost("/garden-terminations/{agreementKey:guid}",
            async(Guid orderKey,Guid agreementKey,GardenTerminationDecision input,HttpContext c,CancellationToken ct)=>
                Person(c) is {} buyer?Results.Ok(await Shop(c).DecideGardenTerminationAsync(orderKey,agreementKey,buyer,input,Now(c),Gateway(c),ct)):Results.Forbid());
        orders.MapGet("/garden-reschedules/{changeKey:guid}",async(Guid orderKey,Guid changeKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ReadGardenRescheduleAsync(orderKey,changeKey,buyer,ct)):Results.Forbid());
        orders.MapPost("/garden-reschedules/{changeKey:guid}",async(Guid orderKey,Guid changeKey,GardenRescheduleDecision input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).DecideGardenRescheduleAsync(orderKey,changeKey,buyer,input,Now(c),ct)):Results.Forbid());
        orders.MapPost("/lines/{lineKey:guid}/proof",async(Guid orderKey,Guid lineKey,OccasionProofInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} worker?Results.Ok(await Shop(c).ReportOccasionProofAsync(orderKey,lineKey,worker,input,Now(c),ct)):Results.Forbid());
        orders.MapPost("/lines/{lineKey:guid}/inspection-photo",async(Guid orderKey,Guid lineKey,InspectionPhotoInput input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} worker?Results.Ok(await Shop(c).SaveInspectionPhotoAsync(orderKey,lineKey,worker,input,Now(c),Custody(c),ct)):Results.Forbid())
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2*HostedShopCommerce.InspectionPhotoLimit));
        orders.MapGet("/lines/{lineKey:guid}/inspection-photo/{photoKey:guid}",async(Guid orderKey,Guid lineKey,Guid photoKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?CustodyDownload(c,await Shop(c).ReadInspectionPhotoAsync(orderKey,lineKey,photoKey,actor,Custody(c),ct)):Results.Forbid());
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
        orders.MapGet("/hot-dish",async(Guid orderKey,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).ReadHotDishAsync(orderKey,buyer,ct)):Results.Forbid());
        orders.MapPost("/hot-dish/refuse",async(Guid orderKey,HotDishAction input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} buyer?Results.Ok(await Shop(c).RefuseFoodHandoffAsync(orderKey,buyer,input.Key,Now(c),ct)):Results.Forbid());
        orders.MapPost("/hot-dish/{action}",async(Guid orderKey,string action,HotDishAction input,HttpContext c,CancellationToken ct)=>
            Person(c) is {} actor?Results.Ok(await Shop(c).RecordHotDishAsync(orderKey,action,actor,input,Now(c),ct)):Results.Forbid());

        var review=Group(hosted,"/api/occasion-review/{orderKey:guid}",true).RequireAuthorization("PlatformAdmin");
        review.MapGet("/lines/{lineKey:guid}/inspection-photo/{photoKey:guid}",async(Guid orderKey,Guid lineKey,Guid photoKey,HttpContext c,
            PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} actor && await repo.IsPlatformAdminAsync(actor,ct)
                ?CustodyDownload(c,await Shop(c).ReadInspectionPhotoAsync(orderKey,lineKey,photoKey,actor,Custody(c),ct,review:true)):Results.Forbid());
        review.MapGet("/delegation-files/{fileKey:guid}",async(Guid orderKey,Guid fileKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} actor && await repo.IsPlatformAdminAsync(actor,ct)
                ?CustodyDownload(c,await Shop(c).ReadDelegationFileAsync(orderKey,actor,fileKey,Now(c),Custody(c),ct,review:true)):Results.Forbid());
        review.MapGet("/boarding",async(Guid orderKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor || !await repo.IsPlatformAdminAsync(actor,ct)) return Results.Forbid();
            c.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(await Shop(c).ReadBoardingAsync(orderKey,actor,ct,review:true));
        });
        review.MapGet("/boarding/transfers/{transferKey:guid}/photo",async(Guid orderKey,Guid transferKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} actor && await repo.IsPlatformAdminAsync(actor,ct)
                ?CustodyDownload(c,await Shop(c).ReadBoardingPhotoAsync(orderKey,transferKey,actor,Now(c),Custody(c),ct,review:true)):Results.Forbid());
        review.MapGet("",async(Guid orderKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} actor && await repo.IsPlatformAdminAsync(actor,ct)
                ?Results.Ok(await Shop(c).ReadOccasionOrderAsync(orderKey,actor,ct,review:true)):Results.Forbid());
        review.MapGet("/lines/{lineKey:guid}/proof",async(Guid orderKey,Guid lineKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor || !await repo.IsPlatformAdminAsync(actor,ct)) return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            return Results.Ok(await Shop(c).ReadOccasionProofAsync(orderKey,lineKey,actor,ct,review:true));
        });
        review.MapGet("/lines/{lineKey:guid}/handoff",async(Guid orderKey,Guid lineKey,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(Person(c) is not {} actor || !await repo.IsPlatformAdminAsync(actor,ct)) return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            return Results.Ok(await Shop(c).ReadSampleHandoffAsync(orderKey,lineKey,actor,false,ct,review:true));
        });
        review.MapPost("/resolve",async(Guid orderKey,OccasionReview input,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
            Person(c) is {} actor && await repo.IsPlatformAdminAsync(actor,ct)
                ?Results.Ok(await Shop(c).CompleteOccasionAsync(orderKey,actor,input,Now(c),Gateway(c),ct)):Results.Forbid());
        var sample=Group(routes,"/commerce/sample-services/{category}/{draftKey:guid}");
        var trials=Group(routes,"/commerce/listing-trials/{category}/{draftKey:guid}");
        trials.MapGet("",async(string category,Guid draftKey,Guid? quoteKey,HttpContext c,CancellationToken ct)=>
            (HostedShopCommerce.IsPreparedFood(category) || category is "S19" or "S20" or "S21" or "S23" or "S24" or "S26" or "S27" or "S29" or "S30" or "S31" or "S32"
                || category=="S22" && c.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("LocalCommerce:DocumentServicesEnabled"))
                && SampleAllowed(c,category,draftKey) && Person(c) is {} buyer
                ?Results.Ok(await Shop(c).ReadListingTrialAsync(category,draftKey,quoteKey,buyer,category=="S32"?SamplePetSlot(c):HotDishSlot(c),ct)):Results.NotFound());
        trials.MapPost("/checkout",async(string category,Guid draftKey,int shopId,ListingTrialCheckout input,HttpContext c,
            ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(!(HostedShopCommerce.IsPreparedFood(category) || category is "S29" or "S32") || !SampleAllowed(c,category,draftKey)) return Results.NotFound();
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var shop=Shop(c);
            var gateway=Gateway(c);
            var capacity=c.RequestServices.GetRequiredService<IConfiguration>().GetValue<int>("LocalCommerce:HotDishCapacity");
            var order=category is "S29" or "S32"
                ?await shop.CheckoutSampleServiceAsync(draftKey,category,buyer,subject,
                    new(input.RequestId,input.ExpectedTotal,input.Quantity,input.ExpectedRevision,category=="S32"?"本店宠物洗护柜台":"本店洗护柜台",input.ExpectedSlot),
                    Now(c),category=="S32"?SamplePetSlot(c):null,ct)
                :await shop.CheckoutHotDishAsync(category,draftKey,buyer,subject,input,Now(c),HotDishSlot(c),capacity,ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });
        sample.MapGet("",async(string category,Guid draftKey,HttpContext c,CancellationToken ct)=>
            SampleAllowed(c,category,draftKey) && Person(c) is not null
                ?Results.Ok(await Shop(c).ReadSampleServiceOfferAsync(draftKey,category,SamplePetSlot(c),ct)):Results.NotFound());
        sample.MapGet("/cover",async(string category,Guid draftKey,HttpContext c,CancellationToken ct)=>
            SampleAllowed(c,category,draftKey) && Person(c) is not null &&
            await Shop(c).ReadSampleServiceCoverAsync(draftKey,category,ct) is {} asset
                ?Results.Bytes(asset.Content,asset.MimeType):Results.NotFound());
        sample.MapPost("/checkout",async(string category,Guid draftKey,int shopId,SampleServiceCheckout input,
            HttpContext c,ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            if(!SampleAllowed(c,category,draftKey)) return Results.NotFound();
            if(Person(c) is not {} buyer || Subject(c) is not {} subject) return Results.Forbid();
            var shop=Shop(c);
            var gateway=Gateway(c);
            var order=await shop.CheckoutSampleServiceAsync(draftKey,category,buyer,subject,input,Now(c),SamplePetSlot(c),ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });
    }

    private static async Task<IResult> ServiceFulfillmentViewAsync(Guid order, HttpContext context, bool worker, CancellationToken ct)
    {
        if (Person(context) is not {} actor) return Results.Forbid();
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(await Shop(context).ReadServiceFulfillmentAsync(order, actor, worker, Now(context), ct));
    }

    internal static bool SampleAllowed(HttpContext c,string category,Guid draftKey)
    {
        if(!HostedShopCommerce.IsSampleService(category) || draftKey==Guid.Empty ||
            !c.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment() ||
            c.Connection.RemoteIpAddress is not {} address || !System.Net.IPAddress.IsLoopback(address)) return false;
        var settings=c.RequestServices.GetRequiredService<IConfiguration>();
        return HostedListingTemplateEndpoints.ShopId(c)==settings.GetValue<int>("LocalCommerce:SampleServiceShopId")
            && draftKey==settings.GetValue<Guid>($"LocalCommerce:SampleServiceDrafts:{category}");
    }

    private static DateTimeOffset? SamplePetSlot(HttpContext c)=>
        c.RequestServices.GetRequiredService<IConfiguration>().GetValue<DateTimeOffset?>("LocalCommerce:SampleServicePetSlot");

    private static DateTimeOffset? HotDishSlot(HttpContext c)=>
        c.RequestServices.GetRequiredService<IConfiguration>().GetValue<DateTimeOffset?>("LocalCommerce:HotDishPickupAt");

    private static WitnessStorageProtection Custody(HttpContext c)=>c.RequestServices.GetRequiredService<WitnessStorageProtection>();

    private static IResult CustodyDownload(HttpContext c,OccasionFileDownload file)
    {
        c.Response.Headers.CacheControl="private, no-store";
        c.Response.Headers.XContentTypeOptions="nosniff";
        return Results.File(file.Content,file.MediaType,file.FileName);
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
