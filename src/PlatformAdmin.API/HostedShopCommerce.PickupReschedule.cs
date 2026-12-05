using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    private const string PickupRescheduleColumns = "ChangeKey,PreviousStartsAt,PreviousEndsAt,StartsAt,EndsAt,Accepted";

    internal async Task<PickupSchedule?> ReadPickupScheduleAsync(Guid key, string? subject, Guid actor, Guid[] members,
        ShopBusinessHours hours, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var order = await FindPickupScheduleOrderAsync(db, tx, key, subject, actor, members, false, ct);
        return order is null ? null : await ReadPickupScheduleCoreAsync(db, tx, order, subject is null, hours, now.UtcDateTime, ct);
    }

    internal async Task<PickupSchedule> ProposePickupRescheduleAsync(Guid key, Guid actor, Guid[] members,
        PickupRescheduleProposal input, ShopBusinessHours hours, int capacity, DateTimeOffset now, CancellationToken ct)
    {
        if (input.ChangeKey == Guid.Empty)
            throw new ShopRegistrationException("请重新打开订单后提交改期。", 400);

        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var order = await FindPickupScheduleOrderAsync(db, tx, key, null, actor, members, true, ct) ?? throw PickupScheduleMissing();
        var start = input.StartsAt.UtcDateTime;
        var end = input.EndsAt.UtcDateTime;
        var prior = await PickupChangeAsync(db, tx, order.Id, input.ChangeKey, ct);
        if (prior is not null)
        {
            if (prior.StartsAt != start || prior.EndsAt != end)
                throw PickupScheduleConflict("此改期编号已有不同的时段，请重新打开订单。");
            return await ReadPickupScheduleCoreAsync(db, tx, order, true, hours, now.UtcDateTime, ct);
        }

        await RequirePickupSlotAsync(db, tx, order, start, end, hours, capacity, now.UtcDateTime, ct);
        var inserted = await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.PickupReschedule(ChangeKey,OrderId,PreviousStartsAt,PreviousEndsAt,StartsAt,EndsAt,ProposedBy)
            VALUES(@ChangeKey,@Id,@StartsAt,@EndsAt,@start,@end,@actor)
            ON CONFLICT DO NOTHING
            """, new { input.ChangeKey, order.Id, order.StartsAt, order.EndsAt, start, end, actor }, tx, cancellationToken: ct));
        if (inserted != 1)
            throw PickupScheduleConflict("本单已有待确认的改期，或本次改期编号已使用。");
        await ShopAuditWriter.WriteAsync(db, tx, "ShopOrder", key, "ProposePickupReschedule", actor, null,
            new { input.ChangeKey, PreviousStartsAt = order.StartsAt, PreviousEndsAt = order.EndsAt, start, end }, ct);
        var result = await ReadPickupScheduleCoreAsync(db, tx, order, true, hours, now.UtcDateTime, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<PickupSchedule> DecidePickupRescheduleAsync(Guid key, string subject, Guid actor, Guid[] members,
        PickupRescheduleDecision input, ShopBusinessHours hours, int capacity, DateTimeOffset now, CancellationToken ct)
    {
        if (input.ChangeKey == Guid.Empty || input.Accepted is not { } accepted)
            throw new ShopRegistrationException("请明确确认或拒绝本次自提改期。", 400);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var order = await FindPickupScheduleOrderAsync(db, tx, key, subject, actor, members, true, ct) ?? throw PickupScheduleMissing();
        var prior = await PickupChangeAsync(db, tx, order.Id, input.ChangeKey, ct) ?? throw PickupScheduleMissing();
        if (prior.Accepted is { } decided)
        {
            if (decided != accepted) throw PickupScheduleConflict("本次改期已有处理结果，请查看原单记录。");
            return await ReadPickupScheduleCoreAsync(db, tx, order, false, hours, now.UtcDateTime, ct);
        }

        if (order.OrderStatus != 2 || order.PaymentStatus != 2)
            throw PickupScheduleConflict("订单已结束或进入售后，无法再处理改期。");
        if (accepted)
        {
            if (prior.PreviousStartsAt != order.StartsAt || prior.PreviousEndsAt != order.EndsAt)
                throw PickupScheduleConflict("原自提时段已改变，请重新核对。");
            await RequirePickupSlotAsync(db, tx, order, prior.StartsAt, prior.EndsAt, hours, capacity, now.UtcDateTime, ct);
            var sql = order.PreparedFood ? """
                UPDATE dbo.OccasionOrderLine SET StartsAt=@StartsAt,EndsAt=@EndsAt WHERE OrderId=@Id;
                UPDATE dbo.OccasionOrder SET PickupDueAt=@EndsAt WHERE OrderId=@Id;
                """ : """
                UPDATE dbo.StorePickup SET ScheduledStartsAt=@StartsAt,ExpiresAt=@EndsAt WHERE OrderId=@Id;
                """;
            await db.ExecuteAsync(new CommandDefinition(sql, new { order.Id, prior.StartsAt, prior.EndsAt }, tx, cancellationToken: ct));
            order = order with { StartsAt = prior.StartsAt, EndsAt = prior.EndsAt };
        }
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.PickupReschedule SET Accepted=@accepted,DecidedBy=@actor,DecidedAt=clock_timestamp()
            WHERE OrderId=@Id AND ChangeKey=@ChangeKey
            """, new { order.Id, input.ChangeKey, accepted, actor }, tx, cancellationToken: ct));
        await ShopAuditWriter.WriteAsync(db, tx, "ShopOrder", key, "DecidePickupReschedule", actor, null,
            prior with { Accepted = accepted }, ct);
        var result = await ReadPickupScheduleCoreAsync(db, tx, order, false, hours, now.UtcDateTime, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task<PickupScheduleOrder?> FindPickupScheduleOrderAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid key, string? subject, Guid actor, Guid[] members, bool locked, CancellationToken ct)
    {
        const string ownership = """
             r.RequestId=@key AND o.GlobalPersonId=ANY(@members)
                AND ((@subject::text IS NOT NULL AND r.Subject=@subject AND o.GlobalPersonId=@actor)
                    OR (@subject::text IS NULL AND EXISTS(SELECT 1 FROM dbo.ShopInstance WHERE Id=1 AND OwnerGlobalPersonId=@actor)))
            """;
        var args = new { key, subject, actor, members };
        // POS, cancellation and restaurant handoff lock the same order row before writing.
        // Re-read schedule rows in a fresh statement after acquiring it.
        if (locked && await db.ExecuteScalarAsync<long?>(new CommandDefinition($"""
            SELECT o.Id FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
            WHERE {ownership} FOR UPDATE OF o
            """, args, tx, cancellationToken: ct)) is null) return null;

        var sql = $"""
            SELECT o.Id,o.OrderNumber,o.OrderStatus::int,o.PaymentStatus::int,
                h.OrderId IS NOT NULL AS PreparedFood,
                coalesce(l.StartsAt,p.ScheduledStartsAt,o.PaidOnUtc) AS StartsAt,
                coalesce(l.EndsAt,p.ExpiresAt) AS EndsAt,
                p.CompletedAt IS NOT NULL OR p.RefundKey IS NOT NULL OR
                    h.ReadyKey IS NOT NULL OR h.ChangeKey IS NOT NULL AND h.ChangeApprovedAt IS NULL
                    OR coalesce(a.State<>'Open',false) AS Unavailable,
                q.DraftKey,q.Category,coalesce(l.Quantity,1) AS Quantity
            FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
            LEFT JOIN dbo.StorePickup p ON p.OrderId=o.Id
            LEFT JOIN dbo.OccasionHotDish h ON h.OrderId=o.Id
            LEFT JOIN dbo.OccasionOrder a ON a.OrderId=h.OrderId
            LEFT JOIN dbo.OccasionQuote q ON q.QuoteKey=a.QuoteKey
            LEFT JOIN LATERAL (
                SELECT min(StartsAt) AS StartsAt,max(EndsAt) AS EndsAt,count(*)::int AS Quantity
                FROM dbo.OccasionOrderLine WHERE OrderId=h.OrderId
            ) l ON h.OrderId IS NOT NULL
            WHERE {ownership}
                AND (p.ExpiresAt IS NOT NULL AND o.PaidOnUtc IS NOT NULL
                    OR q.Category IN ('G08','G09','G10','G11') AND l.StartsAt IS NOT NULL)
            """;
        return await db.QuerySingleOrDefaultAsync<PickupScheduleOrder>(new CommandDefinition(sql, args, tx, cancellationToken: ct));
    }

    private static async Task<PickupSchedule> ReadPickupScheduleCoreAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        PickupScheduleOrder order, bool merchant, ShopBusinessHours hours, DateTime now, CancellationToken ct)
    {
        var changes = (await db.QueryAsync<PickupRescheduleChange>(new CommandDefinition($"""
            SELECT {PickupRescheduleColumns} FROM dbo.PickupReschedule
            WHERE OrderId=@Id ORDER BY ProposedAt DESC,ChangeKey
            """, new { order.Id }, tx, cancellationToken: ct))).ToArray();
        var pending = changes.Any(change => change.Accepted is null);
        var active = CanMovePickup(order, now) && !await EventDisputedAsync(db, tx, order.Id, ct);
        return new(order.OrderNumber, order.PreparedFood, order.StartsAt, order.EndsAt, hours.TimeZoneId,
            merchant && active && !pending, !merchant && pending && order.OrderStatus == 2 && order.PaymentStatus == 2, changes);
    }

    private static bool CanMovePickup(PickupScheduleOrder order, DateTime now) =>
        order.OrderStatus == 2 && order.PaymentStatus == 2 && !order.Unavailable &&
        (order.PreparedFood ? order.StartsAt : order.EndsAt) > now;

    private static async Task RequirePickupSlotAsync(NpgsqlConnection db, NpgsqlTransaction tx, PickupScheduleOrder order,
        DateTime start, DateTime end, ShopBusinessHours hours, int capacity, DateTime now, CancellationToken ct)
    {
        if (!CanMovePickup(order, now) || await EventDisputedAsync(db, tx, order.Id, ct))
            throw PickupScheduleConflict("仅可改期已付款、未开始履约且无进行中售后的自提订单。");
        if (start <= now || end <= start || end > now.AddDays(7) || end - start > TimeSpan.FromHours(24) ||
            start.Ticks % TimeSpan.TicksPerMinute != 0 || end.Ticks % TimeSpan.TicksPerMinute != 0 ||
            start == order.StartsAt && end == order.EndsAt ||
            order.PreparedFood && end - start != order.EndsAt - order.StartsAt)
            throw PickupScheduleConflict("请选择七天内的有效新自提时段。普通自提最多 24 小时，餐饮自提须保持原时长。");
        for (var minute = start; hours.Enabled && minute < end; minute = minute.AddMinutes(1))
            if (!ShopBusinessClock.Evaluate(0, true, false, hours, new DateTimeOffset(minute)).IsOpen)
                throw PickupScheduleConflict("新自提时段须完整位于店铺营业时间内。");
        if (order.PreparedFood)
        {
            if (order.DraftKey is not { } draftKey || capacity <= 0)
                throw PickupScheduleConflict("该餐饮商品未配置新时段的承接容量。");
            await RequireFoodPickupCapacityAsync(db, tx, draftKey, order.Category!, start, end, capacity,
                order.Category is "G09" or "G11" ? 1 : order.Quantity, order.Id, ct);
        }
    }

    private static async Task RequireFoodPickupCapacityAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid draftKey,
        string category, DateTime start, DateTime end, int capacity, int quantity, long? excluded, CancellationToken ct)
    {
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@draftKey AS text),8728091))",
            new { draftKey }, tx, cancellationToken: ct));
        var reserved = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT CASE WHEN @category IN ('G09','G11') THEN count(DISTINCT a.OrderId)::int ELSE count(*)::int END
            FROM dbo.OccasionQuote q JOIN dbo.OccasionOrder a ON a.QuoteKey=q.QuoteKey
            JOIN dbo.OccasionOrderLine l ON l.OrderId=a.OrderId JOIN dbo.ShopOrder o ON o.Id=a.OrderId
            WHERE q.DraftKey=@draftKey AND q.Category=@category AND l.StartsAt<@end AND l.EndsAt>@start
                AND (@excluded::bigint IS NULL OR a.OrderId<>@excluded)
                AND (o.OrderStatus IN (2,6) OR o.OrderStatus=1 AND o.StockPaymentDeadline>clock_timestamp())
            """, new { draftKey, category, start, end, excluded }, tx, cancellationToken: ct));
        if (reserved + quantity > capacity) throw PickupScheduleConflict("该自提时段剩余容量不足，请重新选择。");
    }

    private static Task<PickupRescheduleChange?> PickupChangeAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long orderId, Guid key, CancellationToken ct) => db.QuerySingleOrDefaultAsync<PickupRescheduleChange>(
            new CommandDefinition($"""
                SELECT {PickupRescheduleColumns} FROM dbo.PickupReschedule WHERE OrderId=@orderId AND ChangeKey=@key
                """, new { orderId, key }, tx, cancellationToken: ct));

    private static ShopRegistrationException PickupScheduleMissing() => new("未找到本人或本店试点自提订单。", 404);
    private static ShopRegistrationException PickupScheduleConflict(string message) => new(message, 409);

    private sealed record PickupScheduleOrder(long Id, string OrderNumber, int OrderStatus, int PaymentStatus,
        bool PreparedFood, DateTime StartsAt, DateTime EndsAt, bool Unavailable, Guid? DraftKey, string? Category, int Quantity);
}
