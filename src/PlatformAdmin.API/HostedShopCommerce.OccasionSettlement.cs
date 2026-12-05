using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    internal async Task<OccasionSettlement> CompleteOccasionAsync(Guid key,Guid actor,OccasionReview? review,
        DateTimeOffset now,Uri gateway,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        OccasionSettlement result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            await RequireCrewWritesAsync(db,tx,ct);
            var paid=await DisputeOrderAsync(db,tx,key,review is null?actor:null,ct);
            var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
            if(paid.ConfirmedPaidAmount<=0) throw OccasionConflict("尚无已确认的实际付款。");
            var lines=await ReadOccasionOrderLinesAsync(db,tx,order.Id,ct);
            if(order.Category=="S20" && order.State=="Open" && (review is null || review.Retain is {Length:>0})
                && !await HasDelegationSettlementReceiptAsync(db,tx,order,ct))
                throw OccasionConflict("缺少本单递交回执，代递明细无法结算。");
            if(lines.Any(line=>IsOccasionSupplementLine(line.Kind))) throw OccasionConflict("请在原服务订单办理加价结算。");
            if(order.Category=="S26" && now.UtcDateTime<order.DueAt) throw OccasionConflict("请在本服务月结束后办理月度结算或复核。");
            var boardingReturn=order.Category=="S27"?await RequireBoardingReturnAsync(db,tx,order.Id,ct):(DateTime?)null;
            var postedBoardingItems=boardingReturn.HasValue?await ReadPostedBoardingItemsAsync(db,tx,order.Id,ct):[];
            var dumplingAllocation=order.Category=="G11" && lines.Any(line=>line.Kind=="DumplingTail");
            var individual=SettlesSampleLines(order.Category) || IsPreparedFood(order.Category) && lines.Length>1 || dumplingAllocation;
            HostedDisputeView? dispute=null;
            string? reason=null;
            var accepted=lines.Where(x=>x.AcceptedAt.HasValue).ToArray();
            var retain=accepted;
            if(review is null)
            {
                var unusedGardenVisits=order.Category=="S24" && now.UtcDateTime>=order.DueAt
                    && !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS(SELECT 1 FROM dbo.OccasionOrderLine l JOIN dbo.OccasionServiceHandoff h ON h.OrderItemId=l.OrderItemId
                        WHERE l.OrderId=@Id AND l.AcceptedAt IS NULL)
                        """,new{order.Id},tx,cancellationToken:ct));
                if(await EventDisputedAsync(db,tx,order.Id,ct)
                    || IsSampleService(order.Category) && !unusedGardenVisits
                        && lines.Any(line=>(boardingReturn is null || line.EndsAt<=boardingReturn) && (line.AcceptedAt is null || line.UnitsDelivered!=line.Units))
                    || lines.Any(line=>line.ProofKey.HasValue && !line.AcceptedAt.HasValue))
                    throw OccasionConflict("尚有未验收的履约凭据或未结案的争议，请提交复核。");
            }
            else
            {
                await RequireIndependentReviewerAsync(db,tx,paid,actor,ct);
                if(boardingReturn.HasValue)
                    await RequireBoardingReviewPhotosAsync(db,tx,order,actor,review.CheckedTransfers,ct);
                dispute=await RequiredDisputeAsync(db,tx,key,null,ct);
                reason=DisputeText(review.Reason);
                if(!dispute.Evidence.Any(e=>e.Party=="buyer") || !dispute.Evidence.Any(e=>e.Party=="merchant"))
                    throw OccasionConflict("须核对双方的服务交付及争议材料。");
                var keys=review.Retain?.ToHashSet() ?? throw new ShopRegistrationException("请确认独立复核的履约明细。",400);
                retain=lines.Where(line=>line.ProofKey.HasValue && keys.Contains(line.LineKey)
                    && (boardingReturn is null || line.EndsAt<=boardingReturn)).ToArray();
                if(retain.Length!=keys.Count) throw OccasionConflict("未提交实际履约凭据的明细不能结算。");
                if(individual && order.Category!="S27" && accepted.Any(line=>!keys.Contains(line.LineKey)))
                    throw OccasionConflict("已确认且已结算的明细须保留。");
                if(!postedBoardingItems.IsSubsetOf(retain.Select(line=>line.OrderItemId)))
                    throw OccasionConflict("已验收且已入账的寄养日须保留。");
            }
            var earned=order.Category is "G08" or "S19" or "S21" or "S23" or "S24" or "S26" or "S27" or "S30" or "S31" || order.Category=="G09" && individual || dumplingAllocation
                ?await db.ExecuteScalarAsync<decimal>(new CommandDefinition("""
                    SELECT coalesce(sum(round(i.NetPaidAllocation*l.UnitsDelivered/i.Quantity,2)),0)
                    FROM dbo.ShopOrderItem i JOIN dbo.OccasionOrderLine l ON l.OrderItemId=i.Id WHERE i.ShopOrderId=@Id AND i.Id=ANY(@kept)
                    """,new{order.Id,kept=retain.Select(line=>line.OrderItemId).ToArray()},tx,cancellationToken:ct))
                :retain.Sum(line=>line.UnitPrice*line.UnitsDelivered!.Value);
            var refund=paid.ConfirmedPaidAmount-earned;
            if(refund<0 || refund>0 && boardingReturn is null && now.UtcDateTime<order.DueAt
                && !(dispute is not null && (order.Category=="G10" || dumplingAllocation)
                    && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS(SELECT 1 FROM dbo.OccasionNoodleHandoff WHERE OrderId=@Id AND RefusedAt IS NOT NULL)
                            OR EXISTS(SELECT 1 FROM dbo.OccasionDumplingHandoff d JOIN dbo.OccasionHotDish h ON h.OrderId=d.OrderId
                                WHERE d.OrderId=@Id AND (d.RefusedAt IS NOT NULL OR h.PickedUpAt IS NOT NULL AND d.OfferedPieces<d.OrderedPieces))
                        """,new{order.Id},tx,cancellationToken:ct))))
                throw OccasionConflict("服务仍在交付期内或计费金额不一致。");
            if (order.Category=="S23" && review is not null && dispute?.Decision is null)
                await RequireInspectionReviewAsync(db,tx,order.Id,review.CheckedTransfers,ct);
            var persistedRefund=dispute?.Decision is not null && individual
                ?await db.ExecuteScalarAsync<decimal>(new CommandDefinition("""
                    SELECT coalesce(sum(Amount),0) FROM dbo.OccasionRefund WHERE DisputeId=@id
                    """,new{id=dispute.Id},tx,cancellationToken:ct)):refund;
            if(dispute?.Decision is not null && (dispute.Decision!=reason || dispute.ApprovedRefund!=persistedRefund))
                throw OccasionConflict("争议已有不同决定，请查看原单。");
            if(order.State=="Open")
            {
                if(individual)
                {
                    foreach(var line in retain)
                    {
                        // S26 posts new base-fee lines on acceptance. Its repair order still settles at month close.
                        if(order.Category=="S26" && await ReadSampleHandoffAsync(db,tx,line.OrderItemId,ct) is {PostedAt:not null})
                            await PostSampleSupplementAsync(db,tx,line.OrderItemId,actor,ct);
                        else if(order.Category=="S26" || order.Category=="S27" && !postedBoardingItems.Contains(line.OrderItemId)
                            || line.AcceptedAt is null || order.Category is ("S30" or "S31")
                                && await ReadSampleHandoffAsync(db,tx,line.OrderItemId,ct) is {PostedAt:null})
                            await PostSampleLineAsync(db,tx,order,key,line,actor,ct);
                    }
                    refund+=await ResolveSampleSupplementsAsync(db,tx,lines,retain.Select(l=>l.LineKey).ToHashSet(),dispute?.Id,actor,ct);
                    if(refund==0)
                        await db.ExecuteAsync(new CommandDefinition("""
                            UPDATE dbo.ShopOrder SET OrderStatus=6,CompletedOnUtc=clock_timestamp(),UpdatedOnUtc=clock_timestamp()
                            WHERE Id=@Id
                            """,new{order.Id},tx,cancellationToken:ct));
                }
                else if(earned>0)
                    await ShopSales.PostStocklessItemsAsync(db,tx,order.Id,key,
                        retain.Select(line=>new ShopSalesDeliveryRequestLine(line.OrderItemId,line.UnitsDelivered!.Value)).ToArray(),
                        IsPreparedFood(order.Category)?"确认餐饮订单自取":"礼艺服务已复核交付",refund==0,actor,ct);
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionOrder SET State=@state WHERE OrderId=@Id
                    """,new{order.Id,state=refund>0?"RefundPending":"Complete"},tx,cancellationToken:ct));
                var baseRefund=paid.ConfirmedPaidAmount-earned;
                if(baseRefund>0)
                {
                    var refundKey=Guid.NewGuid();
                    await db.ExecuteAsync(new CommandDefinition("""
                        INSERT INTO dbo.OccasionRefund(OrderId,DisputeId,RefundKey,Amount) VALUES(@Id,@disputeId,@refundKey,@refund)
                        """,new{order.Id,disputeId=dispute?.Id,refundKey,refund=baseRefund},tx,cancellationToken:ct));
                    await ShopAuditWriter.WriteAsync(db,tx,"OccasionRefund",refundKey,"Approve",actor,null,new{key,refund=baseRefund},ct);
                }
                if(dispute is not null)
                    await db.ExecuteAsync(new CommandDefinition("""
                        UPDATE dbo.HostedOrderDispute SET Decision=@reason,ApprovedRefund=@refund,ReviewedBy=@actor,
                            ReviewedOnUtc=clock_timestamp() WHERE Id=@disputeId
                        """,new{reason,refund,actor,disputeId=dispute.Id},tx,cancellationToken:ct));
                await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"SettleOccasion",actor,null,
                    new{earned,refund,lines=retain.Select(line=>new{line.LineKey,line.ProofKey,line.UnitsDelivered}),disputeId=dispute?.Id,
                        checkedInspectionPhotos=order.Category=="S23"?review?.CheckedTransfers:null},ct);
            }
            else if(dispute is {Decision:null}) throw OccasionConflict("本单已有结算或退款记录。");
            result=await db.QuerySingleAsync<OccasionSettlement>(new CommandDefinition("""
                SELECT coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=r.OrderId),0) AS RecognizedAmount,
                    coalesce((SELECT sum(f.Amount) FROM dbo.OccasionRefund f WHERE f.DisputeId=@disputeId AND @includeSupplements),x.Amount,0) AS ApprovedRefund,
                    x.RefundKey,CASE WHEN @includeSupplements AND EXISTS(
                        SELECT 1 FROM dbo.OccasionRefund f WHERE f.DisputeId=@disputeId AND f.AppliedAt IS NULL
                    ) THEN NULL ELSE x.AppliedAt END AS AppliedAt
                FROM dbo.OccasionOrder r LEFT JOIN dbo.OccasionRefund x ON x.OrderId=r.OrderId WHERE r.OrderId=@Id
                """,new{order.Id,disputeId=dispute?.Id,includeSupplements=individual},tx,cancellationToken:ct));
            await tx.CommitAsync(ct);
        }
        if(result.RefundKey.HasValue && result.AppliedAt is null) await ProcessOccasionRefundsAsync(db,gateway,ct,key);
        return result;
    }

    internal static async Task ProcessOccasionRefundsAsync(NpgsqlConnection db,Uri gateway,CancellationToken ct,Guid? orderKey=null)
    {
        for(var i=0;i<(orderKey.HasValue?17:8);i++)
        {
            HostedRefundDispatch? refund;
            await using(var tx=await db.BeginTransactionAsync(ct))
            {
                await RequireCrewWritesAsync(db,tx,ct);
                refund=await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH pending AS (SELECT r.OrderId,p.PaymentKey FROM dbo.OccasionRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
                        JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE r.AppliedAt IS NULL AND r.NextAttempt<=clock_timestamp() AND o.OrderStatus=2 AND o.PrepaidAmount>=r.Amount
                        AND (@orderKey::uuid IS NULL OR o.ShopOrderKey=@orderKey OR EXISTS(
                            SELECT 1 FROM dbo.HostedOrderDispute d JOIN dbo.ShopOrder root ON root.Id=d.OrderId
                            WHERE d.Id=r.DisputeId AND root.ShopOrderKey=@orderKey))
                        ORDER BY r.NextAttempt,r.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED)
                    UPDATE dbo.OccasionRefund r SET NextAttempt=clock_timestamp()+interval '1 minute'
                    FROM pending p WHERE r.OrderId=p.OrderId RETURNING r.RefundKey,p.PaymentKey,r.Amount
                    """,new{orderKey},tx,cancellationToken:ct));
                await tx.CommitAsync(ct);
            }
            if(refund is null) return;
            await SendHostedRefundAsync(db, gateway,refund,ct);
        }
    }
}
