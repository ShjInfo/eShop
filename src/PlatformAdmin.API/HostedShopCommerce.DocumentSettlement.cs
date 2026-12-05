using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    internal Task<DocumentSettlement> SettleDocumentsAsync(Guid key,Guid buyer,DateTimeOffset now,Uri gateway,CancellationToken ct)=>
        CompleteDocumentOrderAsync(key,buyer,null,now,gateway,ct);

    internal Task<DocumentSettlement> ResolveDocumentsAsync(Guid key,Guid reviewer,DocumentResolution input,DateTimeOffset now,
        Uri gateway,CancellationToken ct)=>CompleteDocumentOrderAsync(key,reviewer,input,now,gateway,ct);

    private async Task<DocumentSettlement> CompleteDocumentOrderAsync(Guid key,Guid actor,DocumentResolution? review,DateTimeOffset now,
        Uri gateway,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        DocumentSettlement result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            await RequireCrewWritesAsync(db,tx,ct);
            var target=await DisputeOrderAsync(db,tx,key,review is null?actor:null,ct);
            var order=await ReadDocumentOrderCoreAsync(db,tx,key,ct);
            var lines=await ReadDocumentLinesAsync(db,tx,order.Id,ct);
            var accepted=lines.Where(l=>l.AcceptedKey.HasValue).Select(l=>l.LineKey).ToHashSet();
            HostedDisputeView? dispute=null;
            string? reason=null;
            HashSet<Guid> retain;
            if(review is null)
            {
                if(accepted.Count!=lines.Length || order.Disputed)
                    throw DocumentConflict("全部书面成果经客户验收后才可结算。争议期间停止日常结算。");
                retain=accepted;
            }
            else
            {
                await RequireIndependentReviewerAsync(db,tx,target,actor,ct);
                dispute=await RequiredDisputeAsync(db,tx,key,null,ct);
                if(!dispute.Evidence.Any(e=>e.Party=="buyer") || !dispute.Evidence.Any(e=>e.Party=="merchant"))
                    throw DocumentConflict("请核对双方证据和书面成果的验收记录。");
                reason=DisputeText(review.Reason);
                if(review.Retain is null || review.Retain.Length>lines.Length || review.Retain.Distinct().Count()!=review.Retain.Length)
                    throw DocumentConflict("请逐项核准保留的成交金额。");
                retain=review.Retain.ToHashSet();
                if(!retain.IsSubsetOf(accepted))
                    throw DocumentConflict("未验收的书面成果不能计入收入。口头说明不记作交付。");
                if(order.Category=="S22" && lines.Any(l=>l.FinalDisposition=="Retained" && !retain.Contains(l.LineKey)))
                    throw DocumentConflict("已逐批验收并结算的转写明细须保留。");
                if(retain.Count<lines.Length && now.UtcDateTime<order.DueAt)
                    throw DocumentConflict("成果仍在约定时限内，不能据此批准未交付退款。");
            }

            if(order.State=="InProgress")
            {
                if(!order.Paid || dispute?.Decision is not null) throw DocumentConflict("订单尚未付清或争议已有处理结果。");
                var earned=lines.Where(l=>retain.Contains(l.LineKey)).Sum(l=>l.Amount);
                var refund=order.Amount-earned;
                var unposted=lines.Where(l=>retain.Contains(l.LineKey) && l.FinalDisposition!="Retained").Select(l=>l.LineKey).ToArray();
                if(unposted.Length>0)
                {
                    var items=(await db.QueryAsync<long>(new CommandDefinition("""
                        SELECT Id FROM dbo.ShopOrderItem WHERE ShopOrderId=@Id AND ProductKey=ANY(@unposted)
                        """,new{order.Id,unposted},tx,cancellationToken:ct))).ToArray();
                    if(items.Length!=unposted.Length) throw DocumentConflict("原成交成果明细不完整。");
                    await ShopSales.PostStocklessItemsAsync(db,tx,order.Id,key,items.Select(id=>new ShopSalesDeliveryRequestLine(id,1)).ToArray(),
                        "书面成果验收",refund==0,actor,ct);
                }
                else if(refund==0)
                {
                    await db.ExecuteAsync(new CommandDefinition("""
                        UPDATE dbo.ShopOrder SET OrderStatus=6,CompletedOnUtc=clock_timestamp(),UpdatedOnUtc=clock_timestamp() WHERE Id=@Id
                        """,new{order.Id},tx,cancellationToken:ct));
                }
                if(retain.Count>0)
                {
                    var posted=await db.ExecuteScalarAsync<decimal>(new CommandDefinition("""
                        SELECT coalesce(sum(Amount),0) FROM dbo.AccountsReceivable WHERE ShopOrderId=@Id
                        """,new{order.Id},tx,cancellationToken:ct));
                    if(posted!=earned) throw DocumentConflict("成果成交价与确认收入不一致。");
                }
                Guid? refundKey=refund>0 ? Guid.NewGuid() : null;
                if(refundKey.HasValue)
                    await db.ExecuteAsync(new CommandDefinition("""
                        INSERT INTO dbo.DocumentServiceRefund(OrderId,DisputeId,RefundKey,Amount) VALUES(@Id,@disputeId,@refundKey,@refund)
                        """,new{order.Id,disputeId=dispute?.Id,refundKey,refund},tx,cancellationToken:ct));
                if(dispute is not null)
                    await db.ExecuteAsync(new CommandDefinition("""
                        UPDATE dbo.HostedOrderDispute SET Decision=@reason,ApprovedRefund=@refund,ReviewedBy=@actor,
                            ReviewedOnUtc=clock_timestamp() WHERE Id=@disputeId
                        """,new{reason,refund,actor,disputeId=dispute.Id},tx,cancellationToken:ct));
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.DocumentServiceLineState SET FinalDisposition=CASE WHEN LineKey=ANY(@retained) THEN 'Retained' ELSE 'RefundPending' END
                    WHERE OrderId=@Id;
                    UPDATE dbo.DocumentServiceOrder SET State=@state WHERE OrderId=@Id
                    """,new{order.Id,retained=retain.ToArray(),state=refund>0?"RefundPending":"Settled"},tx,cancellationToken:ct));
                await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"SettleDocumentService",actor,null,
                    new{retained=retain,earned,refund,refundKey,disputeId=dispute?.Id},ct);
            }
            else if(!retain.SetEquals(lines.Where(line=>line.FinalDisposition=="Retained").Select(line=>line.LineKey))
                || dispute?.Decision!=reason || (review is null && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                    SELECT EXISTS(SELECT 1 FROM dbo.HostedOrderDispute WHERE OrderId=@Id)
                    """,new{order.Id},tx,cancellationToken:ct))))
            {
                throw DocumentConflict("本单已作出结算，请查看原验收及退款凭据。");
            }

            result=await db.QuerySingleAsync<DocumentSettlement>(new CommandDefinition("""
                SELECT o.PayableAmount-coalesce(f.Amount,0) AS EarnedAmount,coalesce(f.Amount,0) AS ApprovedRefund,
                    f.RefundKey,f.AppliedAt
                FROM dbo.ShopOrder o LEFT JOIN dbo.DocumentServiceRefund f ON f.OrderId=o.Id WHERE o.Id=@Id
                """,new{order.Id},tx,cancellationToken:ct));
            await tx.CommitAsync(ct);
        }
        if(result.RefundKey.HasValue && result.AppliedAt is null) await ProcessDocumentRefundsAsync(db,gateway,ct,key);
        return result;
    }

    internal static async Task ProcessDocumentRefundsAsync(NpgsqlConnection db,Uri gateway,CancellationToken ct,Guid? orderKey=null)
    {
        for(var i=0;i<(orderKey.HasValue?1:8);i++)
        {
            HostedRefundDispatch? refund;
            await using(var tx=await db.BeginTransactionAsync(ct))
            {
                await RequireCrewWritesAsync(db,tx,ct);
                refund=await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH pending AS (SELECT r.OrderId,p.PaymentKey FROM dbo.DocumentServiceRefund r
                        JOIN dbo.ShopOrder o ON o.Id=r.OrderId JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE r.AppliedAt IS NULL AND r.NextAttempt<=clock_timestamp() AND o.OrderStatus=2 AND o.PrepaidAmount>=r.Amount
                        AND (@orderKey::uuid IS NULL OR o.ShopOrderKey=@orderKey)
                        ORDER BY r.NextAttempt,r.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED)
                    UPDATE dbo.DocumentServiceRefund r SET NextAttempt=clock_timestamp()+interval '1 minute'
                    FROM pending p WHERE r.OrderId=p.OrderId RETURNING r.RefundKey,p.PaymentKey,r.Amount
                    """,new{orderKey},tx,cancellationToken:ct));
                await tx.CommitAsync(ct);
            }
            if(refund is null) return;
            await SendHostedRefundAsync(db, gateway,refund,ct);
        }
    }
}
