using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record RepairQuoteInput(Guid QuoteId,Guid Buyer,string Address,string WorkScope,decimal VisitFee,
    decimal LaborRate,int LaborMinutes,string PartName,decimal PartPrice,int PartCount);
internal sealed record RepairQuote(Guid QuoteId,string Address,string WorkScope,decimal VisitFee,decimal LaborRate,
    int LaborMinutes,string PartName,decimal PartPrice,int PartCount,decimal Total,Guid? InspectionDraftKey);
internal sealed record RepairChangeInput(int PartCount,string Note,int LaborMinutes=0,decimal LaborRate=0,string? PartName=null,decimal PartPrice=0);
internal sealed record RepairChange(Guid ChangeId,int PartCount,string Note,decimal Total,int LaborMinutes,decimal LaborRate,string PartName,decimal PartPrice);
internal sealed record RepairCheckout(Guid RequestId,decimal ExpectedTotal);
internal sealed record RepairChangeCheckout(Guid RequestId,Guid ChangeId,decimal ExpectedTotal,eShop.Chat.OrderWitnessReference? Witness=null);
internal sealed record RepairQuantities(bool VisitDone,int LaborMinutes,int PartsUsed,int ExtraPartsUsed,int ExtraLaborMinutes=0);
internal sealed record RepairReportInput(RepairQuantities Quantities,string Note);
internal sealed record RepairReport(Guid ReportId,RepairQuantities Quantities,string Note);
internal sealed record RepairResolution(RepairQuantities Accepted,string Reason);
internal sealed record RepairInspectionResolution(Guid[] Retain,string Reason);
internal sealed record RepairAdjustment(Guid RefundKey,decimal Amount,RepairQuantities Accepted,HostedShopCommerce.ServiceRefundPart[] Refunds);
internal sealed record RepairPaymentView(Guid OrderKey, decimal Paid, decimal Prepaid, decimal Refunded, Guid? RefundKey);
internal sealed record RepairOrderView(string State, RepairQuote Quote, RepairPaymentView Main, RepairChange? Change,
    RepairPaymentView? Extra, RepairReport? Report, RepairQuantities? Accepted, HostedDisputeView? Dispute,bool RepairStarted);

public sealed partial class HostedShopCommerce
{
    private const string RepairQuoteColumns="QuoteId,Address,WorkScope,VisitFee,LaborRate,LaborMinutes,PartName,PartPrice,PartCount,Total,InspectionDraftKey";

