using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record HostedDisputeInput(string Reason);
internal sealed record HostedDisputeEvidenceInput(Guid RequestId, string Statement, Guid? PhotoTransferKey = null);
internal sealed record HostedDisputeDecision(string Reason, decimal RefundAmount);
internal sealed record HostedDisputeRefund(Guid RefundKey);
internal sealed record HostedDisputeEvidence(string Party, string Statement, DateTime CreatedOnUtc, Guid? PhotoTransferKey);
internal sealed record HostedDisputeView(Guid Id, Guid OrderKey, string Reason, DateTime OpenedOnUtc,
    string? Decision, decimal? ApprovedRefund, Guid? RefundKey)
{
    public string State => Decision is null ? "open" : ApprovedRefund > 0 && RefundKey is null ? "awaiting-refund" : "closed";
    public IReadOnlyList<HostedDisputeEvidence> Evidence { get; init; } = [];
}

public sealed partial class HostedShopCommerce
{
    internal async Task<HostedDisputeView?> ReadDisputeAsync(Guid orderKey, Guid? buyer, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var result = await ReadDisputeViewAsync(db, tx, orderKey, buyer, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<HostedDisputeView> OpenDisputeAsync(Guid orderKey, Guid buyer, HostedDisputeInput input, CancellationToken ct)
    {
        var reason = DisputeText(input.Reason);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var result = await OpenDisputeCoreAsync(db, tx, orderKey, buyer, reason, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task<HostedDisputeView> OpenDisputeCoreAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid orderKey, Guid buyer, string reason, CancellationToken ct)
    {
        var order = await DisputeOrderAsync(db, tx, orderKey, buyer, ct);
        if (order.ConfirmedPaidAmount <= 0)
            throw new ShopRegistrationException("订单尚无已确认的实收记录。", 409);
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.CleaningBooking WHERE ExtraOrderId=@Id)
                OR EXISTS(SELECT 1 FROM dbo.MovingBooking WHERE ChangeOrderId=@Id)
                OR EXISTS(SELECT 1 FROM dbo.RepairOrder WHERE ChangeOrderId=@Id)
                OR EXISTS(SELECT 1 FROM dbo.CrewOrder WHERE ExtraOrderId=@Id)
                OR EXISTS(SELECT 1 FROM dbo.OccasionOrder a JOIN dbo.OccasionQuote q ON q.QuoteKey=a.QuoteKey
                    WHERE a.OrderId=@Id AND q.ParentItemId IS NOT NULL)
            """,new{order.Id},tx,cancellationToken:ct)))
            throw new ShopRegistrationException("请在关联的服务主订单发起争议。",409);

        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.CrewOrder c WHERE c.OrderId=@Id AND c.State<>'Booked'
                AND NOT EXISTS(SELECT 1 FROM dbo.HostedOrderDispute d WHERE d.OrderId=c.OrderId))
                OR EXISTS(SELECT 1 FROM dbo.DocumentServiceOrder c WHERE c.OrderId=@Id AND c.State<>'InProgress'
                    AND NOT EXISTS(SELECT 1 FROM dbo.HostedOrderDispute d WHERE d.OrderId=c.OrderId))
                OR EXISTS(SELECT 1 FROM dbo.EventRegistration c WHERE c.OrderId=@Id AND c.State<>'Open'
                    AND NOT EXISTS(SELECT 1 FROM dbo.HostedOrderDispute d WHERE d.OrderId=c.OrderId))
                OR EXISTS(SELECT 1 FROM dbo.OccasionOrder c WHERE c.OrderId=@Id AND c.State<>'Open'
                    AND NOT EXISTS(SELECT 1 FROM dbo.HostedOrderDispute d WHERE d.OrderId=c.OrderId))
            """,new{order.Id},tx,cancellationToken:ct)))
            throw new ShopRegistrationException("服务已结算，请查看原结算及退款凭据。",409);

        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.HostedOrderDispute(Id,OrderId,Buyer,Reason) VALUES(@id,@orderId,@buyer,@reason)
            ON CONFLICT (OrderId) DO NOTHING
            """, new { id = Guid.NewGuid(), orderId = order.Id, buyer, reason }, tx, cancellationToken: ct));
        var result = (await ReadDisputeViewAsync(db, tx, orderKey, buyer, ct))!;
        if (result.Reason != reason) throw new ShopRegistrationException("已有争议，请在原记录补充证据。", 409);
        if(result.State!="closed")
        {
            var referralQuote=await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
                SELECT QuoteKey FROM dbo.ReferralPayment WHERE OrderId=@Id
                """,new{order.Id},tx,cancellationToken:ct));
            if(referralQuote is {} quoteKey) await VoidPendingReferralPaymentsAsync(db,tx,quoteKey,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrder child SET OrderStatus=4,UpdatedOnUtc=clock_timestamp(),RowVersion=child.RowVersion+1
                FROM dbo.RepairOrder r JOIN dbo.RepairQuote q ON q.QuoteId=r.QuoteId
                WHERE r.OrderId=@Id AND q.InspectionDraftKey IS NOT NULL
                    AND child.Id=r.ChangeOrderId AND child.OrderStatus=1 AND child.PaymentStatus=0
                """,new{order.Id},tx,cancellationToken:ct));
        }
        return result;
    }

    internal async Task<HostedDisputeView> AppendDisputeEvidenceAsync(Guid orderKey, Guid actor, bool isMerchant,
        HostedDisputeEvidenceInput input, CancellationToken ct)
    {
        if (input.RequestId == Guid.Empty) throw new ShopRegistrationException("证据请求编号无效。", 400);
        var statement = DisputeText(input.Statement);
        var buyer = isMerchant ? (Guid?)null : actor;
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var order = await DisputeOrderAsync(db, tx, orderKey, buyer, ct);
        if (isMerchant && order.Buyer == actor) throw new ShopRegistrationException("请通过买家入口提交本人的证据。", 403);
        var dispute = await RequiredDisputeAsync(db, tx, orderKey, buyer, ct);
        var args = new { disputeId = dispute.Id, input.RequestId, actor, party = isMerchant ? "merchant" : "buyer", statement, input.PhotoTransferKey };
        var prior = await db.QuerySingleOrDefaultAsync<DisputeEvidenceIdentity>(new CommandDefinition("""
            SELECT Statement,PhotoTransferKey FROM dbo.HostedDisputeEvidence WHERE DisputeId=@disputeId AND RequestId=@RequestId AND Actor=@actor
            """, args, tx, cancellationToken: ct));
        if (prior is not null && (prior.Statement != statement || prior.PhotoTransferKey != input.PhotoTransferKey))
            throw new ShopRegistrationException("该证据请求已使用。", 409);
        if (prior is null)
        {
            if (dispute.Decision is not null) throw new ShopRegistrationException("争议已作出决定。", 409);
            if (input.PhotoTransferKey is { } photo && !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS (SELECT 1 FROM dbo.OccasionBoardingTransferPhoto p JOIN dbo.OccasionBoardingCustody c ON c.OrderId=p.OrderId
                    WHERE p.OrderId=@Id AND p.TransferKey=@photo AND
                    ((p.Phase='intake' AND c.IntakeKey=p.TransferKey AND c.IntakeEvidenceKey=p.PhotoKey)
                      OR (p.Phase='return' AND c.ReturnKey=p.TransferKey AND c.ReturnEvidenceKey=p.PhotoKey)))
                """,new { order.Id, photo },tx,cancellationToken:ct)))
                throw new ShopRegistrationException("请选择本单当前有效的交接照片。", 409);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.HostedDisputeEvidence(DisputeId,RequestId,Actor,Party,Statement,PhotoTransferKey)
                VALUES(@disputeId,@RequestId,@actor,@party,@statement,@PhotoTransferKey)
                """, args, tx, cancellationToken: ct));
        }
        var result = await RequiredDisputeAsync(db, tx, orderKey, buyer, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<HostedDisputeView> DecideDisputeAsync(Guid orderKey, Guid reviewer,
        HostedDisputeDecision input, CancellationToken ct)
    {
        var reason = DisputeText(input.Reason);
        if (input.RefundAmount < 0 || decimal.Round(input.RefundAmount, 2) != input.RefundAmount)
            throw new ShopRegistrationException("决定金额须为非负且最多两位小数。", 400);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var order = await DisputeOrderAsync(db, tx, orderKey, null, ct);
        await RequireIndependentReviewerAsync(db, tx, order, reviewer, ct);
        var dispute = await RequiredDisputeAsync(db, tx, orderKey, null, ct);
        if (dispute.Decision is not null)
        {
            if (dispute.Decision != reason || dispute.ApprovedRefund != input.RefundAmount)
                throw new ShopRegistrationException("争议决定已登记。", 409);
        }
        else
        {
            if (input.RefundAmount > order.ConfirmedPaidAmount - order.RefundedAmount)
                throw new ShopRegistrationException("批准金额超过该单剩余实收。", 409);
            if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.CleaningBooking
                    WHERE OrderId=@Id AND (State<>'Delivered' OR @RefundAmount>0))
                    OR EXISTS(SELECT 1 FROM dbo.MovingBooking WHERE OrderId=@Id AND (State<>'Finished' OR @RefundAmount>0))
                    OR EXISTS(SELECT 1 FROM dbo.RepairOrder WHERE OrderId=@Id AND (State<>'Finished' OR @RefundAmount>0))
                    OR EXISTS(SELECT 1 FROM dbo.CrewOrder WHERE OrderId=@Id)
                    OR EXISTS(SELECT 1 FROM dbo.DocumentServiceOrder WHERE OrderId=@Id)
                    OR EXISTS(SELECT 1 FROM dbo.ReferralPayment WHERE OrderId=@Id)
                    OR EXISTS(SELECT 1 FROM dbo.EventRegistration WHERE OrderId=@Id)
                    OR EXISTS(SELECT 1 FROM dbo.OccasionOrder WHERE OrderId=@Id)
                """,new{order.Id,input.RefundAmount},tx,cancellationToken:ct)))
                throw new ShopRegistrationException("服务争议须按实际履约记录处理差额。",409);
            var courierState = await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
                SELECT State FROM dbo.CourierServiceOrder WHERE OrderId=@Id
                """,new{order.Id},tx,cancellationToken:ct));
            if (courierState is not null && !(((courierState is "Returned" or "CanceledBeforePickup") && input.RefundAmount==order.ConfirmedPaidAmount
                    && input.RefundAmount>0 && order.RefundedAmount==0) || (courierState=="Delivered" && input.RefundAmount==0)))
                throw new ShopRegistrationException("请先核对跑腿取消、签收或退件凭据。取消取件或已退件时须按原实付全额退回。",409);
            if (input.RefundAmount > 0 && (input.RefundAmount != order.ConfirmedPaidAmount || order.RefundedAmount != 0)
                && await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.DownloadOrder WHERE OrderId=@Id)",
                    new { order.Id }, tx, cancellationToken: ct)))
                throw new ShopRegistrationException("单份下载授权须整份退款。", 409);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.HostedOrderDispute SET Decision=@reason, ApprovedRefund=@RefundAmount,
                    ReviewedBy=@reviewer, ReviewedOnUtc=clock_timestamp() WHERE Id=@id
                """, new { dispute.Id, reason, input.RefundAmount, reviewer }, tx, cancellationToken: ct));
        }
        var result = await RequiredDisputeAsync(db, tx, orderKey, null, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<HostedDisputeView> ConfirmDisputeRefundAsync(Guid orderKey, Guid reviewer,
        HostedDisputeRefund input, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var order = await DisputeOrderAsync(db, tx, orderKey, null, ct);
        await RequireIndependentReviewerAsync(db, tx, order, reviewer, ct);
        var dispute = await RequiredDisputeAsync(db, tx, orderKey, null, ct);
        if (dispute.ApprovedRefund is null or <= 0 || (dispute.RefundKey.HasValue && dispute.RefundKey != input.RefundKey))
            throw new ShopRegistrationException("当前决定不接受该退款凭据。", 409);
        if (dispute.RefundKey is null)
        {
            var service = await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.CleaningBooking WHERE OrderId=@id)
                    OR EXISTS(SELECT 1 FROM dbo.MovingBooking WHERE OrderId=@id)
                    OR EXISTS(SELECT 1 FROM dbo.RepairOrder WHERE OrderId=@id)
                    OR EXISTS(SELECT 1 FROM dbo.CrewOrder WHERE OrderId=@id)
                    OR EXISTS(SELECT 1 FROM dbo.DocumentServiceOrder WHERE OrderId=@id)
                    OR EXISTS(SELECT 1 FROM dbo.ReferralPayment WHERE OrderId=@id)
                    OR EXISTS(SELECT 1 FROM dbo.EventRegistration WHERE OrderId=@id)
                    OR EXISTS(SELECT 1 FROM dbo.OccasionOrder WHERE OrderId=@id)
                """,new{order.Id},tx,cancellationToken:ct));
            var linked = await db.ExecuteAsync(new CommandDefinition(service ? """
                WITH refunds AS (
                    SELECT OrderId,RefundKey,Amount,AppliedAt FROM dbo.CleaningRefund WHERE DisputeId=@id
                    UNION ALL
                    SELECT OrderId,RefundKey,Amount,AppliedAt FROM dbo.MovingRefund WHERE DisputeId=@id
                    UNION ALL
                    SELECT OrderId,RefundKey,Amount,AppliedAt FROM dbo.RepairRefund WHERE DisputeId=@id
                    UNION ALL
                    SELECT OrderId,RefundKey,Amount,AppliedAt FROM dbo.CrewRefund WHERE DisputeId=@id
                    UNION ALL
                    SELECT OrderId,RefundKey,Amount,AppliedAt FROM dbo.DocumentServiceRefund WHERE DisputeId=@id
                    UNION ALL
                    SELECT OrderId,RefundKey,Amount,AppliedAt FROM dbo.ReferralRefund WHERE DisputeId=@id
                    UNION ALL
                    SELECT OrderId,RefundKey,Amount,AppliedAt FROM dbo.EventRegistrationRefund WHERE DisputeId=@id
                    UNION ALL
                    SELECT OrderId,RefundKey,Amount,AppliedAt FROM dbo.OccasionRefund WHERE DisputeId=@id
                )
                UPDATE dbo.HostedOrderDispute d SET RefundKey=@RefundKey
                WHERE d.Id=@id AND EXISTS(SELECT 1 FROM refunds WHERE RefundKey=@RefundKey)
                AND (SELECT sum(f.Amount) FROM refunds f)=d.ApprovedRefund
                AND NOT EXISTS(SELECT 1 FROM refunds f LEFT JOIN dbo.ShopRefund r ON r.RefundKey=f.RefundKey
                        AND r.ShopOrderId=f.OrderId AND r.Amount=f.Amount AND r.OccurredOnUtc>=d.ReviewedOnUtc
                    WHERE f.AppliedAt IS NULL OR r.RefundKey IS NULL)
                """ : """
                UPDATE dbo.HostedOrderDispute d SET RefundKey=r.RefundKey FROM dbo.ShopRefund r
                WHERE d.Id=@id AND r.RefundKey=@RefundKey AND r.ShopOrderId=d.OrderId
                    AND r.Amount=d.ApprovedRefund AND r.OccurredOnUtc>=d.ReviewedOnUtc
                    AND NOT EXISTS (SELECT 1 FROM dbo.UndeliveredRefund u WHERE u.DisputeId=d.Id AND u.RefundKey<>r.RefundKey)
                    AND NOT EXISTS (SELECT 1 FROM dbo.HostedReturnRefund u WHERE u.DisputeId=d.Id AND u.RefundKey<>r.RefundKey)
                    AND NOT EXISTS (SELECT 1 FROM dbo.CourierServiceOrder c WHERE c.OrderId=d.OrderId
                        AND (c.RefundKey IS DISTINCT FROM r.RefundKey OR c.State<>'Refunded'))
                """, new { dispute.Id, input.RefundKey }, tx, cancellationToken: ct));
            if (linked != 1) throw new ShopRegistrationException("尚无此订单同金额的有效退款入账记录。", 409);
        }
        var result = await RequiredDisputeAsync(db, tx, orderKey, null, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task<DisputedOrder> DisputeOrderAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid orderKey, Guid? buyer, CancellationToken ct, bool lockRow = true) =>
        await db.QuerySingleOrDefaultAsync<DisputedOrder>(new CommandDefinition("""
            SELECT o.Id,o.GlobalPersonId AS Buyer,o.ConfirmedPaidAmount,o.RefundedAmount,s.OwnerGlobalPersonId AS Owner
            FROM dbo.HostedCheckoutRequest h JOIN dbo.ShopOrder o ON o.Id=h.ShopOrderId CROSS JOIN dbo.ShopInstance s
            WHERE h.RequestId=@orderKey AND s.Id=1 AND o.GlobalPersonId IS NOT NULL
                AND (@buyer::uuid IS NULL OR o.GlobalPersonId=@buyer)
            """+(lockRow?" FOR UPDATE OF o":""), new { orderKey, buyer }, tx, cancellationToken: ct))
        ?? throw new ShopRegistrationException("订单不存在。", 404);

    private static async Task RequireIndependentReviewerAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        DisputedOrder order, Guid reviewer, CancellationToken ct)
    {
        if (reviewer == order.Buyer || reviewer == order.Owner || await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.HostedDisputeEvidence e JOIN dbo.HostedOrderDispute d ON d.Id=e.DisputeId
                WHERE d.OrderId=@Id AND e.Actor=@reviewer)
                OR EXISTS(SELECT 1 FROM dbo.ShopStaff WHERE GlobalPersonId=@reviewer AND IsActive)
            """, new { order.Id, reviewer }, tx, cancellationToken: ct)))
            throw new ShopRegistrationException("订单当事人不能复核本单。", 403);
    }

    private static async Task<HostedDisputeView> RequiredDisputeAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid orderKey, Guid? buyer, CancellationToken ct) => await ReadDisputeViewAsync(db, tx, orderKey, buyer, ct)
        ?? throw new ShopRegistrationException("争议记录不存在。", 404);

    private static async Task<HostedDisputeView?> ReadDisputeViewAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid orderKey, Guid? buyer, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<HostedDisputeView>(new CommandDefinition("""
            SELECT d.Id,h.RequestId AS OrderKey,d.Reason,d.OpenedOnUtc,d.Decision,d.ApprovedRefund,d.RefundKey
            FROM dbo.HostedOrderDispute d JOIN dbo.HostedCheckoutRequest h ON h.ShopOrderId=d.OrderId
            WHERE h.RequestId=@orderKey AND (@buyer::uuid IS NULL OR d.Buyer=@buyer)
            """, new { orderKey, buyer }, tx, cancellationToken: ct));
        if (row is null) return null;
        var evidence = await db.QueryAsync<HostedDisputeEvidence>(new CommandDefinition("""
            SELECT Party,Statement,CreatedOnUtc,PhotoTransferKey FROM dbo.HostedDisputeEvidence
            WHERE DisputeId=@Id ORDER BY CreatedOnUtc,RequestId
            """, row, tx, cancellationToken: ct));
        return row with { Evidence = evidence.ToArray() };
    }

    private static string DisputeText(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 2000 || text.Contains('\0'))
            throw new ShopRegistrationException("请填写不超过 2000 字的说明。", 400);
        return text;
    }

    private sealed record DisputedOrder(long Id, Guid Buyer, decimal ConfirmedPaidAmount, decimal RefundedAmount, Guid Owner);
    private sealed record DisputeEvidenceIdentity(string Statement, Guid? PhotoTransferKey);
}
