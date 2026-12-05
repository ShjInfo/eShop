using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record UndeliveredRefundLine(long OrderItemId, decimal Quantity);
internal sealed record UndeliveredRefundQuoteInput(UndeliveredRefundLine[] Lines);
internal sealed record UndeliveredRefundApproval(string Reason, decimal ExpectedAmount, UndeliveredRefundLine[] Lines);
internal sealed record UndeliveredRefundQuote(decimal Amount, string CurrencyCode);
internal sealed record HostedUndeliveredRefund(Guid RefundKey, decimal Amount, DateTime? AppliedOnUtc);

public sealed partial class HostedShopCommerce
{
    internal async Task<UndeliveredRefundQuote> QuoteUndeliveredRefundAsync(Guid orderKey, Guid reviewer,
        UndeliveredRefundQuoteInput input, CancellationToken ct)
    {
        var lines = NormalizeUndeliveredRefundLines(input.Lines);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var order = await DisputeOrderAsync(db, tx, orderKey, null, ct);
        await RequireIndependentReviewerAsync(db, tx, order, reviewer, ct);
        await RequiredDisputeAsync(db, tx, orderKey, null, ct);
        var quote = await CalculateUndeliveredRefundAsync(db, tx, order.Id, lines, ct);
        await tx.CommitAsync(ct);
        return quote;
    }

