using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    internal Task<CrewSettlement> SettleCrewAsync(Guid key,Guid buyer,Uri gateway,CancellationToken ct)=>
        CompleteCrewAsync(key,buyer,null,gateway,ct);

    internal Task<CrewSettlement> ResolveCrewAsync(Guid key,Guid reviewer,CrewResolution resolution,Uri gateway,CancellationToken ct)=>
        CompleteCrewAsync(key,reviewer,resolution,gateway,ct);

    private async Task<CrewSettlement> CompleteCrewAsync(Guid key,Guid actor,CrewResolution? resolution,Uri gateway,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        CrewSettlement result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            await RequireCrewWritesAsync(db,tx,ct);
            var target=await DisputeOrderAsync(db,tx,key,resolution is null?actor:null,ct);
            var order=await ReadCrewBookingAsync(db,tx,key,ct);
            var reports=await ReadCrewAssignmentsAsync(db,tx,order.Id,ct);
            HostedDisputeView? dispute=null;
            string? reason=null;
            CrewAccepted[] accepted;
            if(resolution is null)
            {
                if(order.Disputed || reports.Any(a=>!a.ConfirmedAt.HasValue))
                    throw CrewConflict("须由客户逐人确认工时。争议期间冻结日常结算。");
                accepted=reports.Select(a=>new CrewAccepted(a.ReportKey!.Value,a.Minutes!.Value,a.ExtraMinutes!.Value)).ToArray();
            }
            else
            {
                await RequireIndependentReviewerAsync(db,tx,target,actor,ct);
                dispute=await RequiredDisputeAsync(db,tx,key,null,ct);
                reason=DisputeText(resolution.Reason);
                if(!dispute.Evidence.Any(e=>e.Party=="buyer") || !dispute.Evidence.Any(e=>e.Party=="merchant"))
                    throw CrewConflict("请先核对双方的工时证据。");
                if(resolution.Workers is null || resolution.Workers.Length!=reports.Length || resolution.Workers.Any(x=>x is null)
                    || resolution.Workers.Select(a=>a.ReportKey).Distinct().Count()!=reports.Length)
                    throw CrewConflict("请逐人填写本人订单的履约时间复核结果。");
                accepted=resolution.Workers;
            }
            var byReport=accepted.ToDictionary(a=>a.ReportKey);
            foreach(var report in reports)
            {
                if(report.ReportKey is not {} reportKey || !byReport.TryGetValue(reportKey,out var actual)
                    || actual.Minutes<0 || actual.Minutes>report.Minutes || actual.ExtraMinutes<0 || actual.ExtraMinutes>report.ExtraMinutes
                    || (actual.ExtraMinutes>0 && actual.Minutes!=order.MinutesPerWorker))
                    throw CrewConflict("复核工时须引用本单报告且不能超过该人员申报上限。");
            }
            if(order.State!="Booked")
            {
                if(dispute?.Decision!=reason || reports.Any(a=>a.SettledMinutes!=byReport[a.ReportKey!.Value].Minutes
                    || a.SettledExtra!=byReport[a.ReportKey!.Value].ExtraMinutes))
                    throw CrewConflict("此订单已经按其他工时结算。");
                if(resolution is null && await db.ExecuteScalarAsync<bool>(new CommandDefinition(
                    "SELECT EXISTS(SELECT 1 FROM dbo.HostedOrderDispute WHERE OrderId=@Id)",new{order.Id},tx,cancellationToken:ct)))
                    throw CrewConflict("本单由争议复核结算，请查看决定及退款凭据。");
            }
            else
            {
                if(!order.Paid || dispute?.Decision is not null) throw CrewConflict("订单尚未付清或争议已有处理结果。");
                var paidExtra=await CrewExtraPaidAsync(db,tx,order,ct);
                var extras=accepted.Sum(a=>a.ExtraMinutes);
                if(extras>(paidExtra?order.ExtraMinutes:0))
                    throw CrewConflict("加项工时超过对应原付款上限。");
                var sale=(await db.QueryAsync<CrewSaleLine>(new CommandDefinition("""
                    SELECT a.Worker,i.Id AS ItemId FROM dbo.CrewAssignment a JOIN dbo.ShopOrderItem i
                    ON i.ShopOrderId=a.OrderId AND i.ProductKey=a.ItemKey WHERE a.OrderId=@Id
                    """,new{order.Id},tx,cancellationToken:ct))).ToDictionary(x=>x.Worker,x=>x.ItemId);
                var lines=reports.Select(a=>new ShopSalesDeliveryRequestLine(sale[a.Worker],byReport[a.ReportKey!.Value].Minutes))
                    .Where(a=>a.Quantity>0).ToArray();
                var earned=accepted.Sum(a=>CrewMoney(order.WorkerCharge*a.Minutes/order.MinutesPerWorker));
                var refund=await PostCrewPaymentAsync(db,tx,order.Id,key,order.Id,dispute?.Id,order.WorkerCharge*reports.Length,earned,lines,actor,ct);
                if(paidExtra)
                {
                    var item=await db.ExecuteScalarAsync<long>(new CommandDefinition("""
                        SELECT Id FROM dbo.ShopOrderItem WHERE ShopOrderId=@id
                        """,new{id=order.ExtraOrderId!.Value},tx,cancellationToken:ct));
                    var extraEarned=CrewMoney(order.ExtraCharge*extras/order.ExtraMinutes);
                    refund+=await PostCrewPaymentAsync(db,tx,order.ExtraOrderId!.Value,order.ExtraOrderKey!.Value,order.Id,dispute?.Id,
                        order.ExtraCharge,extraEarned,extras>0?[new(item,extras)]:[],actor,ct);
                }
                foreach(var a in accepted)
                    await db.ExecuteAsync(new CommandDefinition("""
                        UPDATE dbo.CrewAssignment SET SettledMinutes=@Minutes,SettledExtra=@ExtraMinutes
                        WHERE OrderId=@Id AND ReportKey=@ReportKey
                        """,new{order.Id,a.ReportKey,a.Minutes,a.ExtraMinutes},tx,cancellationToken:ct));
                if(dispute is not null)
                    await db.ExecuteAsync(new CommandDefinition("""
                        UPDATE dbo.HostedOrderDispute SET Decision=@reason,ApprovedRefund=@refund,ReviewedBy=@actor,
                            ReviewedOnUtc=clock_timestamp() WHERE Id=@disputeId
                        """,new{reason,refund,actor,disputeId=dispute.Id},tx,cancellationToken:ct));
                await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.CrewOrder SET State=@state WHERE OrderId=@Id",
                    new{order.Id,state=refund>0?"RefundPending":"Settled"},tx,cancellationToken:ct));
                await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"CrewSettle",actor,null,new{accepted,refund,disputeId=dispute?.Id},ct);
            }
            result=await ReadCrewSettlementAsync(db,tx,order.Id,ct);
            await tx.CommitAsync(ct);
        }
        await ProcessCrewRefundsAsync(db,gateway,ct,key);
        return result;
    }

    private static async Task<decimal> PostCrewPaymentAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,Guid key,
        long bookingId,Guid? disputeId,decimal paid,decimal earned,ShopSalesDeliveryRequestLine[] lines,Guid actor,CancellationToken ct)
    {
        var refund=paid-earned;
        if(lines.Length>0)
        {
            await ShopSales.PostStocklessItemsAsync(db,tx,id,key,lines,"用工工时验收",refund==0,actor,ct);
            var posted=await db.ExecuteScalarAsync<decimal>(new CommandDefinition("""
                SELECT coalesce(sum(Amount),0) FROM dbo.AccountsReceivable WHERE ShopOrderId=@id
                """,new{id},tx,cancellationToken:ct));
            if(posted!=earned) throw CrewConflict("工时的成交计价与入账金额不一致。");
        }
        if(refund==0) return 0;
        var refundKey=Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.CrewRefund(OrderId,BookingOrderId,DisputeId,RefundKey,Amount)
            VALUES(@id,@bookingId,@disputeId,@refundKey,@refund)
            """,new{id,bookingId,disputeId,refundKey,refund},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"CrewRefund",refundKey,"Approve",actor,null,new{key,disputeId,paid,earned,refund},ct);
        return refund;
    }

    private static async Task<CrewSettlement> ReadCrewSettlementAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,CancellationToken ct)
    {
        var refunds=(await db.QueryAsync<ServiceRefundPart>(new CommandDefinition("""
            SELECT o.ShopOrderKey AS OrderKey,r.RefundKey,r.Amount,r.AppliedAt
            FROM dbo.CrewRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId WHERE r.BookingOrderId=@id ORDER BY r.OrderId
            """,new{id},tx,cancellationToken:ct))).ToArray();
        var earned=await db.ExecuteScalarAsync<decimal>(new CommandDefinition("""
            SELECT coalesce(sum(a.Amount),0) FROM dbo.CrewOrder o JOIN dbo.AccountsReceivable a
            ON a.ShopOrderId=o.OrderId OR a.ShopOrderId=o.ExtraOrderId WHERE o.OrderId=@id
            """,new{id},tx,cancellationToken:ct));
        return new(earned,refunds.Sum(f=>f.Amount),refunds);
    }

    internal static async Task ProcessCrewRefundsAsync(NpgsqlConnection db,Uri gateway,CancellationToken ct,Guid? orderKey=null)
    {
        for(var i=0;i<(orderKey.HasValue?2:8);i++)
        {
            HostedRefundDispatch? refund;
            await using(var tx=await db.BeginTransactionAsync(ct))
            {
                await RequireCrewWritesAsync(db,tx,ct);
                refund=await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH next AS (SELECT r.OrderId,p.PaymentKey FROM dbo.CrewRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
                        JOIN dbo.ShopOrder b ON b.Id=r.BookingOrderId JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE r.AppliedAt IS NULL AND r.NextAttempt<=clock_timestamp() AND o.OrderStatus=2 AND o.PrepaidAmount>=r.Amount
                        AND (@orderKey::uuid IS NULL OR b.ShopOrderKey=@orderKey)
                        ORDER BY r.NextAttempt,r.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED)
                    UPDATE dbo.CrewRefund r SET NextAttempt=clock_timestamp()+interval '1 minute'
                    FROM next n WHERE r.OrderId=n.OrderId RETURNING r.RefundKey,n.PaymentKey,r.Amount
                    """,new{orderKey},tx,cancellationToken:ct));
                await tx.CommitAsync(ct);
            }
            if(refund is null) return;
            await SendHostedRefundAsync(gateway,refund,ct);
        }
    }

    private sealed record CrewSaleLine(Guid Worker,long ItemId);
}
