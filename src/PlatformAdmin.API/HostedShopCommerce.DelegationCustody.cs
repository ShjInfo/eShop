using System.Text;
using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record DelegationFileInput(Guid FileKey,string MediaType,byte[] Content,bool AuthorizeWorker=false);
internal sealed record OccasionFileDownload(string MediaType,string FileName,byte[] Content);

public sealed partial class HostedShopCommerce
{
    internal const int DelegationFileLimit=1024*1024;
    private sealed record DelegationFileRow(string Kind,string MediaType,byte[] ProtectedContent);

    internal async Task<Guid> SaveDelegationFileAsync(Guid key,Guid actor,DelegationFileInput input,bool receipt,
        DateTimeOffset now,WitnessStorageProtection protection,CancellationToken ct)
    {
        if(input.FileKey==Guid.Empty || input.Content is not {Length:>0 and <=DelegationFileLimit} ||
            input.MediaType is not ("application/pdf" or "text/plain"))
            throw new ShopRegistrationException("请提交不超过 1 MiB 的 PDF 或文本材料。",400);
        if(input.MediaType=="application/pdf" && !input.Content.AsSpan().StartsWith("%PDF-"u8))
            throw new ShopRegistrationException("文件内容与 PDF 类型不符。",400);
        if(input.MediaType=="text/plain")
        {
            try { _=new UTF8Encoding(false,true).GetCharCount(input.Content); }
            catch(DecoderFallbackException) { throw new ShopRegistrationException("文本文件须使用 UTF-8。",400); }
        }

        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,receipt?null:actor,ct);
        if(await DelegationDeadlineAsync(db,tx,order,ct) is not {} deadline) throw OccasionMissing();
        var line=(await ReadOccasionOrderLinesAsync(db,tx,order.Id,ct)).Single();
        if(receipt && line.CurrentWorker!=actor) throw OccasionMissing();
        if(now.UtcDateTime>deadline || now.UtcDateTime>order.DueAt || await EventDisputedAsync(db,tx,order.Id,ct))
            throw OccasionConflict("委托已超期或进入争议，不能补写交付材料。");
        if(receipt)
        {
            await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
            if(await ReadSampleHandoffAsync(db,tx,line.OrderItemId,ct) is not {WorkKey:not null})
                throw OccasionConflict("请先完成材料交接并登记递交作业。");
        }
        else if(!input.AuthorizeWorker) throw OccasionConflict("请明确授权本单承办人按约定范围和期限查看材料。");

        var kind=receipt?"receipt":"material";
        var cipher=protection.Protect("delegation-"+kind,key,input.FileKey,0,input.Content);
        var inserted=await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionDelegationFile(OrderId,Kind,FileKey,MediaType,ProtectedContent,AddedBy)
            VALUES(@Id,@kind,@FileKey,@MediaType,@cipher,@actor) ON CONFLICT DO NOTHING
            """,new{order.Id,kind,input.FileKey,input.MediaType,cipher,actor},tx,cancellationToken:ct));
        if(inserted!=1) throw OccasionConflict("本单已有同类文件或文件编号已使用。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,receipt?"SubmitDelegationReceipt":"AuthorizeDelegationMaterial",actor,null,
            new{input.FileKey,kind,authorizeWorker=!receipt,deadline},ct);
        await tx.CommitAsync(ct);
        return input.FileKey;
    }

    internal async Task<OccasionFileDownload> ReadDelegationFileAsync(Guid key,Guid actor,Guid fileKey,
        DateTimeOffset now,WitnessStorageProtection protection,CancellationToken ct,bool worker=false,bool review=false)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        if(await DelegationDeadlineAsync(db,tx,order,ct) is not {} deadline) throw OccasionMissing();
        var line=(await ReadOccasionOrderLinesAsync(db,tx,order.Id,ct)).Single();
        if(worker)
        {
            if(line.CurrentWorker!=actor || order.State!="Open" || now.UtcDateTime>deadline || now.UtcDateTime>order.DueAt
                || await EventDisputedAsync(db,tx,order.Id,ct) || await ReadSampleHandoffAsync(db,tx,line.OrderItemId,ct) is not {ConfirmedAt:not null})
                throw OccasionMissing();
            await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        }
        else await RequireOccasionReadAsync(db,tx,key,order.Buyer,actor,review,ct);

        var file=await db.QuerySingleOrDefaultAsync<DelegationFileRow>(new CommandDefinition("""
            SELECT Kind,MediaType,ProtectedContent FROM dbo.OccasionDelegationFile WHERE OrderId=@Id AND FileKey=@fileKey
            """,new{order.Id,fileKey},tx,cancellationToken:ct)) ?? throw OccasionMissing();
        if(review && file.Kind!="receipt") throw OccasionMissing();
        var clear=protection.Unprotect("delegation-"+file.Kind,key,fileKey,0,file.ProtectedContent);
        await tx.CommitAsync(ct);
        var extension=file.MediaType=="application/pdf"?".pdf":".txt";
        return new(file.MediaType,(file.Kind=="receipt"?"delegation-receipt":"delegation-material")+extension,clear);
    }

    private static Task<DateTime?> DelegationDeadlineAsync(NpgsqlConnection db,NpgsqlTransaction tx,OccasionOrderCore order,CancellationToken ct)=>
        order.Category!="S20"?Task.FromResult<DateTime?>(null):db.ExecuteScalarAsync<DateTime?>(new CommandDefinition("""
            SELECT AuthorizationUntil FROM dbo.OccasionQuote WHERE QuoteKey=@QuoteKey
            """,new{order.QuoteKey},tx,cancellationToken:ct));

    private static Task<bool> HasDelegationFileAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,string kind,Guid? fileKey,CancellationToken ct)=>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.OccasionDelegationFile WHERE OrderId=@orderId AND Kind=@kind
                AND (@fileKey::uuid IS NULL OR FileKey=@fileKey))
            """,new{orderId,kind,fileKey},tx,cancellationToken:ct));

    private static async Task<bool> HasDelegationSettlementReceiptAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        OccasionOrderCore order,CancellationToken ct)
    {
        var receipt = await db.QuerySingleOrDefaultAsync<DelegationSettlementReceipt>(new CommandDefinition("""
            SELECT l.ReceiptReference AS Reference,q.AuthorizationUntil IS NOT NULL AS RequiresFile
            FROM dbo.OccasionOrderLine l JOIN dbo.OccasionQuote q ON q.QuoteKey=@QuoteKey
            WHERE l.OrderId=@Id AND l.ProofKey IS NOT NULL
            """,new{order.Id,order.QuoteKey},tx,cancellationToken:ct));
        if (receipt is null || string.IsNullOrWhiteSpace(receipt.Reference)) return false;
        return !receipt.RequiresFile || Guid.TryParse(receipt.Reference,out var file)
            && await HasDelegationFileAsync(db,tx,order.Id,"receipt",file,ct);
    }

    private sealed record DelegationSettlementReceipt(string? Reference,bool RequiresFile);
}