    internal async Task<HostedUndeliveredRefund> ApproveUndeliveredRefundAsync(Guid orderKey, Guid reviewer,
        UndeliveredRefundApproval input, Uri gateway, CancellationToken ct)
    {
        var lines = NormalizeUndeliveredRefundLines(input.Lines);
        var reason = DisputeText(input.Reason);
        await using var db = await OpenAsync(ct);
        HostedUndeliveredRefund result;
        await using (var tx = await db.BeginTransactionAsync(ct))
        {
            ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
            var order = await DisputeOrderAsync(db, tx, orderKey, null, ct);
            await RequireIndependentReviewerAsync(db, tx, order, reviewer, ct);
            var dispute = await RequiredDisputeAsync(db, tx, orderKey, null, ct);
            var existing = await ReadUndeliveredRefundAsync(db, tx, order.Id, ct);
            if (existing is not null)
            {
                var stored = await db.QueryAsync<UndeliveredRefundLine>(new CommandDefinition("""
                    SELECT OrderItemId,Quantity FROM dbo.UndeliveredRefundItem WHERE RefundKey=@RefundKey ORDER BY OrderItemId
                    """, existing, tx, cancellationToken: ct));
                if (reason != dispute.Decision || input.ExpectedAmount != existing.Amount || !stored.SequenceEqual(lines))
                    throw new ShopRegistrationException("此争议已登记不同的退款明细。", 409);
                result = existing;
            }
            else
            {
                if (dispute.Decision is not null && (dispute.Decision != reason || dispute.ApprovedRefund != input.ExpectedAmount
                        || dispute.RefundKey.HasValue))
                    throw new ShopRegistrationException("未交付退款与已登记的争议决定不匹配。", 409);
                var quote = await CalculateUndeliveredRefundAsync(db, tx, order.Id, lines, ct);
                if (input.ExpectedAmount != quote.Amount)
                    throw new ShopRegistrationException("未交付明细或实付分摊已变化，请重新核对。", 409);

                var key = Guid.NewGuid();
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO dbo.UndeliveredRefund(RefundKey,OrderId,DisputeId,Amount,RequestedBy)
                    VALUES(@key,@orderId,@disputeId,@Amount,@reviewer);
                    UPDATE dbo.HostedOrderDispute SET Decision=@reason,ApprovedRefund=@Amount,ReviewedBy=@reviewer,
                        ReviewedOnUtc=clock_timestamp() WHERE Id=@disputeId AND Decision IS NULL;
                    INSERT INTO dbo.UndeliveredRefundItem(RefundKey,OrderItemId,Quantity)
                    SELECT @key,l.order_item_id,l.quantity FROM unnest(@itemIds,@quantities) l(order_item_id,quantity);
                    """, new { key, orderId = order.Id, disputeId = dispute.Id, quote.Amount, reviewer, reason,
                        itemIds = lines.Select(line => line.OrderItemId).ToArray(), quantities = lines.Select(line => line.Quantity).ToArray() },
                    tx, cancellationToken: ct));
                await ShopOnlineStock.ValidateUndeliveredStockAsync(db, tx, order.Id, key, ct);
                await ShopAuditWriter.WriteAsync(db, tx, "UndeliveredRefund", key, "Approve", reviewer, null,
                    new { orderKey, dispute.Id, quote.Amount, Lines = lines }, ct);
                result = new(key, quote.Amount, null);
            }
            await tx.CommitAsync(ct);
        }
        if (result.AppliedOnUtc is null) await ProcessUndeliveredRefundsAsync(db, gateway, ct, orderKey);
        return result;
    }

    internal static async Task ProcessUndeliveredRefundsAsync(NpgsqlConnection db, Uri gateway, CancellationToken ct, Guid? orderKey = null)
    {
        for (var count = 0; count < (orderKey.HasValue ? 1 : 8); count++)
        {
            UndeliveredRefundDispatch? refund;
            await using (var tx = await db.BeginTransactionAsync(ct))
            {
                ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
                refund = await db.QuerySingleOrDefaultAsync<UndeliveredRefundDispatch>(new CommandDefinition("""
                    WITH pending AS (
                        SELECT r.RefundKey,p.PaymentKey FROM dbo.UndeliveredRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
                        JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE r.AppliedOnUtc IS NULL AND r.NextAttempt<=clock_timestamp() AND o.OrderStatus=2 AND o.PrepaidAmount>=r.Amount
                            AND (@orderKey::uuid IS NULL OR o.ShopOrderKey=@orderKey)
                        ORDER BY r.NextAttempt,r.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED
                    )
                    UPDATE dbo.UndeliveredRefund r SET NextAttempt=clock_timestamp()+interval '1 minute'
                    FROM pending p WHERE r.RefundKey=p.RefundKey RETURNING r.RefundKey,p.PaymentKey,r.Amount,r.OrderId
                    """, new { orderKey }, tx, cancellationToken: ct));
                if (refund is not null)
                    await ShopOnlineStock.ValidateUndeliveredStockAsync(db, tx, refund.OrderId, refund.RefundKey, ct);
                await tx.CommitAsync(ct);
            }
            if (refund is null) return;
            await SendHostedRefundAsync(db, gateway, new(refund.RefundKey, refund.PaymentKey, refund.Amount), ct);
        }
    }

    private static Task<HostedUndeliveredRefund?> ReadUndeliveredRefundAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId,
        CancellationToken ct) => db.QuerySingleOrDefaultAsync<HostedUndeliveredRefund>(new CommandDefinition("""
            SELECT RefundKey,Amount,AppliedOnUtc FROM dbo.UndeliveredRefund WHERE OrderId=@orderId
            """, new { orderId }, tx, cancellationToken: ct));

    private static async Task<UndeliveredRefundQuote> CalculateUndeliveredRefundAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long orderId, UndeliveredRefundLine[] lines, CancellationToken ct)
    {
        if (await ShopSales.IsNonStockOrderAsync(db, tx, orderId, ct))
            throw new ShopRegistrationException("服务或下载订单须使用对应的争议退款流程。", 409);
        var refundable = await db.QuerySingleOrDefaultAsync<UndeliveredPayment>(new CommandDefinition("""
            SELECT o.CurrencyCode,o.ConfirmedPaidAmount,o.RefundedAmount,o.PrepaidAmount,
                COALESCE((SELECT sum(ReceivableAmount) FROM dbo.ShopRefund WHERE ShopOrderId=o.Id),0) AS ReceivableRefunded
            FROM dbo.ShopOrder o WHERE o.Id=@orderId AND o.Channel='Platform' AND o.CurrencyCode='CNY'
              AND o.OrderStatus=2 AND o.PaymentStatus=2 AND o.DeliveryStatus=1 AND o.ConfirmedPaidAmount=o.PayableAmount
              AND EXISTS (SELECT 1 FROM dbo.OnlineStockPayment p WHERE p.ShopOrderId=o.Id AND p.Status='Applied')
              AND NOT EXISTS (SELECT 1 FROM dbo.ShopRefund r WHERE r.ShopOrderId=o.Id AND r.PrepaidAmount>0)
              AND NOT EXISTS (SELECT 1 FROM dbo.StorePickup p WHERE p.OrderId=o.Id)
              AND NOT EXISTS (SELECT 1 FROM dbo.UndeliveredRefund r WHERE r.OrderId=o.Id)
              AND NOT EXISTS (SELECT 1 FROM dbo.HostedReturnRefund r WHERE r.OrderId=o.Id)
              AND NOT EXISTS (SELECT 1 FROM dbo.OpeningOrderReview r WHERE r.ShopOrderId=o.Id AND r.Decision IN ('Ignore','AlreadyShipped'))
            """, new { orderId }, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("此订单当前不能按未交付明细退款。", 409);
        var items = (await db.QueryAsync<UndeliveredOrderLine>(new CommandDefinition("""
            SELECT i.Id,i.Quantity,i.LineTotal,i.NetPaidAllocation,COALESCE((SELECT sum(di.Quantity) FROM dbo.SalesDeliveryItem di
                JOIN dbo.SalesDelivery d ON d.Id=di.SalesDeliveryId
                WHERE di.ShopOrderItemId=i.Id AND d.ShopOrderId=i.ShopOrderId AND d.Status=1),0) AS Delivered
            FROM dbo.ShopOrderItem i WHERE i.ShopOrderId=@orderId
            """, new { orderId }, tx, cancellationToken: ct))).ToDictionary(item => item.Id);
        var returnedWeight = 0m;
        var snapshotAmount = 0m;
        foreach (var line in lines)
        {
            if (!items.TryGetValue(line.OrderItemId, out var item) || line.Quantity > item.Quantity - item.Delivered)
                throw new ShopRegistrationException("退款明细不属于本单，或数量超过未交付部分。", 409);
            returnedWeight += item.LineTotal * line.Quantity / item.Quantity;
            if (item.NetPaidAllocation is { } linePaid)
                snapshotAmount += linePaid - decimal.Round(linePaid * (item.Quantity - line.Quantity) / item.Quantity, 2,
                    MidpointRounding.AwayFromZero);
        }
        if (items.Values.All(item => item.NetPaidAllocation.HasValue))
        {
            if (snapshotAmount <= 0 || snapshotAmount > refundable.PrepaidAmount)
                throw new ShopRegistrationException("所选数量的实付分摊不在剩余预收范围内。", 409);
            return new(snapshotAmount, refundable.CurrencyCode);
        }
        var totalWeight = items.Values.Sum(item => item.LineTotal);
        if (totalWeight <= 0 || returnedWeight <= 0) throw new ShopRegistrationException("所选明细没有可退实付。", 409);
        var apportioned = refundable.ConfirmedPaidAmount * (returnedWeight / totalWeight);
        // Preserve the credit required to cover all units that are still eligible for shipment.
        var remainingGross = decimal.Round(refundable.ConfirmedPaidAmount - apportioned, 4, MidpointRounding.AwayFromZero);
        var creditAfterOtherShipments = refundable.ConfirmedPaidAmount - refundable.RefundedAmount
            - (remainingGross - refundable.ReceivableRefunded);
        var amount = decimal.Floor(Math.Min(refundable.PrepaidAmount, Math.Min(apportioned, creditAfterOtherShipments)) * 100) / 100;
        if (amount <= 0) throw new ShopRegistrationException("所选明细可退实付不足一分。", 409);
        return new(amount, refundable.CurrencyCode);
    }

    private static UndeliveredRefundLine[] NormalizeUndeliveredRefundLines(UndeliveredRefundLine[]? lines)
    {
        if (lines is not { Length: > 0 and <= 100 } || lines.Any(line => line is null || line.OrderItemId <= 0
                || line.Quantity is <= 0 or > 999 || line.Quantity != decimal.Truncate(line.Quantity))
            || lines.Select(line => line.OrderItemId).Distinct().Count() != lines.Length)
            throw new ShopRegistrationException("请选择有效且互不重复的订单明细和数量。", 400);
        return lines.OrderBy(line => line.OrderItemId).ToArray();
    }

    private sealed record UndeliveredPayment(string CurrencyCode, decimal ConfirmedPaidAmount, decimal RefundedAmount,
        decimal PrepaidAmount, decimal ReceivableRefunded);
    private sealed record UndeliveredOrderLine(long Id, decimal Quantity, decimal LineTotal, decimal? NetPaidAllocation, decimal Delivered);
    private sealed record UndeliveredRefundDispatch(Guid RefundKey, Guid PaymentKey, decimal Amount, long OrderId);
}
