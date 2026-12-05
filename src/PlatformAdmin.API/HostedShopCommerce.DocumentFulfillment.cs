using System.Security.Cryptography;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record DocumentDelivery(Guid DeliveryKey,Guid LineKey,int Version,string Digest);
internal sealed record DocumentRevision(Guid DeliveryKey,string Note);
internal sealed record DocumentLineView(Guid LineKey,string Kind,string Terms,decimal Amount,int RevisionLimit,
    Guid? DeliveryKey,int? Version,string? Digest,bool RevisionRequested,Guid? AcceptedKey,DateTime? AcceptedAt,string? FinalDisposition,int Units,string Pricing);
internal sealed record DocumentOrderView(Guid OrderKey,Guid QuoteKey,string Category,string State,DateTime DueAt,bool Disputed,DocumentLineView[] Lines);
internal sealed record DocumentResolution(Guid[] Retain,string Reason);
internal sealed record DocumentSettlement(decimal EarnedAmount,decimal ApprovedRefund,Guid? RefundKey,DateTime? AppliedAt)
{
    public decimal RefundedAmount=>AppliedAt.HasValue?ApprovedRefund:0;
}

public sealed partial class HostedShopCommerce
{
    internal async Task<DocumentOrderView> ReadDocumentOrderAsync(Guid key,Guid actor,bool review,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var order=await ReadDocumentOrderCoreAsync(db,tx,key,ct);
        if(review)
        {
            await RequireIndependentReviewerAsync(db,tx,await DisputeOrderAsync(db,tx,key,null,ct),actor,ct);
            await RequiredDisputeAsync(db,tx,key,null,ct);
        }
        else
        {
            if(actor!=order.Buyer && actor!=order.Worker) throw DocumentMissing();
            if(actor==order.Worker) await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        }
        var result=new DocumentOrderView(key,order.QuoteKey,order.Category,order.State,order.DueAt,order.Disputed,
            await ReadDocumentLinesAsync(db,tx,order.Id,ct));
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<DocumentDelivery> DeliverDocumentAsync(Guid key,Guid lineKey,Guid worker,DocumentFileInput input,DateTimeOffset now,
        IDataProtectionProvider protection,CancellationToken ct)
    {
        var bytes=WrittenDocument(input);
        var digest=Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockDocumentOrderAsync(db,tx,key,ct);
        if(worker!=order.Worker) throw DocumentMissing();
        await RequireDocumentProviderAsync(db,tx,order.Category,worker,now.UtcDateTime,ct);
        if(order.Category=="S22" && order.Disputed)
            throw DocumentConflict("转写批次在争议期间暂停更新，请在争议记录中提交凭据。");
        if(now.UtcDateTime>=order.DueAt) throw DocumentConflict("成交截止时间已过，请进入争议处理。");
        var line=await RequiredDocumentLineAsync(db,tx,order.Id,lineKey,ct);
        if(line.AcceptedKey.HasValue || line.DeliveryKey.HasValue && !line.RevisionRequested)
            throw DocumentConflict("该成果已有书面版本。客户提出约定内的修改后才可交付新版。");
        var version=(line.Version??0)+1;
        if(version>line.RevisionLimit+1) throw DocumentConflict("修改次数超过成交约定。");
        var deliveryKey=Guid.NewGuid();
        var protector=await DocumentProtectionAsync(db,tx,protection,order.RequestKey,deliveryKey,ct);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.DocumentServiceDelivery(DeliveryKey,QuoteKey,LineKey,Version,ContentData,Digest,DeliveredBy)
            VALUES(@deliveryKey,@QuoteKey,@lineKey,@version,@payload,@digest,@worker);
            UPDATE dbo.DocumentServiceLineState SET CurrentKey=@deliveryKey,RevisionRequested=false
            WHERE OrderId=@Id AND LineKey=@lineKey
            """,new{order.Id,order.QuoteKey,lineKey,deliveryKey,version,digest,payload=protector.Protect(bytes),worker},
            tx,cancellationToken:ct));
        var result=new DocumentDelivery(deliveryKey,lineKey,version,digest);
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"DeliverDocument",worker,null,result,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<DocumentAsset> ReadDocumentDeliveryAsync(Guid key,Guid lineKey,Guid deliveryKey,Guid actor,
        IDataProtectionProvider protection,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await ReadDocumentOrderCoreAsync(db,tx,key,ct);
        if(actor!=order.Buyer && actor!=order.Worker) throw DocumentMissing();
        if(actor==order.Worker) await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var stored=await db.QuerySingleOrDefaultAsync<StoredDocumentDelivery>(new CommandDefinition("""
            SELECT ContentData,Digest FROM dbo.DocumentServiceDelivery
            WHERE QuoteKey=@QuoteKey AND LineKey=@lineKey AND DeliveryKey=@deliveryKey
            """,new{order.QuoteKey,lineKey,deliveryKey},tx,cancellationToken:ct))??throw DocumentMissing();
        var asset=await OpenDocumentAssetAsync(db,tx,protection,order.RequestKey,deliveryKey,stored.Digest,stored.ContentData,ct);
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ReadDocumentDelivery",actor,null,new{lineKey,deliveryKey},ct);
        await tx.CommitAsync(ct);
        return asset;
    }

    internal async Task<Guid> RequestDocumentRevisionAsync(Guid key,Guid lineKey,Guid buyer,DocumentRevision input,DateTimeOffset now,
        IDataProtectionProvider protection,CancellationToken ct)
    {
        var note=CleaningText(input.Note,1000);
        var bytes=WrittenDocument(new("text/plain",note));
        var digest=Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockDocumentOrderAsync(db,tx,key,ct);
        if(buyer!=order.Buyer) throw DocumentMissing();
        var line=await RequiredDocumentLineAsync(db,tx,order.Id,lineKey,ct);
        if(order.Disputed || now.UtcDateTime>=order.DueAt || line.AcceptedKey.HasValue || line.DeliveryKey!=input.DeliveryKey
            || line.Version is not {} version || version>line.RevisionLimit || line.RevisionRequested)
            throw DocumentConflict("请核对当前成果版本、约定修改次数及截止时间。另行加费须另订报价。");
        var revisionKey=Guid.NewGuid();
        var protector=await DocumentProtectionAsync(db,tx,protection,order.RequestKey,revisionKey,ct);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.DocumentServiceRevisionRequest(RevisionKey,LineKey,DeliveryKey,NoteData,Digest,RequestedBy)
            VALUES(@revisionKey,@lineKey,@DeliveryKey,@payload,@digest,@buyer);
            UPDATE dbo.DocumentServiceLineState SET RevisionRequested=true WHERE OrderId=@Id AND LineKey=@lineKey
            """,new{order.Id,lineKey,input.DeliveryKey,revisionKey,payload=protector.Protect(bytes),digest,buyer},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"RequestDocumentRevision",buyer,null,
            new{lineKey,input.DeliveryKey,revisionKey,digest},ct);
        await tx.CommitAsync(ct);
        return input.DeliveryKey;
    }

