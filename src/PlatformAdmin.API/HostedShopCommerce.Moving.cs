using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record MovingQuoteInput(Guid QuoteId,Guid Buyer,string Name,string PickupAddress,string DropoffAddress,
    int Pieces,int Flights,int Meters,decimal PieceRate,decimal FlightRate,decimal KilometerRate);
internal sealed record MovingQuoteView(Guid QuoteId,string Name,string PickupAddress,string DropoffAddress,
    int Pieces,int Flights,int Meters,decimal PieceRate,decimal FlightRate,decimal KilometerRate,decimal Amount)
{
    public string RefundTerms => "原报价按复核交付件数占比确认收入并四舍五入到分，差额退回原付款。已付现场加项按该加项的确认件数另算。";
}
internal sealed record MovingCheckout(Guid RequestId,decimal ExpectedTotal);
internal sealed record MovingChange(int ExtraPieces,string Reason);
internal sealed record MovingChangeCheckout(Guid RequestId,Guid ChangeKey,decimal ExpectedTotal);
internal sealed record MovingChangeView(Guid ChangeKey,int ExtraPieces,decimal Amount,string Reason);
internal sealed record MovingReportInput(int Pieces,int ExtraPieces,string Note);
internal sealed record MovingReport(Guid ReportKey,int Pieces,int ExtraPieces,string Note);
internal sealed record MovingResolution(int AcceptedPieces,int AcceptedExtra,string Reason);
internal sealed record MovingAdjustment(Guid RefundKey,decimal Amount,int AcceptedPieces,int AcceptedExtra,HostedShopCommerce.ServiceRefundPart[] Refunds);

public sealed partial class HostedShopCommerce
{
    private const string MovingQuoteColumns="""
        QuoteId,Name,PickupAddress,DropoffAddress,Pieces,Flights,Meters,PieceRate,FlightRate,KilometerRate,Amount
        """;

