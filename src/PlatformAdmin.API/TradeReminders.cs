using System.Security.Claims;
using Dapper;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class TradeReminders
{
    internal static void MapTradeReminders(this WebApplication app)
    {
        app.MapGet("/api/trade-reminders", ReadAsync).RequireAuthorization();
    }

    private static async Task<IResult> ReadAsync(HttpContext context, IConfiguration configuration,
        CommunityCaptainService community, HostedShopRuntime runtime, ILogger<HostedShopCommerce> logger, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var subject = context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(subject)) return Results.Forbid();
        if (!configuration.GetValue<bool>("TradeReminders:Enabled"))
            return Results.Ok(new TradeReminderFeed(false, false, []));

        int[]? shops;
        try { shops = await community.TradeReminderShopsAsync(context.User, ct); }
        catch (ShopRegistrationException failure) when (failure.StatusCode == 403) { return Results.Forbid(); }

        if (shops is null) return Results.Ok(new TradeReminderFeed(false, false, []));
        var cutoff = DateTime.UtcNow.AddDays(-30);
        var results = await Task.WhenAll(shops.Select(async shop =>
        {
            try
            {
                var connection = await runtime.HistoryConnectionAsync(shop, ct);
                return await new HostedShopCommerce(connection).ReadTradeRemindersAsync(subject, shop, cutoff, ct);
            }
            catch (Exception failure) when (failure is ShopRegistrationException or NpgsqlException or InvalidDataException)
            {
                logger.LogWarning(failure, "Trade reminders unavailable for shop {ShopId}", shop);
                return null;
            }
        }));
        return Results.Ok(new TradeReminderFeed(true, results.Any(result => result is null),
            results.OfType<TradeReminder[]>().SelectMany(items => items)
                .OrderByDescending(row => row.OccurredOnUtc).ThenBy(row => row.ShopId)
                .ThenBy(row => row.EventKey).ThenBy(row => row.Kind).Take(100).ToArray()));
    }
}

