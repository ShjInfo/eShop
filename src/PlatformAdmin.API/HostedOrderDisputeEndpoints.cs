using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

internal static class HostedOrderDisputeEndpoints
{
    internal static void MapHostedOrderDisputes(this RouteGroupBuilder routes, RouteGroupBuilder hosted)
    {
        var buyers = Group(routes, "/commerce/orders/{orderKey:guid}/dispute");
        buyers.MapGet("/workspace", (Guid orderKey, HttpContext c, CancellationToken ct) => WorkspaceAsync(c,orderKey,OrderAfterSaleRole.Buyer,ct));
        buyers.MapGet("", async (Guid orderKey, HttpContext context, CancellationToken ct) =>
            Person(context) is { } person ? View(await Store(context).ReadDisputeAsync(orderKey, person, ct)) : Results.Forbid());
        buyers.MapPost("", async (Guid orderKey, HostedDisputeInput input, HttpContext context, CancellationToken ct) =>
            Person(context) is { } person ? Results.Ok(await Store(context).OpenDisputeAsync(orderKey, person, input, ct)) : Results.Forbid());
        buyers.MapPost("/evidence", async (Guid orderKey, HostedDisputeEvidenceInput input, HttpContext context, CancellationToken ct) =>
            Person(context) is { } person
                ? Results.Ok(await Store(context).AppendDisputeEvidenceAsync(orderKey, person, false, input, ct)) : Results.Forbid());

        var merchants = Group(routes, "/api/order-disputes/{orderKey:guid}").WithMetadata(new HostedManagementOperation());
        merchants.MapGet("/workspace", (Guid orderKey, HttpContext c, CancellationToken ct) => WorkspaceAsync(c,orderKey,OrderAfterSaleRole.Merchant,ct));
        merchants.MapGet("/workspace/photos/{transfer:guid}", async (Guid orderKey, Guid transfer, HttpContext c, CancellationToken ct) =>
        {
            if (Person(c) is not { } actor) return Results.Forbid();
            c.Response.Headers.CacheControl = "private, no-store";
            c.Response.Headers.XContentTypeOptions = "nosniff";
            var file = await Store(c).ReadBoardingPhotoAsync(orderKey,transfer,actor,TimeProvider.System.GetUtcNow(),
                c.RequestServices.GetRequiredService<WitnessStorageProtection>(),ct,merchant:true);
            return Results.File(file.Content,file.MediaType,file.FileName);
        });
        merchants.MapGet("", async (Guid orderKey, HttpContext context, CancellationToken ct) =>
            View(await Store(context).ReadDisputeAsync(orderKey, null, ct)));
        merchants.MapPost("/evidence", async (Guid orderKey, HostedDisputeEvidenceInput input, HttpContext context, CancellationToken ct) =>
            Person(context) is { } person
                ? Results.Ok(await Store(context).AppendDisputeEvidenceAsync(orderKey, person, true, input, ct)) : Results.Forbid());

        var reviewers = Group(hosted, "/api/order-dispute-review/{orderKey:guid}").RequireAuthorization("PlatformAdmin");
        reviewers.MapGet("/workspace", async (Guid orderKey, HttpContext c, PlatformAdminRepository repo, CancellationToken ct) =>
            await ReviewerAsync(c,repo,ct) is not null ? await WorkspaceAsync(c,orderKey,OrderAfterSaleRole.Reviewer,ct) : Results.Forbid());
        reviewers.MapGet("", async (Guid orderKey, HttpContext context, PlatformAdminRepository repo, CancellationToken ct) =>
            await ReviewerAsync(context, repo, ct) is not null
                ? View(await Store(context).ReadDisputeAsync(orderKey, null, ct)) : Results.Forbid());
        reviewers.MapGet("/physical-photo/{versionId:long}", async (Guid orderKey, long versionId, HttpContext context,
            PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (await ReviewerAsync(context, repo, ct) is not { } reviewer) return Results.Forbid();
            return await Store(context).ReadDisputeUniqueGoodPhotoAsync(orderKey, reviewer, versionId, ct) is { } photo
                ? Results.File(photo.Photo, photo.PhotoType) : Results.NotFound();
        });
        reviewers.MapPost("/decision", async (Guid orderKey, HostedDisputeDecision input, HttpContext context, PlatformAdminRepository repo, CancellationToken ct) =>
            await ReviewerAsync(context, repo, ct) is { } person
                ? Results.Ok(await Store(context).DecideDisputeAsync(orderKey, person, input, ct)) : Results.Forbid());
        reviewers.MapPost("/refund", async (Guid orderKey, HostedDisputeRefund input, HttpContext context, PlatformAdminRepository repo, CancellationToken ct) =>
            await ReviewerAsync(context, repo, ct) is { } person
                ? Results.Ok(await Store(context).ConfirmDisputeRefundAsync(orderKey, person, input, ct)) : Results.Forbid());
        reviewers.MapPost("/undelivered/quote", async (Guid orderKey, UndeliveredRefundQuoteInput input, HttpContext context,
            PlatformAdminRepository repo, CancellationToken ct) =>
            await ReviewerAsync(context, repo, ct) is { } person
                ? Results.Ok(await Store(context).QuoteUndeliveredRefundAsync(orderKey, person, input, ct)) : Results.Forbid());
        reviewers.MapPost("/undelivered", async (Guid orderKey, UndeliveredRefundApproval input, HttpContext context,
            PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (await ReviewerAsync(context, repo, ct) is not { } person) return Results.Forbid();
            var gateway = HostedCheckoutPayment.BaseUrl(context)
                ?? throw new ShopRegistrationException("本店退款渠道暂不可用。", 503);
            return Results.Ok(await Store(context).ApproveUndeliveredRefundAsync(orderKey, person, input, gateway, ct));
        });
        reviewers.MapPost("/return/quote", async (Guid orderKey, ReturnRefundQuoteInput input, HttpContext context,
            PlatformAdminRepository repo, CancellationToken ct) =>
            await ReviewerAsync(context, repo, ct) is { } person
                ? Results.Ok(await Store(context).QuoteReturnRefundAsync(orderKey, person, input.ReturnKey, ct)) : Results.Forbid());
        reviewers.MapPost("/return", async (Guid orderKey, ReturnRefundApproval input, HttpContext context,
            PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (await ReviewerAsync(context, repo, ct) is not { } person) return Results.Forbid();
            var gateway = HostedCheckoutPayment.BaseUrl(context)
                ?? throw new ShopRegistrationException("本店退款渠道暂不可用。", 503);
            return Results.Ok(await Store(context).ApproveReturnRefundAsync(orderKey, person, input, gateway, ct));
        });

    }

