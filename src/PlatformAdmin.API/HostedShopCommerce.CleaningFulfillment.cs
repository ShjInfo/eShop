using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    internal async Task<CleaningView?> ReadCleaningAsync(Guid orderKey,Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<CleaningView>(new CommandDefinition("""
            SELECT o.ShopOrderKey AS OrderKey,b.State,f.StartsAt,b.StartedAt,b.FinishedAt,b.ReportKey,b.ReportedMinutes,b.AcceptedMinutes,
                b.ReportNote,b.ExtraKey,x.ShopOrderKey AS ExtraOrderKey,f.ExtraPrice,
                coalesce(x.PaymentStatus=2 AND x.ConfirmedPaidAmount=f.ExtraPrice AND x.RefundedAmount=0,false) AS ExtraPaid,f.WorkScope
            FROM dbo.CleaningBooking b JOIN dbo.CleaningOffer f ON f.OfferId=b.OfferId JOIN dbo.ShopOrder o ON o.Id=b.OrderId
            LEFT JOIN dbo.ShopOrder x ON x.Id=b.ExtraOrderId CROSS JOIN dbo.ShopInstance s
            WHERE o.ShopOrderKey=@orderKey AND s.Id=1 AND (o.GlobalPersonId=@actor OR s.OwnerGlobalPersonId=@actor
                OR (f.Worker=@actor AND EXISTS(SELECT 1 FROM dbo.ShopStaff WHERE GlobalPersonId=@actor AND IsActive)))
            """,new{orderKey,actor},cancellationToken:ct));
    }

    internal async Task<DateTimeOffset> StartCleaningAsync(Guid orderKey,Guid actor,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var booking=await LockCleaningAsync(db,tx,orderKey,ct);
        await RequireCleaningWorkerAsync(db,tx,booking,actor,ct);
        if(booking.State!="Booked" || booking.Disputed || now.UtcDateTime<booking.StartsAt
            || now.UtcDateTime>=booking.StartsAt.AddMinutes(CleaningPackageMinutes))
            throw CleaningState();
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CleaningBooking SET State='Working',StartedAt=@now WHERE OrderId=@Id
            """,new{booking.Id,now},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderKey,"CleaningStart",actor,null,new{now},ct);
        await tx.CommitAsync(ct);
        return now;
    }

    internal async Task<Guid> OfferCleaningExtraAsync(Guid orderKey,Guid actor,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var booking=await LockCleaningAsync(db,tx,orderKey,ct);
        await RequireCleaningWorkerAsync(db,tx,booking,actor,ct);
        if(booking.State!="Working" || booking.Disputed || now.UtcDateTime>=booking.StartsAt.AddMinutes(CleaningPackageMinutes))
            throw CleaningState();
        var key=booking.ExtraKey??Guid.NewGuid();
        if(booking.ExtraKey is null)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.CleaningBooking SET ExtraKey=@key,ExtraOfferedAt=@now WHERE OrderId=@Id
                """,new{booking.Id,key,now},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderKey,"CleaningExtraOffer",actor,null,
                new{key,booking.ExtraPrice,Minutes=CleaningExtraMinutes},ct);
        }
        await tx.CommitAsync(ct);
        return key;
    }

    internal async Task<CleaningReport> ReportCleaningAsync(Guid orderKey,Guid actor,CleaningReportInput input,DateTimeOffset now,CancellationToken ct)
    {
        var note=CleaningText(input.Note,1000);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var booking=await LockCleaningAsync(db,tx,orderKey,ct);
        await RequireCleaningWorkerAsync(db,tx,booking,actor,ct);
        if(booking.State!="Working" || booking.StartedAt is null) throw CleaningState();
        if(booking.ExtraOrderId is { } extra)
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrder SET OrderStatus=4,UpdatedOnUtc=clock_timestamp(),RowVersion=RowVersion+1
                WHERE Id=@extra AND OrderStatus=1 AND PaymentStatus=0
                """,new{extra},tx,cancellationToken:ct));
        var extraPaid=await CleaningExtraPaidAsync(db,tx,booking,ct);
        var end=booking.StartsAt.AddMinutes(CleaningPackageMinutes+(extraPaid?CleaningExtraMinutes:0));
        var minutes=(int)Math.Floor((now.UtcDateTime-booking.StartedAt.Value).TotalMinutes);
        if(minutes<1 || now.UtcDateTime>end)
            throw new ShopRegistrationException("只能登记已实际服务且处于已支付预约时段内的分钟数。",409);
        var key=Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CleaningBooking SET State='Reported',ReportKey=@key,ReportedMinutes=@minutes,FinishedAt=@now,
                ReportNote=@note WHERE OrderId=@Id
            """,new{booking.Id,key,minutes,now,note},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderKey,"CleaningReport",actor,null,new{key,minutes,now,note},ct);
        await tx.CommitAsync(ct);
        return new(key,minutes,now);
    }

    internal async Task<int> AcceptCleaningAsync(Guid orderKey,Guid buyer,Guid reportKey,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var booking=await LockCleaningAsync(db,tx,orderKey,ct);
        if(booking.Buyer!=buyer) throw new ShopRegistrationException("找不到本人的保洁订单。",404);
        var extraPaid=await CleaningExtraPaidAsync(db,tx,booking,ct);
        var required=CleaningPackageMinutes+(extraPaid?CleaningExtraMinutes:0);
        if(booking.State!="Reported" || booking.Disputed || booking.ReportKey!=reportKey || booking.ReportedMinutes!=required)
            throw new ShopRegistrationException("请核对实际服务记录。时长不足的订单须先处理差额。",409);
        await ShopSales.PostCleaningAsync(db,tx,booking.Id,orderKey,CleaningPackageMinutes,true,buyer,ct);
        if(extraPaid && booking.ExtraOrderId is {} extraOrderId && booking.ExtraOrderKey is {} extraOrderKey)
            await ShopSales.PostCleaningAsync(db,tx,extraOrderId,extraOrderKey,CleaningExtraMinutes,true,buyer,ct);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CleaningBooking SET State='Delivered',AcceptedMinutes=@required WHERE OrderId=@Id
            """,new{booking.Id,required},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderKey,"CleaningAccept",buyer,null,new{reportKey,required},ct);
        await tx.CommitAsync(ct);
        return required;
    }

    internal async Task<CleaningAdjustment> ResolveCleaningAsync(Guid orderKey,Guid reviewer,CleaningResolution input,
        Uri gateway,CancellationToken ct)
    {
        var reason=DisputeText(input.Reason);
        if(input.AcceptedMinutes<0 || input.AcceptedMinutes>=CleaningPackageMinutes+CleaningExtraMinutes)
            throw new ShopRegistrationException("复核确认的服务量须小于所购服务分钟数。",400);
        await using var db=await OpenAsync(ct);
        CleaningAdjustment result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
            var order=await DisputeOrderAsync(db,tx,orderKey,null,ct);
            await RequireIndependentReviewerAsync(db,tx,order,reviewer,ct);
            var dispute=await RequiredDisputeAsync(db,tx,orderKey,null,ct);
            var existing=await ReadCleaningAdjustmentAsync(db,tx,order.Id,dispute.Id,ct);
            if(existing is not null)
            {
                if(existing.AcceptedMinutes!=input.AcceptedMinutes || dispute.Decision!=reason)
                    throw new ShopRegistrationException("已记录不同的差额退款决定。",409);
                result=existing;
            }
            else
            {
                var booking=await LockCleaningAsync(db,tx,orderKey,ct);
                var extraPaid=await CleaningExtraPaidAsync(db,tx,booking,ct);
                var paidMinutes=CleaningPackageMinutes+(extraPaid?CleaningExtraMinutes:0);
                if(booking.State!="Reported" || booking.ReportedMinutes is not {} reported || input.AcceptedMinutes>reported
                    || input.AcceptedMinutes>=paidMinutes || dispute.Decision is not null
                    || !dispute.Evidence.Any(e=>e.Party=="buyer") || !dispute.Evidence.Any(e=>e.Party=="merchant"))
                    throw new ShopRegistrationException("须按已提交的服务记录、实付时长和双方证据办理差额。",409);
                var packageMinutes=Math.Min(input.AcceptedMinutes,CleaningPackageMinutes);
                await SettleCleaningPaymentAsync(db,tx,booking.Id,orderKey,CleaningPackageMinutes,packageMinutes,
                    order.ConfirmedPaidAmount,booking.Id,dispute.Id,reviewer,ct);
                if(extraPaid)
                    await SettleCleaningPaymentAsync(db,tx,booking.ExtraOrderId!.Value,booking.ExtraOrderKey!.Value,
                        CleaningExtraMinutes,input.AcceptedMinutes-packageMinutes,booking.ExtraPrice,booking.Id,dispute.Id,reviewer,ct);
                var total=await db.ExecuteScalarAsync<decimal>(new CommandDefinition("""
                    SELECT coalesce(sum(Amount),0) FROM dbo.CleaningRefund WHERE BookingOrderId=@Id AND DisputeId=@disputeId
                    """,new{order.Id,disputeId=dispute.Id},tx,cancellationToken:ct));
                if(total<=0) throw CleaningState();
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.HostedOrderDispute SET Decision=@reason,ApprovedRefund=@total,ReviewedBy=@reviewer,
                        ReviewedOnUtc=clock_timestamp() WHERE Id=@disputeId;
                    UPDATE dbo.CleaningBooking SET State='RefundPending',AcceptedMinutes=@AcceptedMinutes WHERE OrderId=@Id
                    """,new{order.Id,disputeId=dispute.Id,total,input.AcceptedMinutes,reason,reviewer},tx,cancellationToken:ct));
                result=(await ReadCleaningAdjustmentAsync(db,tx,order.Id,dispute.Id,ct))!;
            }
            await tx.CommitAsync(ct);
        }
        await ProcessCleaningRefundsAsync(db,gateway,ct,orderKey);
        return result;
    }

    private static async Task SettleCleaningPaymentAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,Guid orderKey,
        int purchased,int accepted,decimal paid,long bookingOrderId,Guid disputeId,Guid reviewer,CancellationToken ct)
    {
        var earned=decimal.Round(paid*accepted/purchased,2,MidpointRounding.AwayFromZero);
        var refund=paid-earned;
        if(accepted>0) await ShopSales.PostCleaningAsync(db,tx,orderId,orderKey,accepted,refund==0,reviewer,ct);
        if(refund==0) return;
        var key=Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.CleaningRefund(OrderId,BookingOrderId,DisputeId,RefundKey,Amount)
            VALUES(@orderId,@bookingOrderId,@disputeId,@key,@refund)
            """,new{orderId,bookingOrderId,disputeId,key,refund},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"CleaningRefund",key,"Approve",reviewer,null,
            new{orderKey,bookingOrderId,disputeId,accepted,earned,refund},ct);
    }

    private static async Task<CleaningAdjustment?> ReadCleaningAdjustmentAsync(NpgsqlConnection db,NpgsqlTransaction tx,long bookingId,
        Guid disputeId,CancellationToken ct)
    {
        var refunds=(await db.QueryAsync<ServiceRefundPart>(new CommandDefinition("""
            SELECT o.ShopOrderKey AS OrderKey,r.RefundKey,r.Amount,r.AppliedAt
            FROM dbo.CleaningRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
            WHERE r.BookingOrderId=@bookingId AND r.DisputeId=@disputeId ORDER BY r.OrderId
            """,new{bookingId,disputeId},tx,cancellationToken:ct))).ToArray();
        if(refunds.Length==0) return null;
        var accepted=await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT AcceptedMinutes FROM dbo.CleaningBooking WHERE OrderId=@bookingId
            """,new{bookingId},tx,cancellationToken:ct));
        return new(refunds[0].RefundKey,refunds.Sum(r=>r.Amount),accepted,refunds);
    }

    internal static async Task ProcessCleaningRefundsAsync(NpgsqlConnection db,Uri gateway,CancellationToken ct,Guid? orderKey=null)
    {
        for(var i=0;i<(orderKey.HasValue?2:8);i++)
        {
            HostedRefundDispatch? refund;
            await using(var tx=await db.BeginTransactionAsync(ct))
            {
                ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
                refund=await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH next AS (SELECT r.OrderId,p.PaymentKey FROM dbo.CleaningRefund r
                        JOIN dbo.ShopOrder o ON o.Id=r.OrderId JOIN dbo.ShopOrder booking ON booking.Id=r.BookingOrderId
                        JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE r.AppliedAt IS NULL AND r.NextAttempt<=clock_timestamp() AND o.OrderStatus=2
                            AND o.PrepaidAmount>=r.Amount AND (@orderKey::uuid IS NULL OR booking.ShopOrderKey=@orderKey)
                        ORDER BY r.NextAttempt,r.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED)
                    UPDATE dbo.CleaningRefund r SET NextAttempt=clock_timestamp()+interval '1 minute'
                    FROM next n WHERE r.OrderId=n.OrderId RETURNING r.RefundKey,n.PaymentKey,r.Amount
                    """,new{orderKey},tx,cancellationToken:ct));
                await tx.CommitAsync(ct);
            }
            if(refund is null) return;
            await SendHostedRefundAsync(db, gateway,refund,ct);
        }
    }

    private static async Task<LockedCleaning> LockCleaningAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid orderKey,CancellationToken ct)
    {
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        var order=await DisputeOrderAsync(db,tx,orderKey,null,ct);
        return await db.QuerySingleOrDefaultAsync<LockedCleaning>(new CommandDefinition("""
            SELECT o.Id,o.GlobalPersonId AS Buyer,s.OwnerGlobalPersonId AS Owner,b.OfferId,f.Worker,f.StartsAt,f.ExtraPrice,
                b.State,b.StartedAt,b.ReportKey,b.ReportedMinutes,b.ExtraKey,b.ExtraOrderId,x.ShopOrderKey AS ExtraOrderKey,
                EXISTS(SELECT 1 FROM dbo.HostedOrderDispute d WHERE d.OrderId=o.Id) AS Disputed
            FROM dbo.CleaningBooking b JOIN dbo.CleaningOffer f ON f.OfferId=b.OfferId JOIN dbo.ShopOrder o ON o.Id=b.OrderId
            LEFT JOIN dbo.ShopOrder x ON x.Id=b.ExtraOrderId CROSS JOIN dbo.ShopInstance s
            WHERE o.Id=@Id AND s.Id=1 AND o.OrderStatus=2 AND o.PaymentStatus=2 AND o.ConfirmedPaidAmount=o.PayableAmount
                AND o.RefundedAmount=0
            """,new{order.Id},tx,cancellationToken:ct)) ?? throw CleaningState();
    }

    private static async Task RequireCleaningWorkerAsync(NpgsqlConnection db,NpgsqlTransaction tx,LockedCleaning booking,Guid person,CancellationToken ct)
    {
        if(person!=booking.Worker || !await IsCourierStaffAsync(db,tx,person,booking.Owner,ct))
            throw new ShopRegistrationException("仅此档期的服务人员可记录履约。",403);
    }

    private static async Task<bool> CleaningExtraPaidAsync(NpgsqlConnection db,NpgsqlTransaction tx,LockedCleaning booking,CancellationToken ct) =>
        booking.ExtraOrderId is {} id && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT PaymentStatus=2 AND OrderStatus=2 AND ConfirmedPaidAmount=@ExtraPrice AND RefundedAmount=0
            FROM dbo.ShopOrder WHERE Id=@id FOR UPDATE
            """,new{id,booking.ExtraPrice},tx,cancellationToken:ct));

    private static ShopRegistrationException CleaningState() => new("保洁订单未付款或当前状态不能办理此操作。",409);
    internal sealed record ServiceRefundPart(Guid OrderKey,Guid RefundKey,decimal Amount,DateTime? AppliedAt);
    internal sealed record CleaningAdjustment(Guid RefundKey,decimal Amount,int AcceptedMinutes,ServiceRefundPart[] Refunds);
    private sealed record LockedCleaning(long Id,Guid Buyer,Guid? Owner,Guid OfferId,Guid Worker,DateTime StartsAt,decimal ExtraPrice,string State,
        DateTime? StartedAt,Guid? ReportKey,int? ReportedMinutes,Guid? ExtraKey,long? ExtraOrderId,Guid? ExtraOrderKey,bool Disputed);
}