public sealed partial class HostedShopCommerce
{
    internal async Task<TradeReminder[]> ReadTradeRemindersAsync(string subject, int shop, DateTime cutoff, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return (await db.QueryAsync<TradeReminder>(new CommandDefinition("""
            WITH own AS MATERIALIZED (
                SELECT o.Id, r.RequestId, o.OrderNumber, o.OrderStatus, o.PaymentStatus, o.PaidOnUtc
                FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
                WHERE r.Subject=@subject
            ), requests AS (
                SELECT q.OrderId, q.RefundKey, q.RequestedOnUtc AS At FROM dbo.UndeliveredRefund q JOIN own o ON o.Id=q.OrderId
                UNION ALL SELECT q.OrderId,q.RefundKey,q.RequestedOnUtc FROM dbo.HostedReturnRefund q JOIN own o ON o.Id=q.OrderId
                UNION ALL SELECT q.OrderId,q.RefundKey,q.RefundRequestedAt FROM dbo.StorePickup q JOIN own o ON o.Id=q.OrderId WHERE q.RefundRequestedAt IS NOT NULL
                UNION ALL SELECT q.OrderId,q.RefundKey,q.RequestedAt FROM dbo.OccasionRefund q JOIN own o ON o.Id=q.OrderId
                UNION ALL SELECT q.OrderId,q.RefundKey,q.RequestedAt FROM dbo.CleaningRefund q JOIN own o ON o.Id=q.OrderId
                UNION ALL SELECT q.OrderId,q.RefundKey,q.RequestedAt FROM dbo.MovingRefund q JOIN own o ON o.Id=q.OrderId
                UNION ALL SELECT q.OrderId,q.RefundKey,q.RequestedAt FROM dbo.RepairRefund q JOIN own o ON o.Id=q.OrderId
                UNION ALL SELECT q.OrderId,q.RefundKey,q.RequestedAt FROM dbo.CrewRefund q JOIN own o ON o.Id=q.OrderId
                UNION ALL SELECT q.OrderId,q.RefundKey,q.RequestedAt FROM dbo.DocumentServiceRefund q JOIN own o ON o.Id=q.OrderId
                UNION ALL SELECT q.OrderId,q.RefundKey,q.RequestedAt FROM dbo.ReferralRefund q JOIN own o ON o.Id=q.OrderId
                UNION ALL SELECT q.OrderId,q.RefundKey,q.RequestedAt FROM dbo.EventRegistrationRefund q JOIN own o ON o.Id=q.OrderId
            ), facts AS (
                SELECT o.Id, 'pickup-ready' AS Kind, h.ReadyKey AS EventKey, h.ReadyAt AS At,
                    NULL::timestamptz AS StartsAtUtc, NULL::timestamptz AS EndsAtUtc
                FROM dbo.OccasionHotDish h JOIN own o ON o.Id=h.OrderId
                WHERE h.ReadyKey IS NOT NULL
                UNION ALL SELECT o.Id,'pickup-ready',o.RequestId,o.PaidOnUtc,NULL,NULL
                FROM dbo.StorePickup p JOIN own o ON o.Id=p.OrderId
                WHERE p.ExpiresAt IS NOT NULL AND o.PaidOnUtc IS NOT NULL
                UNION ALL SELECT o.Id,'booking-proposed',g.ChangeKey,g.ProposedAt,g.StartsAt,g.EndsAt
                FROM dbo.OccasionGardenReschedule g JOIN dbo.OccasionOrderLine l ON l.OrderItemId=g.OrderItemId
                JOIN own o ON o.Id=l.OrderId
                UNION ALL SELECT o.Id,CASE WHEN g.Accepted THEN 'booking-confirmed' ELSE 'booking-declined' END,
                    g.ChangeKey,g.DecidedAt,g.StartsAt,g.EndsAt
                FROM dbo.OccasionGardenReschedule g JOIN dbo.OccasionOrderLine l ON l.OrderItemId=g.OrderItemId
                JOIN own o ON o.Id=l.OrderId WHERE g.DecidedAt IS NOT NULL
                UNION ALL SELECT o.Id,'pickup-reschedule-proposed',p.ChangeKey,p.ProposedAt,p.StartsAt,p.EndsAt
                FROM dbo.PickupReschedule p JOIN own o ON o.Id=p.OrderId
                UNION ALL SELECT o.Id,CASE WHEN p.Accepted THEN 'pickup-reschedule-confirmed' ELSE 'pickup-reschedule-declined' END,
                    p.ChangeKey,p.DecidedAt,p.StartsAt,p.EndsAt
                FROM dbo.PickupReschedule p JOIN own o ON o.Id=p.OrderId WHERE p.DecidedAt IS NOT NULL
                UNION ALL SELECT OrderId,'refund-requested',RefundKey,At,NULL,NULL FROM requests
                UNION ALL SELECT r.OrderId,'refund-processing',r.RefundKey,s.AcceptedAt,NULL,NULL
                FROM requests r JOIN dbo.HostedRefundSubmission s ON s.RefundKey=r.RefundKey
                WHERE NOT EXISTS (SELECT 1 FROM dbo.ShopRefund done WHERE done.RefundKey=r.RefundKey AND done.OccurredOnUtc<=s.AcceptedAt)
                UNION ALL SELECT o.Id,'refund-confirmed',r.RefundKey,r.OccurredOnUtc,NULL,NULL
                FROM dbo.ShopRefund r JOIN own o ON o.Id=r.ShopOrderId
                JOIN dbo.ShopOperationRequest a ON a.Operation='PlatformRefund' AND a.RequestKey=r.RefundKey::text AND a.ResultJson IS NOT NULL
            )
            SELECT DISTINCT f.Kind,f.EventKey,@shop AS ShopId,o.RequestId,o.OrderNumber,f.At AS OccurredOnUtc,f.StartsAtUtc,f.EndsAtUtc
            FROM facts f JOIN own o ON o.Id=f.Id WHERE f.At>=@cutoff
            ORDER BY OccurredOnUtc DESC,EventKey,Kind LIMIT 100
            """, new { subject, shop, cutoff }, cancellationToken: ct))).ToArray();
    }

    internal static Task RecordHostedRefundSubmissionAsync(NpgsqlConnection db, Guid key, CancellationToken ct) =>
        db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.HostedRefundSubmission(RefundKey) VALUES(@key) ON CONFLICT DO NOTHING
            """, new { key }, cancellationToken: ct));
}
