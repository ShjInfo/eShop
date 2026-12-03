using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class HostedListingGalleryEndpoints
{
    public static void MapListingGalleryRoutes(this RouteGroupBuilder templates)
    {
        var routes=templates.MapGroup("/galleries/{kind}/{id}");
        routes.MapGet("",async(string kind,string id,HttpContext context,CancellationToken ct)=>
            Results.Ok(await Repo(context).ReadAsync(kind,id,ct)));
        routes.MapGet("/{key:guid}",async(string kind,string id,Guid key,HttpContext context,CancellationToken ct)=>
        {
            var image=await Repo(context).ReadImageAsync(kind,id,key,ct);
            return image is null?Results.NotFound():Results.Bytes(image.Content,image.MimeType);
        });
        routes.MapPut("/{key:guid}",async(string kind,string id,Guid key,long revision,HttpContext context,CancellationToken ct)=>
        {
            var actor=Actor(context);
            if(actor==Guid.Empty)return Results.Forbid();
            byte[] content;
            try{content=await ShopCatalogRepository.ReadWithLimitAsync(context.Request.Body,ct,ListingGallery.ImageByteLimit);}
            catch(InvalidDataException){return Results.BadRequest("每张图片最多 10 MB。");}
            return Results.Ok(await Repo(context).UploadAsync(kind,id,key,revision,actor,content,ct));
        }).WithMetadata(new RequestSizeLimitAttribute(ListingGallery.ImageByteLimit));
        routes.MapPut("",async(string kind,string id,SaveListingGallery input,HttpContext context,CancellationToken ct)=>
        {
            var actor=Actor(context);
            return actor==Guid.Empty?Results.Forbid():Results.Ok(await Repo(context).SaveAsync(kind,id,actor,input,ct));
        });
    }

    private static ShopListingGalleryRepository Repo(HttpContext context)=>
        new(((ShopCatalogRepository)context.Items[typeof(ShopCatalogRepository)]!).ConnectionString);

    private static Guid Actor(HttpContext context)=>
        Guid.TryParse(context.User.FindFirst("global_person_id")?.Value,out var key)?key:Guid.Empty;
}

internal sealed class ShopListingGalleryRepository(string connectionString)
{
    public async Task<ListingGallery> ReadAsync(string kind,string id,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        var scope=await ResolveAsync(db,null,kind,id,ct);
        return await ReadAsync(db,null,scope,ct);
    }

    public async Task<GalleryAsset?> ReadImageAsync(string kind,string id,Guid key,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        var scope=await ResolveAsync(db,null,kind,id,ct);
        return await db.QuerySingleOrDefaultAsync<GalleryAsset>(new CommandDefinition("""
            SELECT a.MimeType,a.Content FROM dbo.ShopListingGalleryItem i
            JOIN dbo.ShopListingGalleryAsset a ON a.ImageKey=i.ImageKey
            WHERE i.ScopeKey=@scope AND i.ImageKey=@key
            """,new{scope,key},cancellationToken:ct));
    }