    internal async Task<RepairQuote> PublishRepairQuoteAsync(RepairQuoteInput input,Guid actor,CancellationToken ct)
    {
        var address=CleaningText(input.Address,300);
        var scope=CleaningText(input.WorkScope,500);
        var part=CleaningText(input.PartName,100);
        if(input.QuoteId==Guid.Empty || input.Buyer==Guid.Empty || input.Buyer==actor || input.LaborMinutes is <1 or >480
            || input.PartCount is <0 or >100 || !RepairRate(input.VisitFee) || !RepairRate(input.LaborRate) || !RepairRate(input.PartPrice))
            throw new ShopRegistrationException("请核对上门费、人工计量、配件数量和客户。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        var quote=await db.QuerySingleOrDefaultAsync<RepairQuote>(new CommandDefinition($"""
            INSERT INTO dbo.RepairQuote(QuoteId,Buyer,Address,WorkScope,VisitFee,LaborRate,LaborMinutes,PartName,PartPrice,PartCount)
            VALUES(@QuoteId,@Buyer,@address,@scope,@VisitFee,@LaborRate,@LaborMinutes,@part,@PartPrice,@PartCount)
            ON CONFLICT DO NOTHING RETURNING {RepairQuoteColumns}
            """,new{input.QuoteId,input.Buyer,address,scope,input.VisitFee,input.LaborRate,input.LaborMinutes,part,input.PartPrice,input.PartCount},
            tx,cancellationToken:ct)) ?? throw RepairState("报价编号已使用。");
        await ShopAuditWriter.WriteAsync(db,tx,"RepairQuote",quote.QuoteId,"Publish",actor,null,quote,ct);
        await tx.CommitAsync(ct);
        return quote;
    }

    internal async Task<RepairQuote?> ReadRepairQuoteAsync(Guid quoteId,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<RepairQuote>(new CommandDefinition($"""
            SELECT {RepairQuoteColumns} FROM dbo.RepairQuote WHERE QuoteId=@quoteId AND Buyer=@buyer
            """,new{quoteId,buyer},cancellationToken:ct));
    }

    internal async Task<Guid?> ReadRepairBuyerAsync(Guid key,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT o.GlobalPersonId FROM dbo.RepairOrder r JOIN dbo.ShopOrder o ON o.Id=r.OrderId WHERE o.ShopOrderKey=@key
            """,new{key},cancellationToken:ct));
    }

    internal async Task<RepairOrderView?> ReadRepairOrderAsync(Guid orderKey, Guid? buyer, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var result=await ReadRepairOrderAsync(db,tx,orderKey,buyer,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task<RepairOrderView?> ReadRepairOrderAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        Guid orderKey,Guid? buyer,CancellationToken ct)
    {
        var order = await db.QuerySingleOrDefaultAsync<RepairReadRow>(new CommandDefinition("""
            SELECT b.QuoteId, b.State, b.ChangeId, b.ChangeParts, b.ChangeNote, b.ChangeLaborMinutes, b.ChangeLaborRate,
                b.ChangePartName, b.ChangePartPrice, b.RepairStartedAt IS NOT NULL AS RepairStarted, b.Report::text AS Report,
                b.Accepted::text AS Accepted, o.ConfirmedPaidAmount AS Paid, o.PrepaidAmount AS Prepaid,
                o.RefundedAmount AS Refunded, original.RefundKey, x.ShopOrderKey AS ExtraKey,
                x.ConfirmedPaidAmount AS ExtraPaid, x.PrepaidAmount AS ExtraPrepaid,
                x.RefundedAmount AS ExtraRefunded, extra.RefundKey AS ExtraRefundKey
            FROM dbo.RepairOrder b JOIN dbo.ShopOrder o ON o.Id=b.OrderId
            LEFT JOIN dbo.ShopOrder x ON x.Id=b.ChangeOrderId
            LEFT JOIN dbo.RepairRefund original ON original.OrderId=o.Id
            LEFT JOIN dbo.RepairRefund extra ON extra.OrderId=x.Id
            WHERE o.ShopOrderKey=@orderKey AND (@buyer::uuid IS NULL OR o.GlobalPersonId=@buyer)
            """, new { orderKey, buyer }, tx, cancellationToken: ct));
        if (order is null) return null;

        var quote = await db.QuerySingleAsync<RepairQuote>(new CommandDefinition($"""
            SELECT {RepairQuoteColumns} FROM dbo.RepairQuote WHERE QuoteId=@QuoteId
            """, new { order.QuoteId }, tx, cancellationToken: ct));
        var change = order.ChangeId is { } id && order.ChangeParts is { } count
            ? BuildRepairChange(id,count,order.ChangeNote!,order.ChangeLaborMinutes,order.ChangeLaborRate,
                order.ChangePartName??quote.PartName,order.ChangePartPrice??quote.PartPrice) : null;
        var extra = order.ExtraKey is { } extraKey
            ? new RepairPaymentView(extraKey, order.ExtraPaid ?? 0, order.ExtraPrepaid ?? 0, order.ExtraRefunded ?? 0,
                order.ExtraRefundKey) : null;
        var dispute = await ReadDisputeViewAsync(db, tx, orderKey, buyer, ct);
        return new(order.State, quote, new(orderKey, order.Paid, order.Prepaid, order.Refunded, order.RefundKey),
            change, extra, order.Report is { } report ? JsonSerializer.Deserialize<RepairReport>(report) : null,
            order.Accepted is { } accepted ? JsonSerializer.Deserialize<RepairQuantities>(accepted) : null, dispute,order.RepairStarted);
    }

    private sealed record RepairReadRow(Guid QuoteId, string State, Guid? ChangeId, int? ChangeParts, string? ChangeNote,
        int ChangeLaborMinutes,decimal ChangeLaborRate,string? ChangePartName,decimal? ChangePartPrice,bool RepairStarted,
        string? Report, string? Accepted, decimal Paid, decimal Prepaid, decimal Refunded, Guid? RefundKey,
        Guid? ExtraKey, decimal? ExtraPaid, decimal? ExtraPrepaid, decimal? ExtraRefunded, Guid? ExtraRefundKey);

    internal async Task<StoreOrder> CheckoutRepairAsync(Guid quoteId,Guid buyer,string subject,RepairCheckout input,CancellationToken ct)
    {
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{quoteId,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var quote=await db.QuerySingleOrDefaultAsync<RepairQuote>(new CommandDefinition($"""
                SELECT {RepairQuoteColumns} FROM dbo.RepairQuote WHERE QuoteId=@quoteId AND Buyer=@buyer FOR UPDATE
                """,new{quoteId,buyer},tx,cancellationToken:ct)) ?? throw RepairMissing();
            if(quote.Total!=input.ExpectedTotal || await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.RepairOrder WHERE QuoteId=@quoteId)
                """,new{quoteId},tx,cancellationToken:ct))) throw RepairState("请核对成交报价及金额。");
            await BookRepairAsync(db,tx,quote,buyer,subject,input.RequestId,hash,ct);
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    internal async Task<Guid> StartRepairAsync(Guid orderId,Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockRepairAsync(db,tx,orderId,ct);
        if(order.State!="Booked" || order.Disputed) throw RepairState();
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.RepairOrder SET State='Working' WHERE OrderId=@Id",
            new{order.Id},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderId,"RepairVisitStart",actor,null,new{order.QuoteId},ct);
        await tx.CommitAsync(ct);
        return orderId;
    }

    internal async Task<RepairChange> ProposeRepairChangeAsync(Guid orderId,Guid actor,RepairChangeInput input,CancellationToken ct)
    {
        var note=CleaningText(input.Note,500);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockRepairAsync(db,tx,orderId,ct);
        if(order.State!="Working" || order.Disputed || order.ChangeId.HasValue) throw RepairState();
        var inspection=order.InspectionDraftKey.HasValue;
        if(input.PartCount is <0 or >100 || input.LaborMinutes is <0 or >480
            || (input.PartCount==0 && input.LaborMinutes==0)
            || (inspection && ((input.LaborMinutes>0 ? !RepairRate(input.LaborRate) : input.LaborRate!=0)
                || (input.PartCount>0 ? !RepairRate(input.PartPrice) : input.PartPrice!=0)))
            || (!inspection && (input.LaborMinutes!=0 || input.LaborRate!=0 || input.PartName is not null || input.PartPrice!=0)))
            throw new ShopRegistrationException("请核对加项人工、配件数量和分项价格。",400);
        var partName=inspection && input.PartCount>0 ? CleaningText(input.PartName??"",100) : order.PartName;
        var change=BuildRepairChange(Guid.NewGuid(),input.PartCount,note,input.LaborMinutes,input.LaborRate,
            partName,inspection?input.PartPrice:order.PartPrice);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.RepairOrder SET ChangeId=@ChangeId,ChangeParts=@PartCount,ChangeNote=@Note,
                ChangeLaborMinutes=@LaborMinutes,ChangeLaborRate=@LaborRate,ChangePartName=@PartName,ChangePartPrice=@PartPrice WHERE OrderId=@Id
            """,new{order.Id,change.ChangeId,change.PartCount,change.Note,change.LaborMinutes,change.LaborRate,change.PartName,change.PartPrice},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderId,"RepairChangeOffer",actor,null,change,ct);
        await tx.CommitAsync(ct);
        return change;
    }

    internal async Task<RepairChange?> ReadRepairChangeAsync(Guid orderId,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<RepairChange>(new CommandDefinition("""
            SELECT b.ChangeId,b.ChangeParts AS PartCount,b.ChangeNote AS Note,
                b.ChangeParts*coalesce(b.ChangePartPrice,q.PartPrice)+b.ChangeLaborMinutes*b.ChangeLaborRate AS Total,
                b.ChangeLaborMinutes AS LaborMinutes,b.ChangeLaborRate AS LaborRate,
                coalesce(b.ChangePartName,q.PartName) AS PartName,coalesce(b.ChangePartPrice,q.PartPrice) AS PartPrice
            FROM dbo.RepairOrder b JOIN dbo.ShopOrder o ON o.Id=b.OrderId JOIN dbo.RepairQuote q ON q.QuoteId=b.QuoteId
            WHERE o.ShopOrderKey=@orderId AND o.GlobalPersonId=@buyer AND b.ChangeId IS NOT NULL
            """,new{orderId,buyer},cancellationToken:ct));
    }

    internal async Task<StoreOrder> CheckoutRepairChangeAsync(Guid orderId,Guid buyer,string subject,RepairChangeCheckout input,CancellationToken ct,
        eShop.Chat.OrderWitnessProof? proof=null)
    {
        var hash=SHA256.HashData(input.Witness is null
            ?JsonSerializer.SerializeToUtf8Bytes(new{orderId,input=new{input.RequestId,input.ChangeId,input.ExpectedTotal}})
            :JsonSerializer.SerializeToUtf8Bytes(new{orderId,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var order=await LockRepairAsync(db,tx,orderId,ct);
            if(order.Buyer!=buyer) throw RepairMissing();
            if(order.State!="Working" || order.Disputed || order.ChangeOrderId.HasValue || order.ChangeId!=input.ChangeId
                || input.ExpectedTotal!=order.ChangeTotal) throw RepairState("请核对客户确认的配件和加项金额。");
            if(input.Witness is not null&&(proof is null||proof.Order.OrderId!=orderId||proof.Order.Version!=input.ChangeId
                ||proof.ContactId!=input.Witness.ContactId||proof.ExcerptId!=input.Witness.ExcerptId
                ||proof.ContractId!=input.Witness.ContractId))
                throw RepairState("本单加项缺少有效的双方见证。");
            var id=await InsertStocklessOrderHeaderAsync(db,tx,input.RequestId,subject,buyer,input.ExpectedTotal,hash,ct);
            if(order.ChangeLaborMinutes>0)
                await InsertRepairItemAsync(db,tx,id,order.LaborItemKey,"维修人工（分钟）",order.ChangeLaborMinutes,order.ChangeLaborRate,ct);
            if(order.ChangeParts>0)
                await InsertRepairItemAsync(db,tx,id,order.PartItemKey,order.ChangePartName,order.ChangeParts,order.ChangePartPrice,ct);
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.RepairOrder SET ChangeOrderId=@id WHERE OrderId=@baseId",
                new{id,baseId=order.Id},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",input.RequestId,"RepairChangeCheckout",buyer,null,
                new{orderId,input.ChangeId,input.ExpectedTotal,Witness=proof},ct);
        }
        var result=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return result!;
    }

    internal async Task<RepairReport> ReportRepairAsync(Guid orderId,Guid actor,RepairReportInput input,CancellationToken ct,
        bool requireWitnessedStart=false)
    {
        var note=CleaningText(input.Note,1000);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockRepairAsync(db,tx,orderId,ct);
        if(order.State!="Working" || order.Disputed) throw RepairState();
        if(order.ChangeOrderId is {} child)
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrder SET OrderStatus=4,UpdatedOnUtc=clock_timestamp(),RowVersion=RowVersion+1
                WHERE Id=@child AND OrderStatus=1 AND PaymentStatus=0
                """,new{child},tx,cancellationToken:ct));
        var paid=await RepairExtraPaidAsync(db,tx,order,ct);
        var canReportExtra=paid && (!order.InspectionDraftKey.HasValue&&!requireWitnessedStart || order.RepairStarted);
        var purchased=new RepairQuantities(true,order.LaborMinutes,order.PartCount,canReportExtra?order.ChangeParts:0,
            canReportExtra?order.ChangeLaborMinutes:0);
        RequireRepairQuantities(input.Quantities,purchased,order.InspectionDraftKey.HasValue);
        var report=new RepairReport(Guid.NewGuid(),input.Quantities,note);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.RepairOrder SET State='Reported',ReportId=@ReportId,Report=CAST(@json AS jsonb) WHERE OrderId=@Id
            """,new{order.Id,report.ReportId,json=JsonSerializer.Serialize(report)},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderId,"RepairReport",actor,null,report,ct);
        await tx.CommitAsync(ct);
        return report;
    }

    internal async Task<RepairReport?> ReadRepairReportAsync(Guid orderId,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        var json=await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT b.Report::text FROM dbo.RepairOrder b JOIN dbo.ShopOrder o ON o.Id=b.OrderId
            WHERE o.ShopOrderKey=@orderId AND o.GlobalPersonId=@buyer
            """,new{orderId,buyer},cancellationToken:ct));
        return json is null?null:JsonSerializer.Deserialize<RepairReport>(json);
    }

    internal async Task<RepairQuantities> AcceptRepairAsync(Guid orderId,Guid buyer,Guid reportId,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockRepairAsync(db,tx,orderId,ct);
        if(order.Buyer!=buyer) throw RepairMissing();
        var paid=await RepairExtraPaidAsync(db,tx,order,ct);
        var reported=RepairRecorded(order);
        if(order.State!="Reported" || order.Disputed || reported.ReportId!=reportId
            || reported.Quantities!=new RepairQuantities(true,order.LaborMinutes,order.PartCount,paid?order.ChangeParts:0,paid?order.ChangeLaborMinutes:0))
            throw RepairState("请核对各项履约量，存在差额时请提交争议。");
        await SettleRepairAsync(db,tx,order,orderId,reported.Quantities,paid,null,buyer,ct);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.RepairOrder SET State='Finished',Accepted=CAST(@accepted AS jsonb) WHERE OrderId=@Id
            """,new{order.Id,accepted=JsonSerializer.Serialize(reported.Quantities)},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderId,"RepairAccept",buyer,null,reported,ct);
        await tx.CommitAsync(ct);
        return reported.Quantities;
    }

    internal Task<RepairAdjustment> ResolveRepairAsync(Guid orderId,Guid reviewer,RepairResolution input,Uri gateway,CancellationToken ct) =>
        ResolveRepairCoreAsync(orderId,reviewer,input.Reason,input.Accepted,null,gateway,ct);

    internal Task<RepairAdjustment> ResolveRepairInspectionAsync(Guid orderId,Guid reviewer,RepairInspectionResolution input,Uri gateway,CancellationToken ct) =>
        ResolveRepairCoreAsync(orderId,reviewer,input.Reason,null,input.Retain??
            throw RepairState("请明确提交复核后可结算的明细。"),gateway,ct);

    private async Task<RepairAdjustment> ResolveRepairCoreAsync(Guid orderId,Guid reviewer,string statement,RepairQuantities? accepted,
        Guid[]? retainedInspectionItems,Uri gateway,CancellationToken ct)
    {
        var reason=DisputeText(statement);
        await using var db=await OpenAsync(ct);
        RepairAdjustment result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
            var target=await DisputeOrderAsync(db,tx,orderId,null,ct);
            await RequireIndependentReviewerAsync(db,tx,target,reviewer,ct);
            var dispute=await RequiredDisputeAsync(db,tx,orderId,null,ct);
            if(retainedInspectionItems is not null)
                accepted=await ReadInspectionReviewSelectionAsync(db,tx,target.Id,retainedInspectionItems,ct);
            var existing=await ReadRepairAdjustmentAsync(db,tx,target.Id,dispute.Id,ct);
            if(existing is not null)
            {
                if(existing.Accepted!=accepted || dispute.Decision!=reason) throw RepairState("差额处理已登记。");
                result=existing;
            }
            else
            {
                var order=await LockRepairAsync(db,tx,orderId,ct);
                var inspection=order.InspectionDraftKey.HasValue;
                var missingReport=inspection && order.Report is null && order.State is ("Booked" or "Working");
                if((order.State!="Reported" && !missingReport) || dispute.Decision is not null || !dispute.Evidence.Any(e=>e.Party=="buyer")
                    || !dispute.Evidence.Any(e=>e.Party=="merchant")) throw RepairState("请先核对履约和双方凭据。");
                var reported=missingReport?new RepairQuantities(false,0,0,0):RepairRecorded(order).Quantities;
                RequireRepairQuantities(accepted,reported,inspection);
                var paid=await RepairExtraPaidAsync(db,tx,order,ct);
                var refund=await SettleRepairAsync(db,tx,order,orderId,accepted!,paid,dispute.Id,reviewer,ct);
                if(refund<=0) throw RepairState("已确认的分项未产生差额。");
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.HostedOrderDispute SET Decision=@reason,ApprovedRefund=@refund,ReviewedBy=@reviewer,
                        ReviewedOnUtc=clock_timestamp() WHERE Id=@disputeId;
                    UPDATE dbo.RepairOrder SET State='RefundPending',Accepted=CAST(@accepted AS jsonb) WHERE OrderId=@orderId
                    """,new{reason,refund,reviewer,disputeId=dispute.Id,orderId=order.Id,accepted=JsonSerializer.Serialize(accepted)},
                    tx,cancellationToken:ct));
                result=(await ReadRepairAdjustmentAsync(db,tx,target.Id,dispute.Id,ct))!;
            }
            await tx.CommitAsync(ct);
        }
        await ProcessRepairRefundsAsync(db,gateway,ct,orderId);
        return result;
    }

    private static async Task<decimal> SettleRepairAsync(NpgsqlConnection db,NpgsqlTransaction tx,LockedRepair order,Guid key,
        RepairQuantities q,bool paid,Guid? disputeId,Guid actor,CancellationToken ct)
    {
        var earned=(q.VisitDone?order.VisitFee:0)+q.LaborMinutes*order.LaborRate+q.PartsUsed*order.PartPrice;
        var refund=await PostRepairPaymentAsync(db,tx,order.Id,key,order.Id,disputeId,order.Total-earned,
            [(order.VisitItemKey,q.VisitDone?1:0),(order.LaborItemKey,q.LaborMinutes),(order.PartItemKey,q.PartsUsed)],
            order.InspectionDraftKey.HasValue?"上门检测验收":"上门安装验收",actor,ct);
        if(paid)
            refund+=await PostRepairPaymentAsync(db,tx,order.ChangeOrderId!.Value,order.ChangeOrderKey!.Value,order.Id,disputeId,
                (order.ChangeParts-q.ExtraPartsUsed)*order.ChangePartPrice+(order.ChangeLaborMinutes-q.ExtraLaborMinutes)*order.ChangeLaborRate,
                [(order.PartItemKey,q.ExtraPartsUsed),(order.LaborItemKey,q.ExtraLaborMinutes)],
                order.InspectionDraftKey.HasValue?"维修加项验收":"上门安装验收",actor,ct);
        return refund;
    }

    private static async Task<decimal> PostRepairPaymentAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,Guid orderKey,
        long bookingId,Guid? disputeId,decimal refund,(Guid Key,int Quantity)[] accepted,string description,Guid actor,CancellationToken ct)
    {
        var items=(await db.QueryAsync<RepairSaleLine>(new CommandDefinition("""
            SELECT Id,ProductKey FROM dbo.ShopOrderItem WHERE ShopOrderId=@id AND NOT TrackInventorySnapshot
            """,new{id},tx,cancellationToken:ct))).ToDictionary(l=>l.ProductKey,l=>l.Id);
        var lines=accepted.Where(l=>l.Quantity>0).Select(l=>new ShopSalesDeliveryRequestLine(items[l.Key],l.Quantity)).ToArray();
        if(lines.Length>0) await ShopSales.PostStocklessItemsAsync(db,tx,id,orderKey,lines,description,refund==0,actor,ct);
        if(refund==0) return 0;
        if(disputeId is null) throw RepairState();
        var key=Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.RepairRefund(OrderId,BookingOrderId,DisputeId,RefundKey,Amount) VALUES(@id,@bookingId,@disputeId,@key,@refund)
            """,new{id,bookingId,disputeId,key,refund},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"RepairRefund",key,"Approve",actor,null,new{orderKey,disputeId,accepted,refund},ct);
        return refund;
    }

    private static async Task<RepairAdjustment?> ReadRepairAdjustmentAsync(NpgsqlConnection db,NpgsqlTransaction tx,long bookingId,Guid disputeId,CancellationToken ct)
    {
        var refunds=(await db.QueryAsync<ServiceRefundPart>(new CommandDefinition("""
            SELECT o.ShopOrderKey AS OrderKey,r.RefundKey,r.Amount,r.AppliedAt
            FROM dbo.RepairRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
            WHERE r.BookingOrderId=@bookingId AND r.DisputeId=@disputeId ORDER BY r.OrderId
            """,new{bookingId,disputeId},tx,cancellationToken:ct))).ToArray();
        if(refunds.Length==0) return null;
        var accepted=await db.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT Accepted::text FROM dbo.RepairOrder WHERE OrderId=@bookingId
            """,new{bookingId},tx,cancellationToken:ct));
        return new(refunds[0].RefundKey,refunds.Sum(f=>f.Amount),JsonSerializer.Deserialize<RepairQuantities>(accepted!)!,refunds);
    }

    internal static async Task ProcessRepairRefundsAsync(NpgsqlConnection db,Uri gateway,CancellationToken ct,Guid? orderKey=null)
    {
        for(var i=0;i<(orderKey.HasValue?2:8);i++)
        {
            HostedRefundDispatch? refund;
            await using(var tx=await db.BeginTransactionAsync(ct))
            {
                ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
                refund=await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH next AS (SELECT r.OrderId,p.PaymentKey FROM dbo.RepairRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
                        JOIN dbo.ShopOrder b ON b.Id=r.BookingOrderId JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE r.AppliedAt IS NULL AND r.NextAttempt<=clock_timestamp() AND o.OrderStatus=2 AND o.PrepaidAmount>=r.Amount
                        AND (@orderKey::uuid IS NULL OR b.ShopOrderKey=@orderKey)
                        ORDER BY r.NextAttempt,r.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED)
                    UPDATE dbo.RepairRefund r SET NextAttempt=clock_timestamp()+interval '1 minute'
                    FROM next n WHERE r.OrderId=n.OrderId RETURNING r.RefundKey,n.PaymentKey,r.Amount
                    """,new{orderKey},tx,cancellationToken:ct));
                await tx.CommitAsync(ct);
            }
            if(refund is null) return;
            await SendHostedRefundAsync(db, gateway,refund,ct);
        }
    }

    private static async Task<LockedRepair> LockRepairAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)
    {
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        var order=await DisputeOrderAsync(db,tx,key,null,ct);
        return await db.QuerySingleOrDefaultAsync<LockedRepair>(new CommandDefinition("""
            SELECT o.Id,o.GlobalPersonId AS Buyer,b.QuoteId,b.State,b.VisitItemKey,b.LaborItemKey,b.PartItemKey,
                q.VisitFee,q.LaborRate,q.LaborMinutes,q.PartName,q.PartPrice,q.PartCount,q.Total,b.ChangeId,
                coalesce(b.ChangeParts,0) AS ChangeParts,b.ChangeOrderId,x.ShopOrderKey AS ChangeOrderKey,b.Report::text AS Report,
                EXISTS(SELECT 1 FROM dbo.HostedOrderDispute d WHERE d.OrderId=o.Id) AS Disputed,q.InspectionDraftKey,
                b.ChangeLaborMinutes,b.ChangeLaborRate,coalesce(b.ChangePartName,q.PartName) AS ChangePartName,
                coalesce(b.ChangePartPrice,q.PartPrice) AS ChangePartPrice,b.RepairStartedAt IS NOT NULL AS RepairStarted
            FROM dbo.RepairOrder b JOIN dbo.RepairQuote q ON q.QuoteId=b.QuoteId JOIN dbo.ShopOrder o ON o.Id=b.OrderId
            LEFT JOIN dbo.ShopOrder x ON x.Id=b.ChangeOrderId WHERE o.Id=@Id AND o.OrderStatus=2 AND o.PaymentStatus=2
                AND o.ConfirmedPaidAmount=o.PayableAmount AND o.RefundedAmount=0
            """,new{order.Id},tx,cancellationToken:ct)) ?? throw RepairState();
    }

    private static async Task<bool> RepairExtraPaidAsync(NpgsqlConnection db,NpgsqlTransaction tx,LockedRepair order,CancellationToken ct) =>
        order.ChangeOrderId is {} child && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT PaymentStatus=2 AND OrderStatus=2 AND ConfirmedPaidAmount=@total AND RefundedAmount=0
            FROM dbo.ShopOrder WHERE Id=@child FOR UPDATE
            """,new{child,total=order.ChangeTotal},tx,cancellationToken:ct));

    private static Task InsertRepairItemAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,Guid key,string name,int count,decimal rate,CancellationToken ct) =>
        db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal,TrackInventorySnapshot,NetPaidAllocation)
            VALUES(@id,@key,@name,@rate,@count,@rate*@count,false,@rate*@count)
            """,new{id,key,name,count,rate},tx,cancellationToken:ct));

    private static void RequireRepairQuantities(RepairQuantities? value,RepairQuantities limit,bool independentInspection)
    {
        if(value is null || (value.VisitDone && !limit.VisitDone) || value.LaborMinutes<0 || value.LaborMinutes>limit.LaborMinutes
            || value.PartsUsed<0 || value.PartsUsed>limit.PartsUsed || value.ExtraPartsUsed<0 || value.ExtraPartsUsed>limit.ExtraPartsUsed
            || value.ExtraLaborMinutes<0 || value.ExtraLaborMinutes>limit.ExtraLaborMinutes
            || (!value.VisitDone && (value.LaborMinutes>0 || value.PartsUsed>0 ||
                !independentInspection && (value.ExtraPartsUsed>0 || value.ExtraLaborMinutes>0))))
            throw RepairState("履约数量超过已付款确认的明细，或与上门记录不一致。");
    }

    private static RepairReport RepairRecorded(LockedRepair order) => order.Report is {} json
        ? JsonSerializer.Deserialize<RepairReport>(json)! : throw RepairState("请先提交分项履约记录。");

    private static bool RepairRate(decimal value) => value is >0 and <=10000 && decimal.Round(value,2)==value;
    private static ShopRegistrationException RepairState(string message="上门安装订单当前状态不支持此操作。") => new(message,409);
    private static ShopRegistrationException RepairMissing() => new("找不到本人的上门安装报价或订单。",404);
    private sealed record RepairItemKeys(Guid VisitItemKey,Guid LaborItemKey,Guid PartItemKey);
    private sealed record RepairSaleLine(long Id,Guid ProductKey);
    private sealed record LockedRepair(long Id,Guid Buyer,Guid QuoteId,string State,Guid VisitItemKey,Guid LaborItemKey,Guid PartItemKey,
        decimal VisitFee,decimal LaborRate,int LaborMinutes,string PartName,decimal PartPrice,int PartCount,decimal Total,Guid? ChangeId,
        int ChangeParts,long? ChangeOrderId,Guid? ChangeOrderKey,string? Report,bool Disputed,Guid? InspectionDraftKey,
        int ChangeLaborMinutes,decimal ChangeLaborRate,string ChangePartName,decimal ChangePartPrice,bool RepairStarted)
    {
        public decimal ChangeTotal=>ChangeParts*ChangePartPrice+ChangeLaborMinutes*ChangeLaborRate;
    }
}
