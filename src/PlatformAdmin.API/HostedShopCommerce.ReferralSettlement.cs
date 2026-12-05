using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record ReferralResolution(bool Retain,string Reason);
internal sealed record ReferralSettlement(decimal RecognizedAmount,decimal ApprovedRefund,Guid? RefundKey,DateTime? AppliedAt)
{
    public decimal RefundedAmount=>AppliedAt.HasValue?ApprovedRefund:0;
}

public sealed partial class HostedShopCommerce
{
    internal Task<ReferralSettlement> SettleReferralAsync(Guid key,Guid buyer,DateTimeOffset now,Uri gateway,CancellationToken ct)=>
        CompleteReferralAsync(key,buyer,null,now,gateway,ct);

    internal Task<ReferralSettlement> ResolveReferralAsync(Guid key,Guid reviewer,ReferralResolution input,DateTimeOffset now,
        Uri gateway,CancellationToken ct)=>CompleteReferralAsync(key,reviewer,input,now,gateway,ct);

    private async Task<ReferralSettlement> CompleteReferralAsync(Guid key,Guid actor,ReferralResolution? review,DateTimeOffset now,
        Uri gateway,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        ReferralSettlement result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            await RequireCrewWritesAsync(db,tx,ct);
            var initial=await ReadReferralPaymentAsync(db,tx,key,ct);
            var quote=await ReadReferralQuoteAsync(db,tx,initial.QuoteKey,ct,true);
            if(initial.Kind=="Result")
                await db.ExecuteScalarAsync<long>(new CommandDefinition("""
                    SELECT o.Id FROM dbo.ReferralPayment p JOIN dbo.ShopOrder o ON o.Id=p.OrderId
                    WHERE p.QuoteKey=@QuoteKey AND p.Kind='Base' FOR UPDATE OF o
                    """,new{quote.QuoteKey},tx,cancellationToken:ct));
            await DisputeOrderAsync(db,tx,key,review is null?actor:null,ct);
            var order=await ReadReferralPaymentAsync(db,tx,key,ct);
            HostedDisputeView? dispute=null;
            string? reason=null;
            var retain=review?.Retain??true;
            if(review is null)
            {
                if(await ReferralDisputedAsync(db,tx,quote.QuoteKey,ct))
                    throw ReferralConflict("争议期间停止收费及日常结算。");
                if(order.State!="Open" && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                    SELECT EXISTS(SELECT 1 FROM dbo.HostedOrderDispute WHERE OrderId=@Id)
                    """,new{order.Id},tx,cancellationToken:ct)))
                    throw ReferralConflict("本单已有争议决定，请查看原处理及款项凭据。");
            }
            else
            {
                await RequireReferralReviewerAsync(db,tx,key,quote,actor,ct);
                dispute=await RequiredDisputeAsync(db,tx,key,null,ct);
                reason=DisputeText(review.Reason);
                if(!dispute.Evidence.Any(e=>e.Party=="buyer") || !dispute.Evidence.Any(e=>e.Party=="merchant"))
                    throw ReferralConflict("须核对双方提交的引荐或签约证据。");
                if(dispute.Decision is not null && (dispute.Decision!=reason || dispute.ApprovedRefund!=(retain?0:order.Amount)))
                    throw ReferralConflict("争议已有不同决定，请查看原凭据。");
            }

            if(order.State=="Open")
            {
                if(!order.Paid || dispute?.Decision is not null) throw ReferralConflict("订单尚未付清或已有处理结果。");
                if(retain)
                {
                    if(order.Kind=="Base")
                    {
                        var proof=await ReadReferralProofAsync(db,tx,order.Id,ct);
                        if(proof?.AcceptedAt is null) throw ReferralConflict("基础费须凭客户验收的引荐记录结算。");
                    }
                    else
                    {
                        if(!quote.HasAuthorization || !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                            SELECT EXISTS(SELECT 1 FROM dbo.ReferralPayment p JOIN dbo.ReferralResultClaim c ON c.BaseOrderId=p.OrderId
                                WHERE p.QuoteKey=@QuoteKey AND p.Kind='Base' AND p.State='Recognized')
                                AND NOT EXISTS(SELECT 1 FROM dbo.ReferralPayment p JOIN dbo.HostedOrderDispute d ON d.OrderId=p.OrderId
                                    WHERE p.QuoteKey=@QuoteKey AND p.Kind='Base'
                                        AND (d.Decision IS NULL OR d.ApprovedRefund>0 AND d.RefundKey IS NULL))
                            """,new{quote.QuoteKey},tx,cancellationToken:ct)))
                            throw ReferralConflict("结果费用须具备有效授权、已核验成交依据及已结案的基础服务。");
                    }
                    var item=await db.QuerySingleAsync<long>(new CommandDefinition("""
                        SELECT Id FROM dbo.ShopOrderItem WHERE ShopOrderId=@Id AND Quantity=1
                        """,new{order.Id},tx,cancellationToken:ct));
                    await ShopSales.PostStocklessItemsAsync(db,tx,order.Id,key,[new(item,1)],
                        order.Kind=="Base"?"引荐服务验收":"已核验成交条件",true,actor,ct);
                    await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.ReferralPayment SET State='Recognized' WHERE OrderId=@Id",
                        new{order.Id},tx,cancellationToken:ct));
                }
                else
                {
                    if(dispute is null || order.Kind=="Base" && quote.HasAuthorization && now.UtcDateTime<quote.BaseDueAt)
                        throw ReferralConflict("基础服务仍在期限内或缺少争议决定。");
                    var refundKey=Guid.NewGuid();
                    await db.ExecuteAsync(new CommandDefinition("""
                        INSERT INTO dbo.ReferralRefund(OrderId,DisputeId,RefundKey,Amount) VALUES(@Id,@disputeId,@refundKey,@Amount);
                        UPDATE dbo.ReferralPayment SET State='RefundPending' WHERE OrderId=@Id
                        """,new{order.Id,order.Amount,disputeId=dispute.Id,refundKey},tx,cancellationToken:ct));
                    await ShopAuditWriter.WriteAsync(db,tx,"ReferralRefund",refundKey,"Approve",actor,null,
                        new{key,dispute.Id,order.Kind,order.Amount},ct);
                }
                await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"SettleReferral",actor,null,
                    new{order.Kind,retain,order.Amount,disputeId=dispute?.Id},ct);
            }
            else if(retain!=(order.State=="Recognized"))
                throw ReferralConflict("款项已有不同的结算或退款记录，请查看原单。");

            if(dispute is {Decision:null})
            {
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.HostedOrderDispute SET Decision=@reason,ApprovedRefund=@refund,ReviewedBy=@actor,
                        ReviewedOnUtc=clock_timestamp() WHERE Id=@disputeId
                    """,new{reason,refund=retain?0:order.Amount,actor,disputeId=dispute.Id},tx,cancellationToken:ct));
                await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ResolveReferralDispute",actor,null,
                    new{dispute.Id,retain,reason},ct);
            }

            result=await db.QuerySingleAsync<ReferralSettlement>(new CommandDefinition("""
                SELECT coalesce((SELECT sum(a.Amount) FROM dbo.AccountsReceivable a WHERE a.ShopOrderId=p.OrderId),0) AS RecognizedAmount,
                    coalesce(r.Amount,0) AS ApprovedRefund,r.RefundKey,r.AppliedAt
                FROM dbo.ReferralPayment p LEFT JOIN dbo.ReferralRefund r ON r.OrderId=p.OrderId WHERE p.OrderId=@Id
                """,new{order.Id},tx,cancellationToken:ct));
            await tx.CommitAsync(ct);
        }
        if(result.RefundKey.HasValue && result.AppliedAt is null) await ProcessReferralRefundsAsync(db,gateway,ct,key);
        return result;
    }

    internal static async Task ProcessReferralRefundsAsync(NpgsqlConnection db,Uri gateway,CancellationToken ct,Guid? orderKey=null)
    {
        for(var i=0;i<(orderKey.HasValue?1:8);i++)
        {
            HostedRefundDispatch? refund;
            await using(var tx=await db.BeginTransactionAsync(ct))
            {
                await RequireCrewWritesAsync(db,tx,ct);
                refund=await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH pending AS (SELECT r.OrderId,p.PaymentKey FROM dbo.ReferralRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
                        JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE r.AppliedAt IS NULL AND r.NextAttempt<=clock_timestamp() AND o.OrderStatus=2 AND o.PrepaidAmount>=r.Amount
                        AND (@orderKey::uuid IS NULL OR o.ShopOrderKey=@orderKey)
                        ORDER BY r.NextAttempt,r.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED)
                    UPDATE dbo.ReferralRefund r SET NextAttempt=clock_timestamp()+interval '1 minute'
                    FROM pending p WHERE r.OrderId=p.OrderId RETURNING r.RefundKey,p.PaymentKey,r.Amount
                    """,new{orderKey},tx,cancellationToken:ct));
                await tx.CommitAsync(ct);
            }
            if(refund is null) return;
            await SendHostedRefundAsync(db, gateway,refund,ct);
        }
    }
}
