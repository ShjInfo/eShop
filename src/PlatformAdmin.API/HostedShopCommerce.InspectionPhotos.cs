using System.Security.Cryptography;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;
using SkiaSharp;

namespace eShop.PlatformAdmin.API;

internal sealed record InspectionPhotoInput(Guid PhotoKey,string MediaType,byte[] Content);
internal sealed record InspectionPhotoReceipt(Guid PhotoKey,string Digest);

public sealed partial class HostedShopCommerce
{
    internal const int InspectionPhotoLimit=4*1024*1024;

    internal async Task<InspectionPhotoReceipt> SaveInspectionPhotoAsync(Guid key,Guid lineKey,Guid actor,InspectionPhotoInput input,
        DateTimeOffset now,WitnessStorageProtection protection,CancellationToken ct)
    {
        if(input.PhotoKey==Guid.Empty || input.Content is not {Length:>0 and <=InspectionPhotoLimit}
            || input.MediaType is not ("image/jpeg" or "image/png"))
            throw InvalidInspectionPhoto();
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var (order,line)=await LockSampleLineAsync(db,tx,key,lineKey,actor,seller:true,ct);
        if(order.Category!="S23" || line.Kind!="InspectionPoint") throw OccasionMissing();
        await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        if(now.UtcDateTime<line.StartsAt || now.UtcDateTime>order.DueAt || line.ProofKey.HasValue
            || await ReadSampleHandoffAsync(db,tx,line.OrderItemId,ct) is not {ConfirmedAt:not null,WorkKey:not null})
            throw OccasionConflict("须核对本点位、登记巡检作业，并在报告提交前上传照片。");

        if (!IsValidOccasionPhoto(input.MediaType, input.Content)) throw InvalidInspectionPhoto();
        var digest=Convert.ToHexStringLower(SHA256.HashData(input.Content));
        var cipher=protection.Protect("inspection-photo",key,input.PhotoKey,0,input.Content);
        var added=await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionInspectionPhoto(OrderItemId,PhotoKey,MediaType,ProtectedContent,Digest,AddedBy)
            VALUES(@OrderItemId,@PhotoKey,@MediaType,@cipher,@digest,@actor) ON CONFLICT DO NOTHING
            """,new{line.OrderItemId,input.PhotoKey,input.MediaType,cipher,digest,actor},tx,cancellationToken:ct));
        if(added==0 && !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.OccasionInspectionPhoto
                WHERE OrderItemId=@OrderItemId AND PhotoKey=@PhotoKey AND Digest=@digest AND AddedBy=@actor)
            """,new{line.OrderItemId,input.PhotoKey,digest,actor},tx,cancellationToken:ct)))
            throw OccasionConflict("本点位已上传照片，或照片编号已在其他点位使用。");
        if(added==1)
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"UploadInspectionPhoto",actor,null,
                new{lineKey,input.PhotoKey,digest},ct);
        await tx.CommitAsync(ct);
        return new(input.PhotoKey,digest);
    }

    internal async Task<OccasionFileDownload> ReadInspectionPhotoAsync(Guid key,Guid lineKey,Guid photoKey,Guid actor,
        WitnessStorageProtection protection,CancellationToken ct,bool review=false)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(review?System.Data.IsolationLevel.ReadCommitted:System.Data.IsolationLevel.RepeatableRead,ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        if(order.Category!="S23") throw OccasionMissing();
        var line=await RequiredOccasionLineAsync(db,tx,order.Id,lineKey,ct);
        if(review || actor!=line.CurrentWorker) await RequireOccasionReadAsync(db,tx,key,order.Buyer,actor,review,ct);
        else await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var file=await db.QuerySingleOrDefaultAsync<InspectionPhotoAsset>(new CommandDefinition("""
            SELECT MediaType,ProtectedContent FROM dbo.OccasionInspectionPhoto WHERE OrderItemId=@OrderItemId AND PhotoKey=@photoKey
            """,new{line.OrderItemId,photoKey},tx,cancellationToken:ct)) ?? throw OccasionMissing();
        var clear=protection.Unprotect("inspection-photo",key,photoKey,0,file.ProtectedContent);
        await tx.CommitAsync(ct);
        return new(file.MediaType,file.MediaType=="image/jpeg"?"inspection-point.jpg":"inspection-point.png",clear);
    }

    private static async Task RequireInspectionPhotoAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid quoteKey,long orderItemId,Guid? photoKey,CancellationToken ct)
    {
        var valid=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CASE WHEN @photoKey::uuid IS NULL THEN NOT InspectionPhotoRequired ELSE
                EXISTS(SELECT 1 FROM dbo.OccasionInspectionPhoto WHERE OrderItemId=@orderItemId AND PhotoKey=@photoKey)
                END FROM dbo.OccasionQuote WHERE QuoteKey=@quoteKey
            """,new{quoteKey,orderItemId,photoKey},tx,cancellationToken:ct));
        if(!valid) throw OccasionConflict("巡检报告须关联本单当前点位已上传的照片。");
    }

    private static Task<IEnumerable<AfterSalePhoto>> ReadInspectionReviewPhotosAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,CancellationToken ct) =>
        db.QueryAsync<AfterSalePhoto>(new CommandDefinition("""
            SELECT p.PhotoKey AS TransferKey,split_part(l.CurrentTerms,chr(10),1) || ' · 现场照片' AS Label,l.LineKey
            FROM dbo.OccasionOrderLine l JOIN dbo.OccasionInspectionPhoto p ON p.OrderItemId=l.OrderItemId
            WHERE l.OrderId=@orderId AND l.ProofKey IS NOT NULL ORDER BY l.StartsAt,l.LineKey
            """,new{orderId},tx,cancellationToken:ct));

    private static async Task RequireInspectionReviewAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,Guid[]? checkedPhotos,CancellationToken ct)
    {
        var saved=(await ReadInspectionReviewPhotosAsync(db,tx,orderId,ct)).Select(photo=>photo.TransferKey).ToHashSet();
        var confirmed=checkedPhotos ?? [];
        if (saved.Count!=confirmed.Length || !saved.SetEquals(confirmed))
            throw OccasionConflict("请核对本单点位照片和验收记录后再裁定。");
    }

    private static ShopRegistrationException InvalidInspectionPhoto()=>
        new("请上传不超过 4 MiB、像素尺寸有效的 JPEG 或 PNG 巡检照片。",400);

    private static bool IsValidOccasionPhoto(string? mediaType, byte[]? bytes)
    {
        if (bytes is not { Length: > 0 and <= InspectionPhotoLimit } || mediaType is not ("image/jpeg" or "image/png"))
            return false;
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > 16_000_000
            || codec.EncodedFormat != (mediaType == "image/jpeg" ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png))
            return false;
        using var bitmap = SKBitmap.Decode(bytes);
        return bitmap is not null;
    }

    private sealed record InspectionPhotoAsset(string MediaType,byte[] ProtectedContent);
}
