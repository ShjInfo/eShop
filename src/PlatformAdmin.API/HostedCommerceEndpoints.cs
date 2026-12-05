using System.Security.Claims;
using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;
public sealed record HostedCustomerOperation(bool History=false);
public static class HostedCommerceEndpoints
{
    private static HostedShopCommerce Service(HttpContext c)=>(HostedShopCommerce)c.Items[typeof(HostedShopCommerce)]!;
    private static string Subject(HttpContext c)=>c.User.FindFirst("sub")?.Value??c.User.FindFirst(ClaimTypes.NameIdentifier)?.Value??throw new ShopRegistrationException("请先登录。",401);
    private static Guid? ReviewPerson(HttpContext c)
        => Guid.TryParse(c.User.FindFirst("global_person_id")?.Value, out var person) && person != Guid.Empty ? person : null;
    public static void MapHostedCommerce(this RouteGroupBuilder routes)
    {
        var attributes=routes.MapGroup("/api/attribute-definitions")
            .WithMetadata(new HostedCustomerOperation(),new HostedManagementOperation());
        attributes.MapGet("",async(HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).GetAttributeDefinitionsAsync(ct)));
        attributes.MapPost("",async(StoreAttributeInput input,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).SaveAttributeDefinitionAsync(null,input,ct)));
        attributes.MapPut("/{id:long}",async(long id,StoreAttributeInput input,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).SaveAttributeDefinitionAsync(id,input,ct)));
        attributes.MapDelete("/{id:long}",async(long id,HttpContext c,CancellationToken ct)=>
            await Service(c).DeleteAttributeDefinitionAsync(id,ct) ? Results.NoContent() : Results.NotFound());
        var cart=routes.MapGroup("/commerce").WithMetadata(new HostedCustomerOperation());
        MapLocalProducts(routes);
        routes.MapPickupReschedule();
        RepeatPurchaseEndpoints.MapRepeatPurchase(cart);
        var uniqueGoods = routes.MapGroup("/api/unique-goods")
            .WithMetadata(new HostedCustomerOperation(), new HostedManagementOperation())
            .AddEndpointFilter((call, next) => call.HttpContext.RequestServices.GetRequiredService<IConfiguration>()
                .GetValue<bool>("LocalCommerce:UniquePhysicalGoodsEnabled") ? next(call) : ValueTask.FromResult<object?>(Results.NotFound()));
        uniqueGoods.MapPut("/{productId:int}", async (int productId, UniqueGoodInput input, HttpContext c, CancellationToken ct) =>
            ReviewPerson(c) is { } person ? Results.Ok(await Service(c).SaveUniqueGoodAsync(productId, person, input, ct)) : Results.Forbid());
        uniqueGoods.MapGet("/photos/{versionId:long}", async (long versionId, HttpContext c, CancellationToken ct) =>
            await Service(c).ReadUniqueGoodPhotoAsync(Subject(c), versionId, true, ct) is { } photo
                ? Results.File(photo.Photo, photo.PhotoType) : Results.NotFound());
        routes.MapGet("/commerce/unique-goods/photos/{versionId:long}", async (long versionId, HttpContext c, CancellationToken ct) =>
            await Service(c).ReadUniqueGoodPhotoAsync(Subject(c), versionId, false, ct) is { } photo
                ? Results.File(photo.Photo, photo.PhotoType) : Results.NotFound()).WithMetadata(new HostedCustomerOperation(true));
        cart.MapGet("/points",async(HttpContext c,CancellationToken ct)=>ReviewPerson(c) is {} person?Results.Ok(await Service(c).ReadMyPointsAsync(person,ct)):Results.Forbid());
        cart.MapGet("/cart",async(HttpContext c,CancellationToken ct)=>Results.Ok(await Service(c).GetCartAsync(Subject(c),ct)));
        cart.MapPost("/pickup/entry",async(int shopId,StorePickupEntry request,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            await RequirePickupOpenAsync(repo,shopId,ct);
            return Results.Ok(await Service(c).ValidatePickupEntryAsync(request,ct));
        });
        cart.MapPost("/pickup/entry/rotate",async(int shopId,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            await RequirePickupOpenAsync(repo,shopId,ct);
            return ReviewPerson(c) is { } actor
                ? Results.Ok(await Service(c).RotatePickupEntryAsync(actor,ct)) : Results.Forbid();
        });
        cart.MapPost("/pickup/product",async(int shopId,StorePickupBarcode request,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            await RequirePickupOpenAsync(repo,shopId,ct);
            return Results.Ok(await Service(c).FindPickupProductAsync(request,ct));
        });
        cart.MapPost("/pickup/{id:guid}/cancel",async(Guid id,HttpContext c,CancellationToken ct)=>
        {
            var gateway=HostedCheckoutPayment.BaseUrl(c)
                ?? throw new ShopRegistrationException("退款网关暂不可用。",503);
            return Results.Ok(await Service(c).RequestPickupRefundAsync(Subject(c),id,gateway,ct));
        });
        cart.MapPut("/cart",async(StoreCartChange request,HttpContext c,CancellationToken ct)=>Results.Ok(await Service(c).ChangeAsync(Subject(c),request,ct)));
        cart.MapGet("/bundles",async(HttpContext c,CancellationToken ct)=>Results.Ok(await Service(c).GetBundlesAsync(ct)));
        cart.MapGet("/products/{productId:int}/reviews",async(int productId,int? page,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).GetReviewsAsync(productId,ReviewPerson(c),page??0,ct)));
        cart.MapPut("/products/{productId:int}/reviews",async(int productId,StoreReviewInput review,HttpContext c,CancellationToken ct)=>
            ReviewPerson(c) is { } person
                ? Results.Ok(await Service(c).SaveReviewAsync(productId,person,review,ct))
                : Results.Problem("请使用注册账号登录后评价。",statusCode:403));
        routes.MapGet("/api/reviews",async(int? page,string? productName,int? rating,bool? replied,DateTimeOffset? from,DateTimeOffset? until,bool? oldestFirst,int? pageSize,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).GetReviewsAsync(null,null,page??0,ct,productName,rating,replied,from,until,oldestFirst??false,pageSize??30)))
            .WithMetadata(new HostedCustomerOperation(),new HostedManagementOperation());
        routes.MapPut("/api/reviews/{reviewId:guid}/reply",async(Guid reviewId,StoreReviewReplyInput reply,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).SaveReviewReplyAsync(reviewId,reply,ct)))
            .WithMetadata(new HostedCustomerOperation(),new HostedManagementOperation());
        routes.MapDelete("/api/reviews/{reviewId:guid}/reply",async(Guid reviewId,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).DeleteReviewReplyAsync(reviewId,ct)))
            .WithMetadata(new HostedCustomerOperation(),new HostedManagementOperation());
        cart.MapGet("/tasks",async(HttpContext c,CancellationToken ct)=>ReviewPerson(c) is { } person
            ? Results.Ok(await Service(c).ListTasksAsync(person,ct)) : Results.Forbid());
        cart.MapPost("/tasks/sign-in",async(HttpContext c,CancellationToken ct)=>ReviewPerson(c) is { } person
            ? Results.Ok(await Service(c).SignInTaskAsync(person,ct)) : Results.Forbid());
        cart.MapPost("/tasks/quote",async(StoreTaskCouponQuote request,HttpContext c,CancellationToken ct)=>ReviewPerson(c) is { } person
            ? Results.Ok(await Service(c).QuoteTaskCouponAsync(Subject(c),person,request,ct)) : Results.Forbid());
        cart.MapPost("/tasks/invite",async(HttpContext c,CancellationToken ct)=>ReviewPerson(c) is { } person
            ? Results.Ok(await Service(c).CreateTaskInviteAsync(person,ct)) : Results.Forbid());
        cart.MapPost("/tasks/invite/{code:guid}",async(Guid code,HttpContext c,CancellationToken ct)=>ReviewPerson(c) is { } person
            ? Results.Ok(await Service(c).BindTaskInviteAsync(person,code,ct)) : Results.Forbid());
        cart.MapGet("/tasks/wallet",async(HttpContext c,CancellationToken ct)=>ReviewPerson(c) is { } person
            ? Results.Ok(await Service(c).TaskWalletAsync(person,ct)) : Results.Forbid());
        var managementTasks=routes.MapGroup("/api/tasks").WithMetadata(new HostedCustomerOperation(),new HostedManagementOperation());
        managementTasks.MapGet("",async(HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).OwnerTasksAsync(ct)));
        managementTasks.MapGet("/templates",async(HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).OwnerCouponTemplatesAsync(ct)));
        managementTasks.MapPost("/templates",async(StoreCouponTemplate request,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).SaveCouponTemplateAsync(null,request,ct)));
        managementTasks.MapPut("/templates/{code}",async(string code,StoreCouponTemplate request,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).SaveCouponTemplateAsync(code,request,ct)));
        managementTasks.MapPost("",async(StoreTaskInput request,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).SaveTaskAsync(request,ct)));
        managementTasks.MapGet("/statistics",async(HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).TaskStatisticsAsync(ct)));
        cart.MapGet("/coupons",async(HttpContext c,CancellationToken ct)=>
            ReviewPerson(c) is { } person
                ? Results.Ok(await Service(c).ReadClaimedCouponsAsync(person,ct))
                : Results.Problem("请使用已同步的注册账号查询。",statusCode:403));
        cart.MapGet("/coupons/history",async(HttpContext c,CancellationToken ct)=>
            ReviewPerson(c) is { } person
                ? Results.Ok(await Service(c).ReadCouponWalletAsync(person,ct)) : Results.Forbid());
        cart.MapPost("/coupons/claim",async(StoreCouponClaim request,HttpContext c,CancellationToken ct)=>
            ReviewPerson(c) is { } person
                ? Results.Ok(await Service(c).ClaimCouponAsync(person,request,ct))
                : Results.Problem("请使用已同步的注册账号领取。",statusCode:403));
        cart.MapPut("/cart/coupon",async(StoreCouponChange request,HttpContext c,CancellationToken ct)=>Results.Ok(await Service(c).ChangeCouponAsync(Subject(c),request,ct)));
        cart.MapPost("/checkout",async(int shopId,StoreCheckoutRequest request,HttpContext c,ILogger<HostedShopCommerce> logger,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(!Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var person)||person==Guid.Empty)return Results.Problem("客户身份未完成同步，请重新登录后重试。",statusCode:403);
            // Resting shops still accept orders for processing when they reopen.
            if(request.Pickup && !await repo.PickupEnabledAsync(shopId,ct))
                throw new ShopRegistrationException("本店当前未提供自提服务。",403);
            var gateway=HostedCheckoutPayment.BaseUrl(c);
            var shop=Service(c);
            var settings=c.RequestServices.GetRequiredService<IConfiguration>();
            var disputes=settings.GetValue<bool>("LocalCommerce:OrderDisputesEnabled");
            var order=await shop.CheckoutAsync(Subject(c),person,request,ct,disputes,
                disputes && settings.GetValue<bool>("LocalCommerce:SpecializedPhysicalGoodsEnabled"));
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,gateway,logger,ct));
        });
        cart.MapPost("/payment/{id:guid}",async(int shopId,Guid id,HttpContext c,ILogger<HostedShopCommerce> logger,CancellationToken ct)=>
        {
            var shop=Service(c);
            var order=await shop.ReadPendingPaymentOrderAsync(Subject(c),id,ct);
            return Results.Ok(await HostedCheckoutPayment.StartAsync(shop,shopId,order,HostedCheckoutPayment.BaseUrl(c),logger,ct));
        });
        var orders=routes.MapGroup("/commerce/orders").WithMetadata(new HostedCustomerOperation(true));
        orders.MapGet("",async(int shopId,HttpContext c,CancellationToken ct)=>
        {
            var gateway=HostedCheckoutPayment.BaseUrl(c);
            var witness=c.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("LocalCommerce:RepairOrderWitnessEnabled");
            var products = await RepeatPurchaseEndpoints.PilotProductsAsync(c, shopId, ct);
            var pickupEnabled = await PickupRescheduleEndpoints.CanReadCustomerScheduleAsync(c, shopId, ct);
            return Results.Ok((await Service(c).OrdersAsync(Subject(c),ct))
                .Select(order => RepeatPurchaseEndpoints.MarkAvailable(HostedCheckoutPayment.MarkPayable(order,gateway), products)
                    with {CanOpenRepairWitness=witness&&order.IsRepair, CanViewPickupSchedule=pickupEnabled&&order.IsPickupOrder&&order.PaymentStatus!=0}).ToList());
        });
        orders.MapGet("/{id:guid}", async (int shopId, Guid id, HttpContext c, CancellationToken ct) =>
        {
            var gateway = HostedCheckoutPayment.BaseUrl(c);
            var witness = c.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("LocalCommerce:RepairOrderWitnessEnabled");
            var order = await Service(c).ReadPendingPaymentOrderAsync(Subject(c), id, ct);
            var products = await RepeatPurchaseEndpoints.PilotProductsAsync(c, shopId, ct);
            var pickup = order.PickupStatus is not null || order.IsOccasion
                ? await PickupRescheduleEndpoints.CustomerOrMerchantScheduleAsync(c, shopId, id, merchant: false, ct) : null;
            return Results.Ok(RepeatPurchaseEndpoints.MarkAvailable(HostedCheckoutPayment.MarkPayable(order, gateway), products)
                with { CanOpenRepairWitness = witness && order.IsRepair, PickupSchedule = pickup, CanViewPickupSchedule = pickup is not null });
        });
        orders.MapPost("/{id:guid}/cancel",async(Guid id,HttpContext c,CancellationToken ct)=>Results.Ok(await Service(c).CancelAsync(Subject(c),id,ct)));
    }

    private static void MapLocalProducts(RouteGroupBuilder routes)
    {
        var seller = routes.MapGroup("/api/local-products")
            .WithMetadata(new HostedCustomerOperation(), new HostedManagementOperation())
            .AddEndpointFilter(LocalProductsFilter);
        seller.MapPut("/{productId:int}",async(int productId,LocalProductInput input,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Service(c).SaveLocalProductAsync(productId,input,ct)));
        seller.MapPost("/installation-drafts",async(LocalInstallationDraft input,HttpContext c,CancellationToken ct)=>
            ReviewPerson(c) is { } actor
                ? Results.Ok(new { id = await Service(c).CreateInstallationDraftAsync(input,actor,ct) }) : Results.Forbid());
        seller.MapPost("/orders/{orderKey:guid}/items/{itemId:long}/consent",async(Guid orderKey,long itemId,LocalConsentInput input,HttpContext c,CancellationToken ct)=>
            ReviewPerson(c) is { } actor ? Results.Ok(await Service(c).ProposeLocalConsentAsync(orderKey,itemId,actor,input,ct)) : Results.Forbid());
        var buyer = routes.MapGroup("/commerce/orders/{orderKey:guid}/items/{itemId:long}/consent")
            .WithMetadata(new HostedCustomerOperation(true)).AddEndpointFilter(LocalProductsFilter);
        buyer.MapGet("",async(Guid orderKey,long itemId,HttpContext c,CancellationToken ct)=>
            ReviewPerson(c) is { } actor && await Service(c).ReadLocalConsentAsync(orderKey,itemId,actor,ct) is { } consent
                ? Results.Ok(consent) : Results.NotFound());
        buyer.MapPost("/{id:guid}",async(Guid orderKey,long itemId,Guid id,LocalConsentResponse input,HttpContext c,CancellationToken ct)=>
            ReviewPerson(c) is { } actor ? Results.Ok(await Service(c).RespondLocalConsentAsync(orderKey,itemId,id,actor,input.Accepted,ct)) : Results.Forbid());
    }

    private static ValueTask<object?> LocalProductsFilter(EndpointFilterInvocationContext call, EndpointFilterDelegate next) =>
        call.HttpContext.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("LocalCommerce:SpecializedPhysicalGoodsEnabled")
            ? next(call) : ValueTask.FromResult<object?>(Results.NotFound());

    private static async Task RequirePickupOpenAsync(PlatformAdminRepository repo,int shopId,CancellationToken ct)
    {
        if(!await repo.PickupIsOpenAsync(shopId,ct))
            throw new ShopRegistrationException("本店当前未开放扫码自提。",403);
    }
}