    internal async Task<MovingQuoteView> PublishMovingQuoteAsync(MovingQuoteInput input,Guid actor,CancellationToken ct)
    {
        var name=CleaningText(input.Name,150);
        var pickup=CleaningText(input.PickupAddress,300);
        var dropoff=CleaningText(input.DropoffAddress,300);
        if(input.QuoteId==Guid.Empty || input.Buyer==Guid.Empty || input.Buyer==actor || pickup==dropoff
            || input.Pieces is <1 or >100 || input.Flights is <0 or >30 || input.Meters is <1 or >50000
            || !MovingRate(input.PieceRate) || input.PieceRate==0 || !MovingRate(input.FlightRate) || !MovingRate(input.KilometerRate))
            throw new ShopRegistrationException("请核对客户、取送地点、件数、楼梯层数、公里数及费率。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        var quote=await db.QuerySingleOrDefaultAsync<MovingQuoteView>(new CommandDefinition($"""
            INSERT INTO dbo.MovingQuote(QuoteId,Buyer,Name,PickupAddress,DropoffAddress,Pieces,Flights,Meters,PieceRate,FlightRate,KilometerRate,CreatedBy)
            VALUES(@QuoteId,@Buyer,@name,@pickup,@dropoff,@Pieces,@Flights,@Meters,@PieceRate,@FlightRate,@KilometerRate,@actor)
            ON CONFLICT DO NOTHING RETURNING {MovingQuoteColumns}
            """,new{input.QuoteId,input.Buyer,name,pickup,dropoff,input.Pieces,input.Flights,input.Meters,input.PieceRate,input.FlightRate,input.KilometerRate,actor},
            tx,cancellationToken:ct)) ?? throw new ShopRegistrationException("报价编号已使用，请创建新报价。",409);
        await ShopAuditWriter.WriteAsync(db,tx,"MovingQuote",quote.QuoteId,"Publish",actor,null,
            new{input.Buyer,quote.Pieces,quote.Flights,quote.Meters,quote.Amount},ct);
        await tx.CommitAsync(ct);
        return quote;
    }

    internal async Task<MovingQuoteView?> ReadMovingQuoteAsync(Guid buyer,Guid quoteId,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<MovingQuoteView>(new CommandDefinition($"""
            SELECT {MovingQuoteColumns} FROM dbo.MovingQuote WHERE QuoteId=@quoteId AND Buyer=@buyer
            """,new{quoteId,buyer},cancellationToken:ct));
    }

    internal async Task<StoreOrder> CheckoutMovingAsync(string subject,Guid buyer,Guid quoteId,MovingCheckout input,CancellationToken ct)
    {
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{quoteId,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var quote=await db.QuerySingleOrDefaultAsync<MovingQuoteView>(new CommandDefinition($"""
                SELECT {MovingQuoteColumns} FROM dbo.MovingQuote WHERE QuoteId=@quoteId AND Buyer=@buyer FOR UPDATE
                """,new{quoteId,buyer},tx,cancellationToken:ct)) ?? throw new ShopRegistrationException("找不到本人的搬运报价。",404);
            if(quote.Amount!=input.ExpectedTotal || await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.MovingBooking WHERE QuoteId=@quoteId)
                """,new{quoteId},tx,cancellationToken:ct)))
                throw new ShopRegistrationException("请核对本次报价金额，已成交报价须查看原订单。",409);
            var id=await InsertStocklessServiceOrderAsync(db,tx,input.RequestId,subject,buyer,quoteId,quote.Name,quote.Amount,quote.Pieces,hash,ct,"MovingCheckout");
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.MovingBooking(OrderId,QuoteId) VALUES(@id,@quoteId)
                """,new{id,quoteId},tx,cancellationToken:ct));
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    internal async Task<Guid> StartMovingAsync(Guid orderKey,Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var booking=await LockMovingAsync(db,tx,orderKey,ct);
        if(booking.State!="Booked" || booking.Disputed) throw MovingState();
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderKey,"MovingStart",actor,null,new{booking.QuoteId},ct);
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.MovingBooking SET State='Working' WHERE OrderId=@Id",
            new{booking.Id},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return orderKey;
    }

    internal async Task<MovingChangeView> ProposeMovingChangeAsync(Guid orderKey,Guid actor,MovingChange input,CancellationToken ct)
    {
        var reason=CleaningText(input.Reason,500);
        if(input.ExtraPieces is <1 or >100) throw new ShopRegistrationException("请填写有效的新增搬运件数。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var booking=await LockMovingAsync(db,tx,orderKey,ct);
        if(booking.State!="Working" || booking.Disputed || booking.ChangeKey.HasValue) throw MovingState();
        var key=Guid.NewGuid();
        var amount=input.ExtraPieces*booking.RatePerPiece;
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.MovingBooking SET ChangeKey=@key,ExtraPieces=@ExtraPieces,ChangeReason=@reason WHERE OrderId=@Id
            """,new{booking.Id,key,input.ExtraPieces,reason},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderKey,"MovingChangeOffer",actor,null,new{key,input.ExtraPieces,amount,reason},ct);
        await tx.CommitAsync(ct);
        return new(key,input.ExtraPieces,amount,reason);
    }

    internal async Task<MovingChangeView?> ReadMovingChangeAsync(Guid orderKey,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<MovingChangeView>(new CommandDefinition("""
            SELECT b.ChangeKey,b.ExtraPieces,b.ExtraPieces*(q.PieceRate+q.Flights*q.FlightRate) AS Amount,b.ChangeReason AS Reason
            FROM dbo.MovingBooking b JOIN dbo.ShopOrder o ON o.Id=b.OrderId JOIN dbo.MovingQuote q ON q.QuoteId=b.QuoteId
            WHERE o.ShopOrderKey=@orderKey AND o.GlobalPersonId=@buyer AND b.ChangeKey IS NOT NULL
            """,new{orderKey,buyer},cancellationToken:ct));
    }

    internal async Task<MovingReport?> ReadMovingReportAsync(Guid orderKey,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<MovingReport>(new CommandDefinition("""
            SELECT b.ReportKey,b.ReportedPieces AS Pieces,b.ReportedExtra AS ExtraPieces,b.ReportNote AS Note
            FROM dbo.MovingBooking b JOIN dbo.ShopOrder o ON o.Id=b.OrderId
            WHERE o.ShopOrderKey=@orderKey AND o.GlobalPersonId=@buyer AND b.ReportKey IS NOT NULL
            """,new{orderKey,buyer},cancellationToken:ct));
    }

    internal async Task<StoreOrder> CheckoutMovingChangeAsync(string subject,Guid buyer,Guid orderKey,MovingChangeCheckout input,CancellationToken ct)
    {
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{orderKey,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var booking=await LockMovingAsync(db,tx,orderKey,ct);
            if(booking.Buyer!=buyer) throw new ShopRegistrationException("找不到本人的搬运订单。",404);
            var pieces=booking.ExtraPieces;
            if(booking.State!="Working" || booking.Disputed || booking.ChangeOrderId.HasValue || booking.ChangeKey is null
                || booking.ChangeKey!=input.ChangeKey || input.ExpectedTotal!=pieces*booking.RatePerPiece)
                throw new ShopRegistrationException("请核对客户确认的加项与成交金额。",409);
            var id=await InsertStocklessServiceOrderAsync(db,tx,input.RequestId,subject,buyer,booking.QuoteId,"现场新增搬运件数",
                input.ExpectedTotal,pieces,hash,ct,"MovingChangeCheckout");
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.MovingBooking SET ChangeOrderId=@id WHERE OrderId=@bookingId
                """,new{id,bookingId=booking.Id},tx,cancellationToken:ct));
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    internal async Task<MovingReport> ReportMovingAsync(Guid orderKey,Guid actor,MovingReportInput input,CancellationToken ct)
    {
        var note=CleaningText(input.Note,1000);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var booking=await LockMovingAsync(db,tx,orderKey,ct);
        if(booking.State!="Working" || input.Pieces<0 || input.Pieces>booking.Pieces) throw MovingState();
        if(booking.ChangeOrderId is {} addon)
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrder SET OrderStatus=4,UpdatedOnUtc=clock_timestamp(),RowVersion=RowVersion+1
                WHERE Id=@addon AND OrderStatus=1 AND PaymentStatus=0
                """,new{addon},tx,cancellationToken:ct));
        var extraPaid=await MovingExtraPaidAsync(db,tx,booking,ct);
        if(input.ExtraPieces<0 || input.ExtraPieces>(extraPaid?booking.ExtraPieces:0))
            throw new ShopRegistrationException("客户尚未确认并付清该现场加项。",409);
        var key=Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.MovingBooking SET State='Reported',ReportKey=@key,ReportedPieces=@Pieces,ReportedExtra=@ExtraPieces,ReportNote=@note
            WHERE OrderId=@Id
            """,new{booking.Id,key,input.Pieces,input.ExtraPieces,note},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderKey,"MovingReport",actor,null,new{key,input.Pieces,input.ExtraPieces,note},ct);
        await tx.CommitAsync(ct);
        return new(key,input.Pieces,input.ExtraPieces,note);
    }

    internal async Task<int> AcceptMovingAsync(Guid orderKey,Guid buyer,Guid reportKey,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var booking=await LockMovingAsync(db,tx,orderKey,ct);
        if(booking.Buyer!=buyer) throw new ShopRegistrationException("找不到本人的搬运订单。",404);
        var extraPaid=await MovingExtraPaidAsync(db,tx,booking,ct);
        if(booking.State!="Reported" || booking.Disputed || booking.ReportKey!=reportKey
            || booking.ReportedPieces!=booking.Pieces || booking.ReportedExtra!=(extraPaid?booking.ExtraPieces:0)) throw MovingState();
        await ShopSales.PostMovingAsync(db,tx,booking.Id,orderKey,booking.Pieces,true,buyer,ct);
        if(extraPaid)
            await ShopSales.PostMovingAsync(db,tx,booking.ChangeOrderId!.Value,booking.ChangeOrderKey!.Value,booking.ExtraPieces,true,buyer,ct);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.MovingBooking SET State='Finished',AcceptedPieces=@Pieces WHERE OrderId=@Id
            """,new{booking.Id,booking.Pieces},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderKey,"MovingAccept",buyer,null,new{reportKey,booking.Pieces},ct);
        await tx.CommitAsync(ct);
        return booking.Pieces;
    }

    private static async Task<LockedMoving> LockMovingAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid orderKey,CancellationToken ct)
    {
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        var order=await DisputeOrderAsync(db,tx,orderKey,null,ct);
        return await db.QuerySingleOrDefaultAsync<LockedMoving>(new CommandDefinition("""
            SELECT o.Id,o.GlobalPersonId AS Buyer,q.QuoteId,q.Pieces,q.PieceRate+q.Flights*q.FlightRate AS RatePerPiece,
                b.State,b.ChangeKey,coalesce(b.ExtraPieces,0) AS ExtraPieces,b.ChangeOrderId,x.ShopOrderKey AS ChangeOrderKey,
                b.ReportKey,b.ReportedPieces,b.ReportedExtra,
                EXISTS(SELECT 1 FROM dbo.HostedOrderDispute d WHERE d.OrderId=o.Id) AS Disputed
            FROM dbo.MovingBooking b JOIN dbo.MovingQuote q ON q.QuoteId=b.QuoteId JOIN dbo.ShopOrder o ON o.Id=b.OrderId
            LEFT JOIN dbo.ShopOrder x ON x.Id=b.ChangeOrderId WHERE o.Id=@Id AND o.OrderStatus=2 AND o.PaymentStatus=2
                AND o.ConfirmedPaidAmount=o.PayableAmount AND o.RefundedAmount=0
            """,new{order.Id},tx,cancellationToken:ct)) ?? throw MovingState();
    }

    private static async Task<bool> MovingExtraPaidAsync(NpgsqlConnection db,NpgsqlTransaction tx,LockedMoving booking,CancellationToken ct) =>
        booking.ChangeOrderId is {} id && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT PaymentStatus=2 AND OrderStatus=2 AND ConfirmedPaidAmount=@amount AND RefundedAmount=0
            FROM dbo.ShopOrder WHERE Id=@id FOR UPDATE
            """,new{id,amount=booking.ExtraPieces*booking.RatePerPiece},tx,cancellationToken:ct));

    internal async Task<MovingAdjustment> ResolveMovingAsync(Guid orderKey,Guid reviewer,MovingResolution input,Uri gateway,CancellationToken ct)
    {
        var reason=DisputeText(input.Reason);
        if(input.AcceptedPieces<0 || input.AcceptedExtra<0) throw new ShopRegistrationException("请填写实际交付的件数。",400);
        await using var db=await OpenAsync(ct);
        MovingAdjustment result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
            var order=await DisputeOrderAsync(db,tx,orderKey,null,ct);
            await RequireIndependentReviewerAsync(db,tx,order,reviewer,ct);
            var dispute=await RequiredDisputeAsync(db,tx,orderKey,null,ct);
            var existing=await ReadMovingAdjustmentAsync(db,tx,order.Id,dispute.Id,ct);
            if(existing is not null)
            {
                if(existing.AcceptedPieces!=input.AcceptedPieces || existing.AcceptedExtra!=input.AcceptedExtra || dispute.Decision!=reason)
                    throw new ShopRegistrationException("已记录不同的差额处理。",409);
                result=existing;
            }
            else
            {
                var booking=await LockMovingAsync(db,tx,orderKey,ct);
                var extraPaid=await MovingExtraPaidAsync(db,tx,booking,ct);
                if(booking.State!="Reported" || booking.ReportedPieces is not {} reported || input.AcceptedPieces>reported
                    || booking.ReportedExtra is not {} reportedExtra || input.AcceptedExtra>reportedExtra
                    || (input.AcceptedPieces==booking.Pieces && input.AcceptedExtra==(extraPaid?booking.ExtraPieces:0))
                    || dispute.Decision is not null || !dispute.Evidence.Any(e=>e.Party=="buyer") || !dispute.Evidence.Any(e=>e.Party=="merchant"))
                    throw new ShopRegistrationException("请核对原报价的交付件数、双方证据和已确认的现场加项。",409);
                var refund=await SettleMovingPaymentAsync(db,tx,booking.Id,orderKey,booking.Pieces,input.AcceptedPieces,
                    order.ConfirmedPaidAmount,booking.Id,dispute.Id,reviewer,ct);
                if(extraPaid)
                    refund+=await SettleMovingPaymentAsync(db,tx,booking.ChangeOrderId!.Value,booking.ChangeOrderKey!.Value,
                        booking.ExtraPieces,input.AcceptedExtra,booking.ExtraPieces*booking.RatePerPiece,booking.Id,dispute.Id,reviewer,ct);
                if(refund<=0) throw MovingState();
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.HostedOrderDispute SET Decision=@reason,ApprovedRefund=@refund,ReviewedBy=@reviewer,
                        ReviewedOnUtc=clock_timestamp() WHERE Id=@disputeId;
                    UPDATE dbo.MovingBooking SET State='RefundPending',AcceptedPieces=@AcceptedPieces,
                        AcceptedExtra=@AcceptedExtra WHERE OrderId=@Id
                    """,new{order.Id,disputeId=dispute.Id,refund,input.AcceptedPieces,input.AcceptedExtra,reason,reviewer},tx,cancellationToken:ct));
                result=(await ReadMovingAdjustmentAsync(db,tx,order.Id,dispute.Id,ct))!;
            }
            await tx.CommitAsync(ct);
        }
        await ProcessMovingRefundsAsync(db,gateway,ct,orderKey);
        return result;
    }

    private static async Task<decimal> SettleMovingPaymentAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,
        Guid orderKey,int purchased,int accepted,decimal paid,long bookingOrderId,Guid disputeId,Guid reviewer,CancellationToken ct)
    {
        var earned=decimal.Round(paid*accepted/purchased,2,MidpointRounding.AwayFromZero);
        var refund=paid-earned;
        if(accepted>0) await ShopSales.PostMovingAsync(db,tx,orderId,orderKey,accepted,refund==0,reviewer,ct);
        if(refund==0) return 0;
        var key=Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.MovingRefund(OrderId,BookingOrderId,DisputeId,RefundKey,Amount)
            VALUES(@orderId,@bookingOrderId,@disputeId,@key,@refund)
            """,new{orderId,bookingOrderId,disputeId,key,refund},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"MovingRefund",key,"Approve",reviewer,null,
            new{orderKey,disputeId,accepted,earned,refund},ct);
        return refund;
    }

    private static async Task<MovingAdjustment?> ReadMovingAdjustmentAsync(NpgsqlConnection db,NpgsqlTransaction tx,long bookingId,
        Guid disputeId,CancellationToken ct)
    {
        var refunds=(await db.QueryAsync<ServiceRefundPart>(new CommandDefinition("""
            SELECT o.ShopOrderKey AS OrderKey,r.RefundKey,r.Amount,r.AppliedAt
            FROM dbo.MovingRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
            WHERE r.BookingOrderId=@bookingId AND r.DisputeId=@disputeId ORDER BY r.OrderId
            """,new{bookingId,disputeId},tx,cancellationToken:ct))).ToArray();
        if(refunds.Length==0) return null;
        var accepted=await db.QuerySingleAsync<MovingAccepted>(new CommandDefinition("""
            SELECT AcceptedPieces,AcceptedExtra FROM dbo.MovingBooking WHERE OrderId=@bookingId
            """,new{bookingId},tx,cancellationToken:ct));
        return new(refunds[0].RefundKey,refunds.Sum(r=>r.Amount),accepted.AcceptedPieces,accepted.AcceptedExtra,refunds);
    }

    private sealed record MovingAccepted(int AcceptedPieces,int AcceptedExtra);

    internal static async Task ProcessMovingRefundsAsync(NpgsqlConnection db,Uri gateway,CancellationToken ct,Guid? orderKey=null)
    {
        for(var i=0;i<(orderKey.HasValue?2:8);i++)
        {
            HostedRefundDispatch? refund;
            await using(var tx=await db.BeginTransactionAsync(ct))
            {
                ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
                refund=await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH next AS (SELECT r.OrderId,p.PaymentKey FROM dbo.MovingRefund r
                        JOIN dbo.ShopOrder o ON o.Id=r.OrderId JOIN dbo.ShopOrder booking ON booking.Id=r.BookingOrderId
                        JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE r.AppliedAt IS NULL AND r.NextAttempt<=clock_timestamp() AND o.OrderStatus=2
                            AND o.PrepaidAmount>=r.Amount AND (@orderKey::uuid IS NULL OR booking.ShopOrderKey=@orderKey)
                        ORDER BY r.NextAttempt,r.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED)
                    UPDATE dbo.MovingRefund r SET NextAttempt=clock_timestamp()+interval '1 minute'
                    FROM next n WHERE r.OrderId=n.OrderId RETURNING r.RefundKey,n.PaymentKey,r.Amount
                    """,new{orderKey},tx,cancellationToken:ct));
                await tx.CommitAsync(ct);
            }
            if(refund is null) return;
            await SendHostedRefundAsync(db, gateway,refund,ct);
        }
    }

    private static bool MovingRate(decimal rate) => rate is >=0 and <=10000 && decimal.Round(rate,2)==rate;
    private static ShopRegistrationException MovingState() => new("搬运订单未付款、存在争议或当前状态不能办理此操作。",409);
    private sealed record LockedMoving(long Id,Guid Buyer,Guid QuoteId,int Pieces,decimal RatePerPiece,string State,Guid? ChangeKey,
        int ExtraPieces,long? ChangeOrderId,Guid? ChangeOrderKey,Guid? ReportKey,int? ReportedPieces,int? ReportedExtra,bool Disputed);
}
