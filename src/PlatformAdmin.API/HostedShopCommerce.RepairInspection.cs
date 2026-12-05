using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record RepairInspectionOffer(string Title,string Scope,string Region,string Schedule,string Delivery,decimal Fee,long Revision);
internal sealed record RepairInspectionCheckout(Guid RequestId,string Address,decimal ExpectedTotal,long ExpectedRevision);

public sealed partial class HostedShopCommerce
{
    internal async Task<RepairInspectionOffer> ReadRepairInspectionAsync(Guid draftKey,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await ReadRepairInspectionAsync(db,null,draftKey,ct);
    }

    internal async Task<ShopListingGalleryRepository.GalleryAsset?> ReadRepairInspectionCoverAsync(Guid draftKey,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<ShopListingGalleryRepository.GalleryAsset>(new CommandDefinition("""
            SELECT a.MimeType,a.Content FROM dbo.ShopListingDraft d JOIN dbo.ShopListingGallery g ON g.ScopeKey=@scope
            JOIN dbo.ShopListingGalleryItem i ON i.ScopeKey=g.ScopeKey AND i.ImageKey=g.PrimaryImageKey
            JOIN dbo.ShopListingGalleryAsset a ON a.ImageKey=i.ImageKey
            WHERE d.DraftKey=@draftKey AND d.TemplateCode='S28'
            """,new{draftKey,scope=$"draft:{draftKey:D}"},cancellationToken:ct));
    }

    private static async Task<RepairInspectionOffer> ReadRepairInspectionAsync(
        NpgsqlConnection db,NpgsqlTransaction? tx,Guid draftKey,CancellationToken ct)
    {
        var draft=await db.QuerySingleOrDefaultAsync<InspectionDraft>(new CommandDefinition("""
            SELECT Title,FieldValues::text AS Fields,Revision
            FROM dbo.ShopListingDraft WHERE DraftKey=@draftKey AND TemplateCode='S28'
                AND EXISTS (SELECT 1 FROM dbo.ShopListingGallery WHERE ScopeKey=@scope AND PrimaryImageKey IS NOT NULL)
            FOR SHARE
            """,new{draftKey,scope=$"draft:{draftKey:D}"},tx,cancellationToken:ct)) ?? throw RepairMissing();
        var fields=JsonSerializer.Deserialize<Dictionary<string,string>>(draft.Fields)!;
        var template=ListingTemplateCatalog.Templates.Single(t=>t.Code=="S28");
        if(ListingTemplateCatalog.Missing(template,fields).Length!=0 ||
            !decimal.TryParse(fields["visit_fee"],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var fee) ||
            !RepairRate(fee))
            throw RepairState("上门检测草稿尚未完成。");
        return new(draft.Title,fields["scope"],fields["region"],fields["schedule"],fields["delivery"],fee,draft.Revision);
    }

    internal async Task<StoreOrder> CheckoutRepairInspectionAsync(Guid draftKey,Guid buyer,string subject,
        RepairInspectionCheckout input,CancellationToken ct)
    {
        var address=CleaningText(input.Address,300);
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{draftKey,input,address}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var offer=await ReadRepairInspectionAsync(db,tx,draftKey,ct);
            if(offer.Revision!=input.ExpectedRevision || offer.Fee!=input.ExpectedTotal)
                throw RepairState("检测服务或费用已变更，请重新核对商品详情。");
            var quoteId=Guid.NewGuid();
            var scope=$"{offer.Title}\n{offer.Scope}\n{offer.Region}\n{offer.Schedule}\n{offer.Delivery}";
            var quote=await db.QuerySingleAsync<RepairQuote>(new CommandDefinition($"""
                INSERT INTO dbo.RepairQuote(QuoteId,Buyer,Address,WorkScope,VisitFee,LaborRate,LaborMinutes,
                    PartName,PartPrice,PartCount,InspectionDraftKey)
                VALUES(@quoteId,@buyer,@address,@scope,@Fee,1,0,'另行报价',1,0,@draftKey)
                RETURNING {RepairQuoteColumns}
                """,new{quoteId,buyer,address,scope,offer.Fee,draftKey},tx,cancellationToken:ct));
            await BookRepairAsync(db,tx,quote,buyer,subject,input.RequestId,hash,ct);
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    private async Task BookRepairAsync(NpgsqlConnection db,NpgsqlTransaction tx,RepairQuote quote,Guid buyer,
        string subject,Guid requestId,byte[] hash,CancellationToken ct)
    {
        var id=await InsertStocklessOrderHeaderAsync(db,tx,requestId,subject,buyer,quote.Total,hash,ct);
        var keys=await db.QuerySingleAsync<RepairItemKeys>(new CommandDefinition("""
            INSERT INTO dbo.RepairOrder(OrderId,QuoteId) VALUES(@id,@QuoteId)
            RETURNING VisitItemKey,LaborItemKey,PartItemKey
            """,new{id,quote.QuoteId},tx,cancellationToken:ct));
        await InsertRepairItemAsync(db,tx,id,keys.VisitItemKey,quote.InspectionDraftKey.HasValue?"上门检测费":"上门费",1,quote.VisitFee,ct);
        if(quote.LaborMinutes>0)
            await InsertRepairItemAsync(db,tx,id,keys.LaborItemKey,"安装人工（分钟）",quote.LaborMinutes,quote.LaborRate,ct);
        if(quote.PartCount>0)
            await InsertRepairItemAsync(db,tx,id,keys.PartItemKey,quote.PartName,quote.PartCount,quote.PartPrice,ct);
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",requestId,"RepairCheckout",buyer,null,
            new{quote.QuoteId,quote.Total,quote.InspectionDraftKey},ct);
    }

