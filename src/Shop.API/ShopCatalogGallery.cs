using System.Security.Cryptography;
using Dapper;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Npgsql;
namespace eShop.Shop.API;

public sealed partial class ShopCatalogRepository
{
    public async Task<List<ProductGalleryImage>> GetGalleryAsync(int id,CancellationToken ct,bool includeUnpublished=true)
    {
        await using var connection=await OpenConnectionAsync(ct);
        var rows=(await connection.QueryAsync<ProductGalleryImage>(new CommandDefinition("""
            SELECT a.ImageKey,a.IsPrimary,a.DisplayOrder FROM dbo.ImageAsset a JOIN dbo.Product p ON p.ProductKey=a.OwnerKey
            WHERE p.Id=@id AND NOT p.Deleted AND (@includeUnpublished OR p.Published) AND a.OwnerType='Product'
            ORDER BY a.DisplayOrder,CASE a.Variant WHEN 'catalog' THEN 0 WHEN 'detail' THEN 1 ELSE 2 END,a.Id
            """,new{id,includeUnpublished},cancellationToken:ct))).AsList();
        if(rows.Count>0&&!rows.Any(x=>x.IsPrimary))rows[0]=rows[0] with{IsPrimary=true};
        return rows;
    }
    public async Task<ProductGalleryImage> UploadGalleryImageAsync(int id,Guid key,Stream content,CancellationToken ct)
    {
        if(key==Guid.Empty)throw new ArgumentException("图片编号无效。");
        byte[] bytes;
        try{bytes=await ReadWithLimitAsync(content,ct);}
        catch(InvalidDataException ex){throw new ArgumentException(ex.Message,ex);}
        if(bytes.Length>10*1024*1024)throw new ArgumentException("每张图片不能超过 10 MB。");
        var extension=DetectExtension(bytes)??throw new ArgumentException("图片格式不支持。");
        await using var connection=await OpenConnectionAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(ct);
        var product=await connection.QuerySingleOrDefaultAsync<ProductImageIdentity>(new CommandDefinition("SELECT ProductKey FROM dbo.Product WHERE Id=@id AND NOT Deleted FOR UPDATE",new{id},transaction,cancellationToken:ct))
            ??throw new KeyNotFoundException("商品不存在。");
        var existing=await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("SELECT CASE WHEN OwnerType='Product' THEN OwnerKey ELSE '00000000-0000-0000-0000-000000000000'::uuid END FROM dbo.ImageAsset WHERE ImageKey=@key",new{key},transaction,cancellationToken:ct));
        if(existing.HasValue&&existing!=product.ProductKey)throw new ArgumentException("图片不属于当前商品。");
        var count=await connection.ExecuteScalarAsync<long>(new CommandDefinition("SELECT count(*) FROM dbo.ImageAsset WHERE OwnerKey=@ProductKey AND OwnerType='Product'",product,transaction,cancellationToken:ct));
        // Allow a replacement batch to be staged while the old images await an atomic gallery commit.
        if(!existing.HasValue&&count>=40)throw new ArgumentException("暂存图片过多，请重新打开商品编辑后整理图片。");
        var hash=Convert.ToHexStringLower(SHA256.HashData(bytes));
        var objectKey=$"products/{product.ProductKey:N}/gallery-{key:N}-{hash[..24]}.{extension}";
        var path=GetStoragePath("shop-media",objectKey);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path,bytes,ct);
        var mime=extension switch{"jpg"=>"image/jpeg","png"=>"image/png","webp"=>"image/webp","gif"=>"image/gif",_=>"image/bmp"};
        var affected=await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ImageAsset AS existingImage(ImageKey,OwnerType,OwnerKey,StorageProvider,BucketName,ObjectKey,MimeType,Length,Variant,DisplayOrder,ContentHash)
            VALUES(@key,'Product',@ProductKey,'FileSystem','shop-media',@objectKey,@mime,@length,'gallery',@count,@hash)
            ON CONFLICT(ImageKey) DO UPDATE SET ObjectKey=EXCLUDED.ObjectKey,MimeType=EXCLUDED.MimeType,Length=EXCLUDED.Length,ContentHash=EXCLUDED.ContentHash
            WHERE existingImage.OwnerType='Product' AND existingImage.OwnerKey=@ProductKey;
            """,new{key,product.ProductKey,objectKey,mime,length=(long)bytes.Length,count,hash},transaction,cancellationToken:ct));
        if(affected==0)throw new ArgumentException("图片不属于当前商品。");
        if(await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT IsPrimary FROM dbo.ImageAsset WHERE ImageKey=@key",new{key},transaction,cancellationToken:ct)))
            await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.ShopDesignActive SET ImageId=NULL,Revision=@revision WHERE Kind='product' AND ProductId=@id",new{id,revision=Guid.NewGuid()},transaction,cancellationToken:ct));
        var row=await connection.QuerySingleAsync<ProductGalleryImage>(new CommandDefinition("SELECT ImageKey,IsPrimary,DisplayOrder FROM dbo.ImageAsset WHERE ImageKey=@key",new{key},transaction,cancellationToken:ct));
        await transaction.CommitAsync(ct);return row;
    }
    public async Task<bool> SetGalleryAsync(int id,ProductGallerySelection selection,CancellationToken ct)
    {
        var removed=selection.RemovedImageKeys??[];
        if(selection.ImageKeys is not {Length:<=20}||removed.Length>40||removed.Distinct().Count()!=removed.Length
            ||selection.ImageKeys.Distinct().Count()!=selection.ImageKeys.Length||selection.ImageKeys.Intersect(removed).Any()
            ||(selection.ImageKeys.Length==0?selection.PrimaryKey!=Guid.Empty:!selection.ImageKeys.Contains(selection.PrimaryKey)))
            throw new ArgumentException("请为商品选择一张主图，最多 20 张图片。");
        await using var connection=await OpenConnectionAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(ct);
        var product=await connection.QuerySingleOrDefaultAsync<ProductImageIdentity>(new CommandDefinition("SELECT ProductKey FROM dbo.Product WHERE Id=@id AND NOT Deleted FOR UPDATE",new{id},transaction,cancellationToken:ct));
        if(product is null)return false;
        var previousPrimary=await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("SELECT ImageKey FROM dbo.ImageAsset WHERE OwnerType='Product' AND OwnerKey=@ProductKey AND IsPrimary ORDER BY DisplayOrder LIMIT 1",product,transaction,cancellationToken:ct));
        var keys=(await connection.QueryAsync<Guid>(new CommandDefinition("SELECT ImageKey FROM dbo.ImageAsset WHERE OwnerType='Product' AND OwnerKey=@ProductKey",product,transaction,cancellationToken:ct))).ToHashSet();
        if(!keys.Except(removed).ToHashSet().SetEquals(selection.ImageKeys))throw new ArgumentException("商品图片已变化，请重新打开商品编辑后重试。");
        if(await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.ImageAsset WHERE ImageKey=ANY(@removed) AND (OwnerType<>'Product' OR OwnerKey<>@ProductKey))",new{removed,product.ProductKey},transaction,cancellationToken:ct)))
            throw new ArgumentException("待删除图片不属于当前商品。");
        await connection.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.ImageAsset WHERE OwnerType='Product' AND OwnerKey=@ProductKey AND ImageKey=ANY(@removed)",new{removed,product.ProductKey},transaction,cancellationToken:ct));
        await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.ImageAsset SET IsPrimary=false WHERE OwnerType='Product' AND OwnerKey=@ProductKey",product,transaction,cancellationToken:ct));
        for(var index=0;index<selection.ImageKeys.Length;index++)
            await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.ImageAsset SET IsPrimary=@primary,DisplayOrder=@index WHERE OwnerType='Product' AND OwnerKey=@ProductKey AND ImageKey=@key",
                new{primary=selection.ImageKeys[index]==selection.PrimaryKey,index,product.ProductKey,key=selection.ImageKeys[index]},transaction,cancellationToken:ct));
        if(previousPrimary!=selection.PrimaryKey)await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.ShopDesignActive SET ImageId=NULL,Revision=@revision WHERE Kind='product' AND ProductId=@id",new{id,revision=Guid.NewGuid()},transaction,cancellationToken:ct));
        await transaction.CommitAsync(ct);return true;
    }
    public async Task<ImageFile?> GetGalleryImageAsync(int id,Guid key,CancellationToken ct,bool includeUnpublished=true)
    {
        await using var connection=await OpenConnectionAsync(ct);
        var image=await connection.QuerySingleOrDefaultAsync<ImageLocation>(new CommandDefinition("""
            SELECT a.BucketName,a.ObjectKey,a.MimeType FROM dbo.ImageAsset a JOIN dbo.Product p ON p.ProductKey=a.OwnerKey
            WHERE p.Id=@id AND NOT p.Deleted AND (@includeUnpublished OR p.Published) AND a.OwnerType='Product' AND a.ImageKey=@key
            """,new{id,key,includeUnpublished},cancellationToken:ct));
        if(image is null)return null;
        var path=GetStoragePath(image.BucketName,image.ObjectKey);return File.Exists(path)?new(path,image.MimeType):null;
    }
}
public static class ShopCatalogGalleryEndpoints
{
    private static async Task<IResult> Authorized(HttpContext context,ShopCatalogRepository repository,IAuthorizationService auth,CancellationToken ct,Func<Task<IResult>> action)
    {
        if(!(await auth.AuthorizeAsync(context.User,await repository.GetOwnershipAsync(ct),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
        return await ShopCatalogMetadataEndpoints.ExecuteAsync(action);
    }
    public static void MapShopCatalogGallery(this WebApplication app)
    {
        app.MapDirectStorefront();
        app.MapGet("/api/catalog/items/{id:int}/images",async(int id,HttpContext c,ShopCatalogRepository r,IAuthorizationService a,CancellationToken ct)=>
            await Authorized(c,r,a,ct,async()=>Results.Ok(await r.GetGalleryAsync(id,ct)))).RequireAuthorization();
        app.MapPut("/api/catalog/items/{id:int}/images/{key:guid}",async(int id,Guid key,HttpContext c,ShopCatalogRepository r,IAuthorizationService a,CancellationToken ct)=>
            await Authorized(c,r,a,ct,async()=>Results.Ok(await r.UploadGalleryImageAsync(id,key,c.Request.Body,ct)))).RequireAuthorization();
        app.MapPut("/api/catalog/items/{id:int}/images",async(int id,ProductGallerySelection request,HttpContext c,ShopCatalogRepository r,IAuthorizationService a,CancellationToken ct)=>
            await Authorized(c,r,a,ct,async()=>await r.SetGalleryAsync(id,request,ct)?Results.Ok(true):Results.NotFound())).RequireAuthorization();
        app.MapGet("/api/catalog/items/{id:int}/images/{key:guid}",async(int id,Guid key,HttpContext c,ShopCatalogRepository r,IAuthorizationService a,CancellationToken ct)=>
            await Authorized(c,r,a,ct,async()=>await r.GetGalleryImageAsync(id,key,ct) is {} image?Results.File(image.Path,image.MimeType):Results.NotFound())).RequireAuthorization();
    }
}
