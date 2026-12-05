using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record EventCancellation(string Reason);
internal sealed record EventDisputeResolution(string Reason);
internal sealed record EventSettlement(int DeliveredSeats, decimal RecognizedAmount, decimal ApprovedRefund, Guid? RefundKey, DateTime? AppliedAt)
{
    public decimal RefundedAmount=>AppliedAt.HasValue?ApprovedRefund:0;
}

public sealed partial class HostedShopCommerce
{
    internal async Task<EventSessionView> CancelEventSessionAsync(Guid key,Guid actor,EventCancellation input,
        DateTimeOffset now,Uri? gateway,CancellationToken ct)
    {
        var reason=DisputeText(input.Reason);
        await using var db=await OpenAsync(ct);
        EventSessionView session;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            await RequireCrewWritesAsync(db,tx,ct);
            session=await LockEventSessionAsync(db,tx,key,ct);
            if(session.CancelledAt.HasValue)
            {
                if(session.CancelReason!=reason) throw EventConflict("本场次已取消，请查看原记录。");
            }
            else
            {
                if(now.UtcDateTime>=session.StartsAt) throw EventConflict("已开始的场次须按实际履约处理售后。");
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.EventSession SET CancelledAt=@at,CancelReason=@reason WHERE SessionKey=@key;
                    UPDATE dbo.EventRegistration SET State='Cancelled' WHERE SessionKey=@key AND OrderId IS NULL
                    """,new{key,reason,at=now.UtcDateTime},tx,cancellationToken:ct));
                var orders=await db.QueryAsync<EventCancellationOrder>(new CommandDefinition("""
                    SELECT o.Id,o.ShopOrderKey,o.OrderStatus::int AS OrderStatus,o.ConfirmedPaidAmount AS Paid
                    FROM dbo.EventRegistration r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
                    WHERE r.SessionKey=@key AND r.State='Open' ORDER BY o.Id FOR UPDATE OF o
                    """,new{key},tx,cancellationToken:ct));
                foreach(var order in orders)
                {
                    if(order.OrderStatus==1)
                    {
                        await db.ExecuteAsync(new CommandDefinition("""
                            UPDATE dbo.ShopOrder SET OrderStatus=4,UpdatedOnUtc=clock_timestamp(),RowVersion=RowVersion+1 WHERE Id=@Id
                            """,order,tx,cancellationToken:ct));
                    }
                    if(order.Paid<=0)
                    {
                        await db.ExecuteAsync(new CommandDefinition("""
                            UPDATE dbo.EventRegistration SET State='Cancelled' WHERE OrderId=@Id
                            """,order,tx,cancellationToken:ct));
                    }
                    else if(!await EventDisputedAsync(db,tx,order.Id,ct))
                    {
                        await QueueEventRefundAsync(db,tx,order.Id,order.ShopOrderKey,order.Paid,null,actor,ct);
                    }
                }
                session=await LockEventSessionAsync(db,tx,key,ct);
                await ShopAuditWriter.WriteAsync(db,tx,"EventSession",key,"Cancel",actor,null,new{reason,session.CancelledAt},ct);
            }
            await tx.CommitAsync(ct);
        }
        if(gateway is not null) await ProcessEventRefundsAsync(db,gateway,ct);
        return session;
    }

    internal async Task<EventSettlement> CompleteEventRegistrationAsync(Guid key,Guid actor,EventDisputeResolution? review,
        DateTimeOffset now,Uri gateway,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        EventSettlement result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            await RequireCrewWritesAsync(db,tx,ct);
            var registration=await ReadEventRegistrationRowAsync(db,tx,key,ct);
            var session=await LockEventSessionAsync(db,tx,registration.SessionKey,ct);
            var order=await DisputeOrderAsync(db,tx,key,review is null?actor:null,ct);
            registration=await ReadEventRegistrationRowAsync(db,tx,key,ct);
            if(registration.OrderId!=order.Id || order.ConfirmedPaidAmount<=0)
                throw EventConflict("只可结算票款已到账的报名。");
            if(session.CancelledAt is null && now.UtcDateTime<session.EndsAt)
                throw EventConflict("本场次仍在履约期内。");
            HostedDisputeView? dispute=null;
            string? reason=null;
            if(review is null)
            {
                if(await EventDisputedAsync(db,tx,order.Id,ct)) throw EventConflict("报名存在未决争议，请先复核。");
            }
            else
            {
                await RequireIndependentReviewerAsync(db,tx,order,actor,ct);
                dispute=await RequiredDisputeAsync(db,tx,key,null,ct);
                if(!dispute.Evidence.Any(e=>e.Party=="buyer") || !dispute.Evidence.Any(e=>e.Party=="merchant"))
                    throw EventConflict("须核对双方对入场情况提交的证据。");
                reason=DisputeText(review.Reason);
                if(dispute.Decision is not null && dispute.Decision!=reason)
                    throw EventConflict("争议已有复核决定，请查看原凭据。");
            }
            var checkedIn=await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT count(*)::int FROM dbo.EventSeat WHERE RegistrationKey=@key AND CheckedInAt IS NOT NULL
                """,new{key},tx,cancellationToken:ct));
            var earned=session.SeatPrice*checkedIn;
            var refund=order.ConfirmedPaidAmount-earned;
            if(registration.State=="Open")
            {
                if(earned>0)
                {
                    var item=await db.QuerySingleAsync<long>(new CommandDefinition("""
                        SELECT Id FROM dbo.ShopOrderItem WHERE ShopOrderId=@Id
                        """,new{order.Id},tx,cancellationToken:ct));
                    await ShopSales.PostStocklessItemsAsync(db,tx,order.Id,key,[new(item,checkedIn)],
                        "活动已核销席位",refund==0,actor,ct);
                }
                if(refund>0) await QueueEventRefundAsync(db,tx,order.Id,key,refund,dispute?.Id,actor,ct);
                else await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.EventRegistration SET State='Complete' WHERE RegistrationKey=@key
                    """,new{key},tx,cancellationToken:ct));
                if(dispute is not null)
                {
                    await db.ExecuteAsync(new CommandDefinition("""
                        UPDATE dbo.HostedOrderDispute SET Decision=@reason,ApprovedRefund=@refund,ReviewedBy=@actor,
                            ReviewedOnUtc=clock_timestamp() WHERE Id=@disputeId
                        """,new{reason,refund,actor,disputeId=dispute.Id},tx,cancellationToken:ct));
                }
                await ShopAuditWriter.WriteAsync(db,tx,"EventRegistration",key,"SettleSeats",actor,null,
                    new{checkedIn,earned,refund,disputeId=dispute?.Id},ct);
            }
            else if(dispute is {Decision:null})
                throw EventConflict("本报名已有结算或退款记录。");
            result=await db.QuerySingleAsync<EventSettlement>(new CommandDefinition("""
                SELECT @checkedIn AS DeliveredSeats,
                    coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=r.OrderId),0) AS RecognizedAmount,
                    coalesce(x.Amount,0) AS ApprovedRefund,x.RefundKey,x.AppliedAt
                FROM dbo.EventRegistration r LEFT JOIN dbo.EventRegistrationRefund x ON x.OrderId=r.OrderId
                WHERE r.RegistrationKey=@key
                """,new{key,checkedIn},tx,cancellationToken:ct));
            await tx.CommitAsync(ct);
        }
        if(result.RefundKey.HasValue && result.AppliedAt is null) await ProcessEventRefundsAsync(db,gateway,ct,key);
        return result;
    }

    private static async Task QueueEventRefundAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,Guid key,
        decimal amount,Guid? disputeId,Guid actor,CancellationToken ct)
    {
        var refundKey=Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.EventRegistrationRefund(OrderId,DisputeId,RefundKey,Amount) VALUES(@id,@disputeId,@refundKey,@amount);
            UPDATE dbo.EventRegistration SET State='RefundPending' WHERE OrderId=@id
            """,new{id,disputeId,refundKey,amount},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"EventRegistration",key,"ApproveRefund",actor,null,new{refundKey,amount,disputeId},ct);
    }

    internal static async Task ProcessEventRefundsAsync(NpgsqlConnection db,Uri gateway,CancellationToken ct,Guid? orderKey=null)
    {
        for(var i=0;i<(orderKey.HasValue?1:8);i++)
        {
            HostedRefundDispatch? refund;
            await using(var tx=await db.BeginTransactionAsync(ct))
            {
                await RequireCrewWritesAsync(db,tx,ct);
                refund=await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH pending AS (SELECT r.OrderId,p.PaymentKey FROM dbo.EventRegistrationRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
                        JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE r.AppliedAt IS NULL AND r.NextAttempt<=clock_timestamp() AND o.OrderStatus=2 AND o.PrepaidAmount>=r.Amount
                        AND (@orderKey::uuid IS NULL OR o.ShopOrderKey=@orderKey)
                        ORDER BY r.NextAttempt,r.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED)
                    UPDATE dbo.EventRegistrationRefund r SET NextAttempt=clock_timestamp()+interval '1 minute'
                    FROM pending p WHERE r.OrderId=p.OrderId RETURNING r.RefundKey,p.PaymentKey,r.Amount
                    """,new{orderKey},tx,cancellationToken:ct));
                await tx.CommitAsync(ct);
            }
            if(refund is null) return;
            await SendHostedRefundAsync(db, gateway,refund,ct);
        }
    }

    private sealed record EventCancellationOrder(long Id,Guid ShopOrderKey,int OrderStatus,decimal Paid);
}