    internal async Task<Guid> StartRepairWorkAsync(Guid orderId,Guid actor,CancellationToken ct,bool allowExtraWork=false)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockRepairAsync(db,tx,orderId,ct);
        if((!order.InspectionDraftKey.HasValue&&!allowExtraWork) || order.State!="Working" || order.Disputed ||
            !await RepairExtraPaidAsync(db,tx,order,ct))
            throw RepairState("维修和配件须经客户确认及付款后才能施工。");
        if(!order.RepairStarted)
        {
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.RepairOrder SET RepairStartedAt=clock_timestamp() WHERE OrderId=@Id",
                new{order.Id},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",orderId,"RepairWorkStart",actor,null,new{order.ChangeId},ct);
        }
        await tx.CommitAsync(ct);
        return orderId;
    }

    private static RepairChange BuildRepairChange(Guid id,int parts,string note,int minutes,decimal rate,string part,decimal price) =>
        new(id,parts,note,parts*price+minutes*rate,minutes,rate,part,price);

    private static async Task<RepairQuantities> ReadInspectionReviewSelectionAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        long orderId,Guid[] items,CancellationToken ct)
    {
        var row=await db.QuerySingleOrDefaultAsync<InspectionReviewItems>(new CommandDefinition("""
            SELECT b.VisitItemKey,b.LaborItemKey,b.PartItemKey,b.Report::text AS Report
            FROM dbo.RepairOrder b JOIN dbo.RepairQuote q ON q.QuoteId=b.QuoteId
            WHERE b.OrderId=@orderId AND q.InspectionDraftKey IS NOT NULL
            """,new{orderId},tx,cancellationToken:ct)) ?? throw RepairMissing();
        var reported=DeserializeRepairReport(row.Report)?.Quantities;
        var keep=items.ToHashSet();
        var visit=keep.Remove(row.VisitItemKey);
        var labor=keep.Remove(row.LaborItemKey);
        var parts=keep.Remove(row.PartItemKey);
        if(keep.Count>0 || visit && reported?.VisitDone!=true ||
            labor && reported?.ExtraLaborMinutes is not >0 || parts && reported?.ExtraPartsUsed is not >0)
            throw RepairState("缺少对应检测报告或维修履约凭据，不能计入结算。");
        return new(visit,0,0,parts?reported!.ExtraPartsUsed:0,labor?reported!.ExtraLaborMinutes:0);
    }

    private static async Task<OrderAfterSaleView?> ReadInspectionAfterSaleAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        Guid key,Guid actor,OrderAfterSaleRole role,CancellationToken ct)
    {
        var row=await db.QuerySingleOrDefaultAsync<InspectionWorkspaceOrder>(new CommandDefinition("""
            SELECT o.Id,o.OrderNumber,b.VisitItemKey,b.LaborItemKey,b.PartItemKey
            FROM dbo.ShopOrder o JOIN dbo.RepairOrder b ON b.OrderId=o.Id JOIN dbo.RepairQuote q ON q.QuoteId=b.QuoteId
            WHERE o.ShopOrderKey=@key AND q.InspectionDraftKey IS NOT NULL
            """,new{key},tx,cancellationToken:ct));
        if(row is null) return null;
        var order=await ReadRepairOrderAsync(db,tx,key,role==OrderAfterSaleRole.Buyer?actor:null,ct) ?? throw RepairMissing();
        var dispute=order.Dispute;
        if(role!=OrderAfterSaleRole.Buyer && dispute is null) throw RepairMissing();
        if(role==OrderAfterSaleRole.Reviewer)
            await RequireIndependentReviewerAsync(db,tx,await DisputeOrderAsync(db,tx,key,null,ct,lockRow:false),actor,ct);

        var received=order.Report?.Quantities;
        var accepted=order.Accepted;
        var reportId=order.Report?.ReportId;
        var lines=new List<AfterSaleLine>
        {
            new(row.VisitItemKey,"上门检测及报告",order.Quote.VisitFee,accepted?.VisitDone==true,received?.VisitDone==true,false,
                ProofKey:received?.VisitDone==true?reportId:null)
        };
        var addOnPaid=order.Extra?.Paid??0m;
        if(order.Change is { } change && addOnPaid>0)
        {
            if(change.LaborMinutes>0)
                lines.Add(new(row.LaborItemKey,$"维修人工 · {change.LaborMinutes} 分钟",change.LaborRate*change.LaborMinutes,
                    accepted?.ExtraLaborMinutes>0,received?.ExtraLaborMinutes>0,false,
                    ProofKey:received?.ExtraLaborMinutes>0?reportId:null,
                    Measurement:new(change.LaborMinutes,received?.ExtraLaborMinutes??0,"分钟")));
            if(change.PartCount>0)
                lines.Add(new(row.PartItemKey,$"{change.PartName} · {change.PartCount} 件",change.PartPrice*change.PartCount,
                    accepted?.ExtraPartsUsed>0,received?.ExtraPartsUsed>0,false,
                    ProofKey:received?.ExtraPartsUsed>0?reportId:null,
                    Measurement:new(change.PartCount,received?.ExtraPartsUsed??0,"件")));
        }
        var adjustment=dispute?.Decision is not null?await ReadRepairAdjustmentAsync(db,tx,row.Id,dispute.Id,ct):null;
        var receipts=adjustment?.Refunds.Select(refund=>new AfterSaleRefundReceipt(refund.RefundKey,refund.Amount,
            refund.AppliedAt,refund.OrderKey!=key)).ToArray()??[];
        DateTimeOffset? refundedAt=receipts.Length>0 && receipts.All(refund=>refund.AppliedAt.HasValue)
            ?receipts.Max(refund=>refund.AppliedAt):null;
        var supportedState=order.State is "Booked" or "Working" or "Reported";
        var canResolve=role==OrderAfterSaleRole.Reviewer && supportedState && dispute is {Decision:null} &&
            dispute.Evidence.Any(e=>e.Party=="buyer") && dispute.Evidence.Any(e=>e.Party=="merchant");
        return new(key,"S28",row.OrderNumber,order.Main.Paid+addOnPaid,
            dispute is null or {State:"closed"}?0m:order.Main.Prepaid+(order.Extra?.Prepaid??0m),
            dispute?.Id,dispute?.Reason,dispute?.Decision,dispute?.ApprovedRefund,adjustment?.RefundKey,refundedAt,
            dispute?.State=="closed",role==OrderAfterSaleRole.Buyer && dispute is null && order.Main.Paid>0 && supportedState,
            canResolve,role==OrderAfterSaleRole.Reviewer && dispute?.State=="awaiting-refund" && refundedAt.HasValue,false,
            dispute?.Evidence.Select(e=>new AfterSaleEvidence(e.Party,e.Statement,e.CreatedOnUtc,null)).ToArray()??[],[],lines.ToArray(),
            RefundReceipts:receipts,Inspection:new(order.Main.Paid,addOnPaid,received?.VisitDone==true,order.RepairStarted));
    }

    private static RepairReport? DeserializeRepairReport(string? report) =>
        report is null?null:JsonSerializer.Deserialize<RepairReport>(report);

    private sealed record InspectionReviewItems(Guid VisitItemKey,Guid LaborItemKey,Guid PartItemKey,string? Report);
    private sealed record InspectionWorkspaceOrder(long Id,string OrderNumber,Guid VisitItemKey,Guid LaborItemKey,Guid PartItemKey);
    private sealed record InspectionDraft(string Title,string Fields,long Revision);
}
