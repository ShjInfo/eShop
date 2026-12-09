using Dapper;
using eShop.ShopDesign;

namespace eShop.Shop.API;
public sealed partial class ShopCatalogRepository
{
    public async Task<ShopDesignTarget> ReadDesignTargetAsync(string kind,int productId,CancellationToken ct)
    {
        await using var db=await OpenConnectionAsync(ct);
        return await db.QuerySingleOrDefaultAsync<ShopDesignTarget>(new CommandDefinition("SELECT Kind,ProductId,Revision,ImageId FROM dbo.ShopDesignActive WHERE Kind=@kind AND ProductId=@productId",new{kind,productId},cancellationToken:ct))??new(kind,productId,Guid.Empty,null);
    }
    public async Task<ShopDesignPublication[]> ReadDesignHistoryAsync(string kind,int productId,CancellationToken ct)
    {
        await using var db=await OpenConnectionAsync(ct);
        return (await db.QueryAsync<ShopDesignPublication>(new CommandDefinition("SELECT Id,Kind,ProductId,CreatedAt FROM dbo.ShopDesignPublication WHERE Kind=@kind AND ProductId=@productId ORDER BY CreatedAt DESC LIMIT 30",new{kind,productId},cancellationToken:ct))).ToArray();
    }
    public async Task<ShopDesignTarget> SetDesignAsync(Guid actor,string kind,int productId,ShopDesignPublish input,ShopDesignImage? image,CancellationToken ct)
    {
        if(!input.Confirmed||!ShopDesignKinds.Valid(kind)||productId<0||((kind is "product" or "promotion")!=(productId>0)))throw new ShopOperationException("请核对设计目标并确认使用。",400,"design_invalid");
        await using var db=await OpenConnectionAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        var owner=await db.ExecuteScalarAsync<Guid>(new CommandDefinition("SELECT OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1 AND IsActive FOR UPDATE",transaction:tx,cancellationToken:ct));
        if(owner!=actor)throw new ShopOperationException("仅当前店主可发布或恢复设计。",403,"design_forbidden");
        if(productId>0&&!await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.Product WHERE Id=@productId AND NOT Deleted FOR UPDATE)",new{productId},tx,cancellationToken:ct)))throw new ShopOperationException("本店商品不存在。",404,"design_product_missing");
        if(input.ImageId is not null){
            var store=await db.QuerySingleAsync<ShopSummary>(new CommandDefinition("SELECT ShopInstanceKey,GlobalShopId,OwnerGlobalPersonId,Name,PlatformBaseUrl,DefaultCurrencyCode FROM dbo.ShopInstance WHERE Id=1",transaction:tx,cancellationToken:ct));
            var product=productId>0?await ReadItemAsync(db,tx,productId,ct,true):null;
            var current=new ShopDesignSnapshot(store.Name,store.DefaultCurrencyCode,productId,product?.ProductKey??Guid.Empty,product?.Name,product?.Description,product?.Price,product?.Published,product?.Variants?.Offer is {} offer?System.Text.Json.JsonSerializer.Serialize(offer):null);
            if(input.Snapshot is null||input.Snapshot with{Published=current.Published}!=current)throw new ShopOperationException("设计依据已经变化，请重新生成后核对。",409,"design_facts_changed");
        }
        await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.ShopDesignActive(Kind,ProductId,Revision) VALUES(@kind,@productId,@empty) ON CONFLICT DO NOTHING",new{kind,productId,empty=Guid.Empty},tx,cancellationToken:ct));
        var before=await db.QuerySingleAsync<ShopDesignTarget>(new CommandDefinition("SELECT Kind,ProductId,Revision,ImageId FROM dbo.ShopDesignActive WHERE Kind=@kind AND ProductId=@productId FOR UPDATE",new{kind,productId},tx,cancellationToken:ct));
        if(before.ImageId==input.ImageId){await tx.CommitAsync(ct);return before;}
        if(before.Revision!=input.Revision)throw new ShopOperationException("图片已经变更，请重新预览后确认。",409,"design_conflict");
        if(input.ImageId.HasValue){
            if(image is not null){
                if(image.Bytes.Length is 0 or >4194304||image.MimeType!="image/png")throw new ShopOperationException("设计图片格式无效。",400,"design_image_invalid");
                await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.ShopDesignPublication(Id,Kind,ProductId,Image,MimeType,Snapshot) VALUES(@id,@kind,@productId,@bytes,@mime,@snapshot) ON CONFLICT DO NOTHING",new{id=input.ImageId,kind,productId,bytes=image.Bytes,mime=image.MimeType,snapshot=System.Text.Json.JsonSerializer.Serialize(input.Snapshot)},tx,cancellationToken:ct));
            }
            if(!await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.ShopDesignPublication WHERE Id=@id AND Kind=@kind AND ProductId=@productId)",new{id=input.ImageId,kind,productId},tx,cancellationToken:ct)))throw new ShopOperationException("历史图片不属于本目标。",403,"design_history_forbidden");
        }
        var result=new ShopDesignTarget(kind,productId,Guid.NewGuid(),input.ImageId);
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.ShopDesignActive SET Revision=@Revision,ImageId=@ImageId WHERE Kind=@Kind AND ProductId=@ProductId",result,tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopDesign",input.ImageId??Guid.Empty,"ConfirmDesign",actor,before,result,ct);
        await tx.CommitAsync(ct);return result;
    }
    public async Task<ShopDesignImage?> ReadActiveDesignImageAsync(string kind,int productId,CancellationToken ct,bool management=false)
    {
        await using var db=await OpenConnectionAsync(ct);
        var image=await db.QuerySingleOrDefaultAsync<StoredDesignImage>(new CommandDefinition("""
            SELECT p.Image Bytes,p.MimeType,p.Snapshot FROM dbo.ShopDesignActive a JOIN dbo.ShopDesignPublication p ON p.Id=a.ImageId
            WHERE a.Kind=@kind AND a.ProductId=@productId AND (@management OR
                (NOT EXISTS(SELECT 1 FROM dbo.ShopStorefront WHERE Id=1 AND Hidden) AND
                (@productId=0 OR EXISTS(SELECT 1 FROM dbo.Product WHERE Id=@productId AND Published AND NOT Deleted))))
            """,new{kind,productId,management},cancellationToken:ct));
        if(image is null)return null;
        var store=await db.QuerySingleAsync<ShopSummary>(new CommandDefinition("SELECT ShopInstanceKey,GlobalShopId,OwnerGlobalPersonId,Name,PlatformBaseUrl,DefaultCurrencyCode FROM dbo.ShopInstance WHERE Id=1",cancellationToken:ct));
        var product=productId>0?await ReadItemAsync(db,null,productId,ct,true):null;
        var current=new ShopDesignSnapshot(store.Name,store.DefaultCurrencyCode,productId,product?.ProductKey??Guid.Empty,product?.Name,product?.Description,product?.Price,product?.Published,product?.Variants?.Offer is {} offer?System.Text.Json.JsonSerializer.Serialize(offer):null);
        var original=System.Text.Json.JsonSerializer.Deserialize<ShopDesignSnapshot>(image.Snapshot);
        if(!management&&(original is null||original with{Published=current.Published}!=current||product?.Variants?.Offer is {} timed&&timed.EndsAt<=DateTimeOffset.UtcNow))return null;
        return new(image.Bytes,image.MimeType);
    }
    private sealed record StoredDesignImage(byte[] Bytes,string MimeType,string Snapshot);
    private async Task<ImageFile?> ReadDesignProductFileAsync(int id,CancellationToken ct)
    {
        var target=await ReadDesignTargetAsync("product",id,ct);
        if(target.ImageId is null||await ReadActiveDesignImageAsync("product",id,ct) is not {} image)return null;
        var path=GetStoragePath("shop-media",$"ai-design/{target.ImageId:N}.png");
        if(!File.Exists(path)){Directory.CreateDirectory(Path.GetDirectoryName(path)!);await File.WriteAllBytesAsync(path,image.Bytes,ct);}
        return new(path,image.MimeType);
    }
}