    private static RouteGroupBuilder Group(RouteGroupBuilder parent, string prefix) => parent.MapGroup(prefix)
        .WithMetadata(new HostedCustomerOperation(true))
        .AddEndpointFilter((invocation, next) => invocation.HttpContext.RequestServices.GetRequiredService<IConfiguration>()
            .GetValue<bool>("LocalCommerce:OrderDisputesEnabled") ? next(invocation) : ValueTask.FromResult<object?>(Results.NotFound()));

    private static Guid? Person(HttpContext context) => Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var id)
        && id != Guid.Empty ? id : null;

    private static async Task<Guid?> ReviewerAsync(HttpContext context, PlatformAdminRepository repo, CancellationToken ct) =>
        Person(context) is { } person && await repo.IsPlatformAdminAsync(person, ct) ? person : null;

    private static HostedShopCommerce Store(HttpContext context) => (HostedShopCommerce)context.Items[typeof(HostedShopCommerce)]!;

    private static IResult View(HostedDisputeView? dispute) => dispute is null ? Results.NotFound() : Results.Ok(dispute);

    private static async Task<IResult> WorkspaceAsync(HttpContext c, Guid order, OrderAfterSaleRole role, CancellationToken ct)
    {
        c.Response.Headers.CacheControl = "private, no-store";
        var now=(c.RequestServices.GetService<TimeProvider>()??TimeProvider.System).GetUtcNow();
        var includeDocuments=c.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("LocalCommerce:DocumentServicesEnabled");
        return Person(c) is { } actor ? Results.Ok(await Store(c).ReadAfterSaleAsync(order,actor,role,now,includeDocuments,ct)) : Results.Forbid();
    }
}
