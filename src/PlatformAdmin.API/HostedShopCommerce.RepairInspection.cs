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

    internal async Task<Guid> StartRepairWorkAsync(Guid orderId,Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockRepairAsync(db,tx,orderId,ct);
        if(!order.InspectionDraftKey.HasValue || order.State!="Working" || order.Disputed ||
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

    private sealed record InspectionDraft(string Title,string Fields,long Revision);
}
