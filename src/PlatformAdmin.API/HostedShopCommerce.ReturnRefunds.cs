using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record ReturnRefundQuoteInput(Guid ReturnKey);
internal sealed record ReturnRefundApproval(Guid ReturnKey, string Reason, decimal ExpectedAmount);
internal sealed record HostedReturnRefund(Guid RefundKey, Guid ReturnKey, decimal Amount, DateTime? AppliedOnUtc);

public sealed partial class HostedShopCommerce
{
    internal async Task<UndeliveredRefundQuote> QuoteReturnRefundAsync(Guid orderKey, Guid reviewer, Guid returnKey, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var order = await DisputeOrderAsync(db, tx, orderKey, null, ct);
        await RequireIndependentReviewerAsync(db, tx, order, reviewer, ct);
        await RequiredDisputeAsync(db, tx, orderKey, null, ct);
        var (_, amount) = await CalculateReturnRefundAsync(db, tx, order, returnKey, ct);
        await tx.CommitAsync(ct);
        return new(amount, "CNY");
    }

    internal async Task<HostedReturnRefund> ApproveReturnRefundAsync(Guid orderKey, Guid reviewer, ReturnRefundApproval input,
        Uri gateway, CancellationToken ct)
    {
        var reason = DisputeText(input.Reason);
        await using var db = await OpenAsync(ct);
        HostedReturnRefund? result;
        await using (var tx = await db.BeginTransactionAsync(ct))
        {
            ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
            var order = await DisputeOrderAsync(db, tx, orderKey, null, ct);
            await RequireIndependentReviewerAsync(db, tx, order, reviewer, ct);
            var dispute = await RequiredDisputeAsync(db, tx, orderKey, null, ct);
            result = await db.QuerySingleOrDefaultAsync<HostedReturnRefund>(new CommandDefinition("""
                SELECT h.RefundKey,r.ReturnKey,h.Amount,h.AppliedOnUtc FROM dbo.HostedReturnRefund h
                JOIN dbo.SalesReturn r ON r.Id=h.ReturnId WHERE h.OrderId=@Id
                """, new { order.Id }, tx, cancellationToken: ct));
            if (result is not null)
            {
                if (result.ReturnKey != input.ReturnKey || result.Amount != input.ExpectedAmount || dispute.Decision != reason)
                    throw new ShopRegistrationException("此争议已登记不同的退货退款。", 409);
            }
            else
            {
                if (dispute.Decision is not null && (dispute.Decision != reason || dispute.ApprovedRefund != input.ExpectedAmount
                        || dispute.RefundKey.HasValue))
                    throw new ShopRegistrationException("退款与已登记的争议决定不匹配。", 409);
                var (returnId, amount) = await CalculateReturnRefundAsync(db, tx, order, input.ReturnKey, ct);
                if (amount != input.ExpectedAmount) throw new ShopRegistrationException("退货实付分摊已变化，请重新核对。", 409);
                var key = Guid.NewGuid();
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO dbo.HostedReturnRefund(RefundKey,OrderId,ReturnId,DisputeId,Amount,RequestedBy)
                    VALUES(@key,@orderId,@returnId,@disputeId,@amount,@reviewer);
                    UPDATE dbo.HostedOrderDispute SET Decision=@reason,ApprovedRefund=@amount,ReviewedBy=@reviewer,
                        ReviewedOnUtc=clock_timestamp() WHERE Id=@disputeId AND Decision IS NULL;
                    """, new { key, orderId = order.Id, returnId, disputeId = dispute.Id, amount, reviewer, reason }, tx, cancellationToken: ct));
                await ShopAuditWriter.WriteAsync(db, tx, "HostedReturnRefund", key, "Approve", reviewer, null,
                    new { orderKey, input.ReturnKey, dispute.Id, amount }, ct);
                result = new(key, input.ReturnKey, amount, null);
            }
            await tx.CommitAsync(ct);
        }
        if (result.AppliedOnUtc is null) await ProcessReturnRefundsAsync(db, gateway, ct, orderKey);
        return result;
    }

    private static async Task<(long ReturnId, decimal Amount)> CalculateReturnRefundAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        DisputedOrder order, Guid returnKey, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<RefundableReturn>(new CommandDefinition("""
            SELECT r.Id,r.RefundedAmount FROM dbo.SalesReturn r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
            WHERE r.ReturnKey=@returnKey AND r.ShopOrderId=@Id AND r.Status=1 AND o.CurrencyCode='CNY'
                AND o.OrderStatus IN (2,6) AND o.PaymentStatus=2 AND o.ConfirmedPaidAmount=o.PayableAmount
                AND EXISTS (SELECT 1 FROM dbo.OnlineStockPayment p WHERE p.ShopOrderId=o.Id AND p.Status='Applied')
                AND NOT EXISTS (SELECT 1 FROM dbo.UndeliveredRefund q WHERE q.OrderId=o.Id)
                AND NOT EXISTS (SELECT 1 FROM dbo.HostedReturnRefund q WHERE q.OrderId=o.Id)
            """, new { returnKey, order.Id }, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("请选择本订单已过账的退货单。", 409);
        var remaining = await ShopRefunds.ReturnAmountAsync(db, tx, order.Id, row.Id, ct) - row.RefundedAmount;
        if (remaining <= 0 || decimal.Round(remaining, 2) != remaining || remaining > order.ConfirmedPaidAmount - order.RefundedAmount)
            throw new ShopRegistrationException("此退货涉及已退金额或未按分分摊的历史订单，请核对后办理。", 409);
        return (row.Id, remaining);
    }

    internal static async Task ProcessReturnRefundsAsync(NpgsqlConnection db, Uri gateway, CancellationToken ct, Guid? orderKey = null)
    {
        for (var count = 0; count < (orderKey.HasValue ? 1 : 8); count++)
        {
            ReturnRefundDispatch? refund;
            await using (var tx = await db.BeginTransactionAsync(ct))
            {
                ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
                refund = await db.QuerySingleOrDefaultAsync<ReturnRefundDispatch>(new CommandDefinition("""
                    WITH pending AS (
                        SELECT h.RefundKey,p.PaymentKey,r.ReturnKey FROM dbo.HostedReturnRefund h
                        JOIN dbo.ShopOrder o ON o.Id=h.OrderId JOIN dbo.SalesReturn r ON r.Id=h.ReturnId
                        JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE h.AppliedOnUtc IS NULL AND h.NextAttempt<=clock_timestamp() AND o.OrderStatus IN (2,6)
                            AND o.ConfirmedPaidAmount-o.RefundedAmount>=h.Amount AND (@orderKey::uuid IS NULL OR o.ShopOrderKey=@orderKey)
                        ORDER BY h.NextAttempt,h.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED
                    )
                    UPDATE dbo.HostedReturnRefund h SET NextAttempt=clock_timestamp()+interval '1 minute'
                    FROM pending p WHERE h.RefundKey=p.RefundKey RETURNING h.RefundKey,p.PaymentKey,h.Amount,p.ReturnKey
                    """, new { orderKey }, tx, cancellationToken: ct));
                await tx.CommitAsync(ct);
            }
            if (refund is null) return;
            await SendHostedRefundAsync(db, gateway, new(refund.RefundKey, refund.PaymentKey, refund.Amount) { ReturnKey = refund.ReturnKey }, ct);
        }
    }

    private sealed record RefundableReturn(long Id, decimal RefundedAmount);
    private sealed record ReturnRefundDispatch(Guid RefundKey, Guid PaymentKey, decimal Amount, Guid ReturnKey);
}