    internal async Task<DocumentAsset> ReadDocumentRevisionAsync(Guid key,Guid lineKey,Guid deliveryKey,Guid actor,
        IDataProtectionProvider protection,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await ReadDocumentOrderCoreAsync(db,tx,key,ct);
        if(actor!=order.Buyer && actor!=order.Worker) throw DocumentMissing();
        if(actor==order.Worker) await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var remark=await db.QuerySingleOrDefaultAsync<StoredRevision>(new CommandDefinition("""
            SELECT r.RevisionKey,r.NoteData,r.Digest FROM dbo.DocumentServiceRevisionRequest r
            JOIN dbo.DocumentServiceDelivery d ON d.DeliveryKey=r.DeliveryKey
            WHERE d.QuoteKey=@QuoteKey AND r.LineKey=@lineKey AND r.DeliveryKey=@deliveryKey
            """,new{order.QuoteKey,lineKey,deliveryKey},tx,cancellationToken:ct))??throw DocumentMissing();
        var result=await OpenDocumentAssetAsync(db,tx,protection,order.RequestKey,remark.RevisionKey,remark.Digest,remark.NoteData,ct);
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ReadDocumentRevision",actor,null,new{remark.RevisionKey},ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<Guid> AcceptDocumentAsync(Guid key,Guid lineKey,Guid deliveryKey,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockDocumentOrderAsync(db,tx,key,ct);
        if(buyer!=order.Buyer) throw DocumentMissing();
        var line=await RequiredDocumentLineAsync(db,tx,order.Id,lineKey,ct);
        if(order.Disputed || line.DeliveryKey!=deliveryKey || line.RevisionRequested)
            throw DocumentConflict("该明细没有可验收的对应书面版本，或争议处理中。");
        if(line.AcceptedKey is null)
        {
            var settleBatch=order.Category=="S22";
            if(settleBatch)
            {
                var item=await db.QuerySingleAsync<long>(new CommandDefinition("""
                    SELECT Id FROM dbo.ShopOrderItem WHERE ShopOrderId=@Id AND ProductKey=@lineKey
                    """,new{order.Id,lineKey},tx,cancellationToken:ct));
                await ShopSales.PostStocklessItemsAsync(db,tx,order.Id,key,[new(item,1)],
                    "录音转写批次验收",false,buyer,ct,confirmedLine:lineKey);
            }
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.DocumentServiceLineState SET AcceptedKey=@deliveryKey,AcceptedAt=clock_timestamp(),
                    FinalDisposition=CASE WHEN @settleBatch THEN 'Retained' ELSE FinalDisposition END
                WHERE OrderId=@Id AND LineKey=@lineKey
                """,new{order.Id,lineKey,deliveryKey,settleBatch},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"AcceptDocument",buyer,null,new{lineKey,deliveryKey,line.Digest},ct);
        }
        await tx.CommitAsync(ct);
        return deliveryKey;
    }

    private static async Task<DocumentOrder> LockDocumentOrderAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)
    {
        await RequireCrewWritesAsync(db,tx,ct);
        await DisputeOrderAsync(db,tx,key,null,ct);
        var order=await ReadDocumentOrderCoreAsync(db,tx,key,ct);
        if(!order.Paid || order.State!="InProgress") throw DocumentConflict("订单尚未付清或已结算。");
        return order;
    }

    private static async Task<DocumentOrder> ReadDocumentOrderCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)=>
        await FindDocumentOrderAsync(db,tx,key,ct)??throw DocumentMissing();

    private static async Task<DocumentOrder?> FindDocumentOrderAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<DocumentOrder>(new CommandDefinition("""
            SELECT o.Id,b.QuoteKey,q.RequestKey,r.Category,r.Buyer,r.Worker,b.State,q.DueAt,o.PayableAmount AS Amount,
                (o.OrderStatus=2 AND o.PaymentStatus=2 AND o.ConfirmedPaidAmount=o.PayableAmount AND o.RefundedAmount=0) AS Paid,
                EXISTS(SELECT 1 FROM dbo.HostedOrderDispute d WHERE d.OrderId=b.OrderId AND d.Decision IS NULL) AS Disputed
            FROM dbo.DocumentServiceOrder b JOIN dbo.ShopOrder o ON o.Id=b.OrderId
            JOIN dbo.DocumentServiceQuote q ON q.QuoteKey=b.QuoteKey JOIN dbo.DocumentServiceRequest r ON r.RequestKey=q.RequestKey
            WHERE o.ShopOrderKey=@key
            """,new{key},tx,cancellationToken:ct));

    private static async Task<DocumentLineView[]> ReadDocumentLinesAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,CancellationToken ct)=>
        (await db.QueryAsync<DocumentLineView>(new CommandDefinition("""
            SELECT l.LineKey,l.Kind,l.Terms,l.Amount,l.RevisionLimit,s.CurrentKey AS DeliveryKey,d.Version,d.Digest,
                s.RevisionRequested,s.AcceptedKey,s.AcceptedAt,s.FinalDisposition,l.Units,l.Pricing
            FROM dbo.DocumentServiceLineState s JOIN dbo.DocumentServiceQuoteLine l ON l.LineKey=s.LineKey
            LEFT JOIN dbo.DocumentServiceDelivery d ON d.DeliveryKey=s.CurrentKey
            WHERE s.OrderId=@id ORDER BY l.Kind
            """,new{id},tx,cancellationToken:ct))).ToArray();

    private static async Task<DocumentLineView> RequiredDocumentLineAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,Guid lineKey,
        CancellationToken ct)=>
        (await ReadDocumentLinesAsync(db,tx,id,ct)).SingleOrDefault(line=>line.LineKey==lineKey)??throw DocumentMissing();

    private sealed record DocumentOrder(long Id,Guid QuoteKey,Guid RequestKey,string Category,Guid Buyer,Guid Worker,string State,
        DateTime DueAt,decimal Amount,bool Paid,bool Disputed);
    private sealed record StoredDocumentDelivery(byte[] ContentData,string Digest);
    private sealed record StoredRevision(Guid RevisionKey,byte[] NoteData,string Digest);
}