    public async Task<ListingGallery> UploadAsync(string kind,string id,Guid key,long revision,Guid actor,byte[] content,CancellationToken ct)
    {
        if(key==Guid.Empty||content.Length==0||content.Length>ListingGallery.ImageByteLimit)
            throw Invalid("请选择不超过 10 MB 的有效图片。");
        var mime=ShopCatalogRepository.DetectExtension(content) switch
        {
            "jpg"=>"image/jpeg","png"=>"image/png","webp"=>"image/webp","gif"=>"image/gif","bmp"=>"image/bmp",
            _=>throw Invalid("支持 JPG、PNG、WebP、GIF 和 BMP 图片。")
        };
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        await LockAsync(db,tx,ct);
        var scope=await ResolveAsync(db,tx,kind,id,ct);
        var current=await ReadAsync(db,tx,scope,ct);
        if(current.Images.Any(i=>i.ImageKey==key))
        {
            var identical=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT Content=@content FROM dbo.ShopListingGalleryAsset WHERE ImageKey=@key
                """,new{key,content},tx,cancellationToken:ct));
            if(!identical)throw Conflict();
            await tx.CommitAsync(ct);
            return current;
        }
        CheckRevision(current,revision);
        if(current.Images.Length>=ListingGallery.ImageLimit)throw Invalid("每个图集最多 20 张图片。");
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.ShopListingGalleryAsset WHERE ImageKey=@key)
            """,new{key},tx,cancellationToken:ct)))throw Conflict();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopListingGalleryAsset(ImageKey,MimeType,Content) VALUES(@key,@mime,@content);
            INSERT INTO dbo.ShopListingGallery(ScopeKey,Revision,PrimaryImageKey) VALUES(@scope,1,@key)
            ON CONFLICT(ScopeKey) DO UPDATE SET Revision=ShopListingGallery.Revision+1,
                PrimaryImageKey=coalesce(ShopListingGallery.PrimaryImageKey,EXCLUDED.PrimaryImageKey);
            INSERT INTO dbo.ShopListingGalleryItem(ScopeKey,ImageKey,DisplayOrder) VALUES(@scope,@key,@position);
            """,new{scope,key,mime,content,position=current.Images.Length},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopListingGallery",key,"UploadImage",actor,null,new{scope},ct);
        var saved=await ReadAsync(db,tx,scope,ct);
        await tx.CommitAsync(ct);
        return saved;
    }

    public async Task<ListingGallery> SaveAsync(string kind,string id,Guid actor,SaveListingGallery input,CancellationToken ct)
    {
        if(input.ImageKeys is not {Length:<=ListingGallery.ImageLimit}
            ||input.ImageKeys.Distinct().Count()!=input.ImageKeys.Length
            ||(input.ImageKeys.Length==0?input.PrimaryImageKey.HasValue:
                !input.PrimaryImageKey.HasValue||!input.ImageKeys.Contains(input.PrimaryImageKey.Value)))
            throw Invalid("请核对图片顺序和主图。");
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        await LockAsync(db,tx,ct);
        var scope=await ResolveAsync(db,tx,kind,id,ct);
        var current=await ReadAsync(db,tx,scope,ct);
        var keys=current.Images.Select(x=>x.ImageKey).ToArray();
        if(keys.SequenceEqual(input.ImageKeys)&&current.Images.FirstOrDefault(x=>x.IsPrimary)?.ImageKey==input.PrimaryImageKey)
        {
            await tx.CommitAsync(ct);
            return current;
        }
        CheckRevision(current,input.Revision);
        if(input.ImageKeys.Except(keys).Any())throw Invalid("所选图片不属于当前图集。");
        var removed=keys.Except(input.ImageKeys).ToArray();
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ShopListingGallery SET Revision=Revision+1,PrimaryImageKey=@PrimaryImageKey WHERE ScopeKey=@scope;
            DELETE FROM dbo.ShopListingGalleryItem WHERE ScopeKey=@scope AND ImageKey=ANY(@removed);
            UPDATE dbo.ShopListingGalleryItem i SET DisplayOrder=(sequence.position-1)::int
            FROM unnest(@ImageKeys::uuid[]) WITH ORDINALITY sequence(key,position)
            WHERE i.ScopeKey=@scope AND i.ImageKey=sequence.key;
            DELETE FROM dbo.ShopListingGalleryAsset a WHERE a.ImageKey=ANY(@removed)
                AND NOT EXISTS(SELECT 1 FROM dbo.ShopListingGalleryItem i WHERE i.ImageKey=a.ImageKey)
            """,new{scope,removed,input.ImageKeys,input.PrimaryImageKey},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopListingGallery",Guid.NewGuid(),"SaveImages",actor,null,
            new{scope,input.ImageKeys,input.PrimaryImageKey,removed},ct);
        var saved=await ReadAsync(db,tx,scope,ct);
        await tx.CommitAsync(ct);
        return saved;
    }

    public static async Task CopyTemplateAsync(NpgsqlConnection db,NpgsqlTransaction tx,string code,Guid draft,CancellationToken ct)
    {
        await LockAsync(db,tx,ct);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopListingGallery(ScopeKey,Revision,PrimaryImageKey)
            SELECT @target,1,PrimaryImageKey FROM dbo.ShopListingGallery WHERE ScopeKey=@source AND PrimaryImageKey IS NOT NULL;
            INSERT INTO dbo.ShopListingGalleryItem(ScopeKey,ImageKey,DisplayOrder)
            SELECT @target,ImageKey,DisplayOrder FROM dbo.ShopListingGalleryItem WHERE ScopeKey=@source
            """,new{source=Scope("template",code),target=Scope("draft",draft.ToString("D"))},tx,cancellationToken:ct));
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var db=new NpgsqlConnection(connectionString);
        try{await db.OpenAsync(ct);return db;}
        catch{await db.DisposeAsync();throw;}
    }

    private static async Task<string> ResolveAsync(NpgsqlConnection db,NpgsqlTransaction? tx,string kind,string id,CancellationToken ct)
    {
        if(kind=="template")return Scope(kind,ListingTemplateCatalog.Get(id).Code);
        if(kind=="draft"&&Guid.TryParseExact(id,"D",out var key)
            &&await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.ShopListingDraft WHERE DraftKey=@key)
                """,new{key},tx,cancellationToken:ct)))return Scope(kind,key.ToString("D"));
        throw new ShopRegistrationException("找不到该图集对应的本店模板或草稿。",404);
    }

    private static async Task<ListingGallery> ReadAsync(NpgsqlConnection db,NpgsqlTransaction? tx,string scope,CancellationToken ct)
    {
        var rows=(await db.QueryAsync<GalleryRow>(new CommandDefinition("""
            SELECT g.Revision,i.ImageKey,coalesce(i.ImageKey=g.PrimaryImageKey,false) AS IsPrimary,
                coalesce(i.DisplayOrder,0) AS DisplayOrder
            FROM dbo.ShopListingGallery g LEFT JOIN dbo.ShopListingGalleryItem i ON i.ScopeKey=g.ScopeKey
            WHERE g.ScopeKey=@scope ORDER BY i.DisplayOrder,i.ImageKey
            """,new{scope},tx,cancellationToken:ct))).ToArray();
        return new(rows.FirstOrDefault()?.Revision??0,
            rows.Where(row=>row.ImageKey.HasValue).Select(row=>new ListingGalleryImage(row.ImageKey!.Value,row.IsPrimary,row.DisplayOrder)).ToArray());
    }

    private static string Scope(string kind,string id)=>$"{kind}:{id}";
    private static Task LockAsync(NpgsqlConnection db,NpgsqlTransaction tx,CancellationToken ct)=>
        db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028972)",transaction:tx,cancellationToken:ct));
    private static void CheckRevision(ListingGallery current,long expected)
    {
        if(current.Revision!=expected)throw Conflict();
    }

    private static ShopRegistrationException Invalid(string message)=>new(message,400);
    private static ShopRegistrationException Conflict()=>new("图集已变化，请重新打开后整理。",409);
    internal sealed record GalleryAsset(string MimeType,byte[] Content);
    private sealed record GalleryRow(long Revision,Guid? ImageKey,bool IsPrimary,int DisplayOrder);
}
