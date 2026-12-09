using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using SkiaSharp;

namespace eShop.Shop.API;

public sealed record StorefrontProduct(int Id, string Name, decimal Price){public Guid? ImageKey{get;init;}}
public sealed record StorefrontSlideSelection(int ProductId,Guid? ImageKey=null);
public sealed record StorefrontFeaturedSave(Guid Revision,int[] ProductIds,StorefrontSlideSelection[]? Slides=null);
public sealed record StorefrontFeaturedOption(int Id,string Name,decimal Price=0,Guid? ImageKey=null,string? ImageLabel=null){
    public StorefrontFeaturedOption():this(0,"",0,null,null){}
}
public sealed record StorefrontView(Guid Revision, Guid? LogoKey, Guid? CoverKey, string? Announcement,
    string? ThemeColor, StorefrontProduct[] Featured, bool Hidden = false, string? ModerationReason = null){public StorefrontProduct[] Slides{get;init;}=[];}
public sealed record StorefrontSave(Guid Revision, string? Announcement, string? ThemeColor, int[] FeaturedProductIds,
    Guid? LogoKey, Guid? CoverKey, byte[]? LogoUpload = null, byte[]? CoverUpload = null,StorefrontSlideSelection[]? FeaturedImages=null);
public sealed record StorefrontModeration(Guid Revision, bool Hidden, string Reason);
public sealed record StorefrontPhoto(byte[] Bytes, string MimeType);

public sealed partial class ShopCatalogRepository
{
    private const int StorefrontImageLimit = 2 * 1024 * 1024;
    private static readonly HashSet<string> StorefrontColors = ["#155E63", "#1E3A8A", "#7C2D12", "#593D79", "#334155"];

    private sealed record StorefrontRow(Guid Revision, Guid? LogoKey, Guid? CoverKey, string? Announcement,
        string? ThemeColor, int[] FeaturedProductIds, bool Hidden, string? ModerationReason)
    {
        public string? FeaturedImagesJson{get;init;}
        public StorefrontRow() : this(Guid.Empty, null, null, null, null, [], false, null) { }
    }
    private sealed record StorefrontImage(byte[] Bytes, int Width, int Height, string Extension, string MimeType);
    private sealed record StorefrontDesignKey(string Kind,Guid ImageId,string Snapshot);
    private const string StorefrontSelect = """
        SELECT Revision, LogoKey, CoverKey, Announcement, ThemeColor, FeaturedProductIds, Hidden, ModerationReason,FeaturedImages::text FeaturedImagesJson
        FROM dbo.ShopStorefront WHERE Id=1
        """;

    private static CommandDefinition StorefrontCommand(string sql, object? args, Npgsql.NpgsqlTransaction? tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);

    public async Task<StorefrontView> ReadStorefrontAsync(bool management, CancellationToken ct)
    {
        await using var db = await OpenConnectionAsync(ct);
        var row = await db.QuerySingleOrDefaultAsync<StorefrontRow>(StorefrontCommand(StorefrontSelect, null, null, ct));
        return await ReadStorefrontViewAsync(db, null, row, management, ct);
    }

    private static async Task<StorefrontView> ReadStorefrontViewAsync(Npgsql.NpgsqlConnection db, Npgsql.NpgsqlTransaction? tx,
        StorefrontRow? row, bool management, CancellationToken ct)
    {
        row??=new StorefrontRow();
        if (row.Hidden && !management)
            return new(row.Revision, null, null, null, null, [], true);
        var designKeys=(await db.QueryAsync<StorefrontDesignKey>(StorefrontCommand("SELECT a.Kind,a.ImageId,p.Snapshot FROM dbo.ShopDesignActive a JOIN dbo.ShopDesignPublication p ON p.Id=a.ImageId WHERE a.ProductId=0",null,tx,ct))).ToArray();
        if(!management&&designKeys.Length>0){
            var store=await db.QuerySingleAsync<ShopSummary>(StorefrontCommand("SELECT ShopInstanceKey,GlobalShopId,OwnerGlobalPersonId,Name,PlatformBaseUrl,DefaultCurrencyCode FROM dbo.ShopInstance WHERE Id=1",null,tx,ct));
            var current=new eShop.ShopDesign.ShopDesignSnapshot(store.Name,store.DefaultCurrencyCode,0,Guid.Empty,null,null,null,null,null);
            designKeys=designKeys.Where(x=>System.Text.Json.JsonSerializer.Deserialize<eShop.ShopDesign.ShopDesignSnapshot>(x.Snapshot)==current).ToArray();
        }
        row=row with{LogoKey=designKeys.FirstOrDefault(x=>x.Kind=="logo")?.ImageId??row.LogoKey,
            CoverKey=designKeys.FirstOrDefault(x=>x.Kind=="leaflet")?.ImageId??row.CoverKey};
        var featured = row.FeaturedProductIds.Length == 0 ? [] : (await db.QueryAsync<StorefrontProduct>(StorefrontCommand("""
            SELECT p.Id::int Id,p.Name,p.Price FROM unnest(@ids::int[]) WITH ORDINALITY AS f(id, position)
            JOIN dbo.Product p ON p.Id=f.id AND p.Published AND NOT p.Deleted ORDER BY f.position
            """, new { ids = row.FeaturedProductIds }, tx, ct))).ToArray();
        var references=row.FeaturedImagesJson is null?row.FeaturedProductIds.Select(id=>new StorefrontSlideSelection(id)).ToArray():System.Text.Json.JsonSerializer.Deserialize<StorefrontSlideSelection[]>(row.FeaturedImagesJson)??[];
        var slides=new List<StorefrontProduct>();
        foreach(var reference in references.Take(6)){
            var product=await db.QuerySingleOrDefaultAsync<StorefrontProduct>(StorefrontCommand("""
                SELECT p.Id::int Id,p.Name,p.Price FROM dbo.Product p WHERE p.Id=@ProductId AND p.Published AND NOT p.Deleted
                    AND (@ImageKey IS NULL OR EXISTS(SELECT 1 FROM dbo.ImageAsset a WHERE a.OwnerType='Product' AND a.OwnerKey=p.ProductKey AND a.ImageKey=@ImageKey))
                """,new{reference.ProductId,ImageKey=reference.ImageKey},tx,ct));
            if(product is not null)slides.Add(product with{ImageKey=reference.ImageKey});
        }
        return new(row.Revision,row.LogoKey,row.CoverKey,row.Announcement,row.ThemeColor,featured,row.Hidden,management?row.ModerationReason:null){Slides=slides.ToArray()};
    }

    public async Task<StorefrontView> SaveStorefrontAsync(Guid actor, StorefrontSave input, CancellationToken ct)
    {
        var announcement = input.Announcement?.Trim();
        var color = input.ThemeColor?.ToUpperInvariant();
        var ids = input.FeaturedImages is null?input.FeaturedProductIds:input.FeaturedImages.Select(x=>x.ProductId).Distinct().ToArray();
        if (ids is not { Length: <= 6 } || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw StorefrontInvalid("请选择最多六个不重复的本店商品。");
        if (color is not null && !StorefrontColors.Contains(color))
            throw StorefrontInvalid("请选择预设主题色。");

        await using var db = await OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        await db.ExecuteAsync(StorefrontCommand("SELECT pg_advisory_xact_lock(875851019065552870)", null, tx, ct));
        var shopKey = await db.QuerySingleAsync<Guid>(StorefrontCommand("SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1", null, tx, ct));
        var before = await db.QuerySingleOrDefaultAsync<StorefrontRow>(StorefrontCommand(StorefrontSelect, null, tx, ct));
        var currentDesigns=(await db.QueryAsync<(string Kind,Guid? ImageId)>(StorefrontCommand("SELECT Kind,ImageId FROM dbo.ShopDesignActive WHERE ProductId=0",null,tx,ct))).ToArray();
        if(input.LogoKey is {} selectedLogo&&currentDesigns.Any(x=>x.Kind=="logo"&&x.ImageId==selectedLogo))input=input with{LogoKey=before?.LogoKey};
        if(input.CoverKey is {} selectedCover&&currentDesigns.Any(x=>x.Kind=="leaflet"&&x.ImageId==selectedCover))input=input with{CoverKey=before?.CoverKey};
        if (input.Revision != (before?.Revision ?? Guid.Empty))
            throw new ShopOperationException("装修已经变更，请重新加载再编辑。", 409, "storefront_conflict");

        var words = announcement?.Normalize(NormalizationForm.FormKC);
        var failure = announcement?.Length > 200 ? "公告不能超过 200 字。" :
            words is not null && (words.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n')) ||
                new[] { "代开发票", "刷单返利", "赌博投注", "枪支交易", "枪支弹药" }.Any(term => words.Contains(term, StringComparison.Ordinal)))
                ? "公告含不允许发布的内容，请修改后重试。" : null;
        if (failure is not null)
        {
            await ShopAuditWriter.WriteAsync(db, tx, "ShopStorefront", shopKey, "RejectAnnouncement", actor,
                null, new { reason = failure }, ct);
            await tx.CommitAsync(ct);
            throw new ShopOperationException(failure, 400, "storefront_announcement_rejected");
        }

        if (input.LogoKey is { } logoKey && logoKey != before?.LogoKey || input.CoverKey is { } coverKey && coverKey != before?.CoverKey)
            throw StorefrontInvalid("只能保留当前装修图片，或上传新图片。");
        var validProducts = await db.ExecuteScalarAsync<int>(StorefrontCommand("""
            SELECT count(*)::int FROM dbo.Product WHERE Id=ANY(@ids) AND Published AND NOT Deleted
            """, new { ids }, tx, ct));
        if (validProducts != ids.Length)
            throw StorefrontInvalid("推荐商品不存在或已下架，请重新选择。");

        var slidesToSave=input.FeaturedImages??(!ids.SequenceEqual(before?.FeaturedProductIds??[])?ids.Select(id=>new StorefrontSlideSelection(id)).ToArray():null);
        if(slidesToSave is not null)await ValidateFeaturedSlidesAsync(slidesToSave,ct);
        var logo = input.LogoUpload is null ? null : PrepareStorefrontImage(input.LogoUpload, 512, 512);
        var cover = input.CoverUpload is null ? null : PrepareStorefrontImage(input.CoverUpload, 1200, 600);
        if(logo is not null)await db.ExecuteAsync(StorefrontCommand("UPDATE dbo.ShopDesignActive SET ImageId=NULL,Revision=@revision WHERE Kind='logo' AND ProductId=0",new{revision=Guid.NewGuid()},tx,ct));
        if(cover is not null)await db.ExecuteAsync(StorefrontCommand("UPDATE dbo.ShopDesignActive SET ImageId=NULL,Revision=@revision WHERE Kind='leaflet' AND ProductId=0",new{revision=Guid.NewGuid()},tx,ct));
        var row = new StorefrontRow(Guid.NewGuid(),
            logo is null ? input.LogoKey : await StoreStorefrontImageAsync(db, tx, shopKey, "storefront-logo", logo, ct),
            cover is null ? input.CoverKey : await StoreStorefrontImageAsync(db, tx, shopKey, "storefront-cover", cover, ct),
            string.IsNullOrWhiteSpace(announcement) ? null : announcement, color, ids,
            before?.Hidden ?? false, before?.ModerationReason){FeaturedImagesJson=slidesToSave is null?before?.FeaturedImagesJson:System.Text.Json.JsonSerializer.Serialize(slidesToSave)};
        await db.ExecuteAsync(StorefrontCommand("""
            INSERT INTO dbo.ShopStorefront(Id,Revision,LogoKey,CoverKey,Announcement,ThemeColor,FeaturedProductIds,Hidden,ModerationReason,FeaturedImages)
            VALUES(1,@Revision,@LogoKey,@CoverKey,@Announcement,@ThemeColor,@FeaturedProductIds,@Hidden,@ModerationReason,CAST(@FeaturedImagesJson AS jsonb))
            ON CONFLICT(Id) DO UPDATE SET Revision=excluded.Revision,LogoKey=excluded.LogoKey,CoverKey=excluded.CoverKey,
                 Announcement=excluded.Announcement,ThemeColor=excluded.ThemeColor,FeaturedProductIds=excluded.FeaturedProductIds,FeaturedImages=excluded.FeaturedImages
            """, row, tx, ct));
        await ShopAuditWriter.WriteAsync(db, tx, "ShopStorefront", shopKey, "Save", actor, before, row, ct);
        var result = await ReadStorefrontViewAsync(db, tx, row, true, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<StorefrontView> ModerateStorefrontAsync(Guid actor, StorefrontModeration input, CancellationToken ct)
    {
        var reason = input.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
            throw StorefrontInvalid("请填写审核原因，不超过 500 字。");
        await using var db = await OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(StorefrontCommand("SELECT pg_advisory_xact_lock(875851019065552870)", null, tx, ct));
        var shopKey = await db.QuerySingleAsync<Guid>(StorefrontCommand("SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1", null, tx, ct));
        var before = await db.QuerySingleOrDefaultAsync<StorefrontRow>(StorefrontCommand(StorefrontSelect, null, tx, ct))
            ?? throw new ShopOperationException("店铺尚未保存装修。", 404, "storefront_not_found");
        if (input.Revision != before.Revision)
            throw new ShopOperationException("装修已经变更，请重新打开审核页面。", 409, "storefront_conflict");
        var row = before with { Revision = Guid.NewGuid(), Hidden = input.Hidden, ModerationReason = reason };
        await db.ExecuteAsync(StorefrontCommand("""
            UPDATE dbo.ShopStorefront SET Revision=@Revision,Hidden=@Hidden,ModerationReason=@ModerationReason WHERE Id=1
            """, row, tx, ct));
        await ShopAuditWriter.WriteAsync(db, tx, "ShopStorefront", shopKey, input.Hidden ? "Hide" : "Restore",
            actor, before, row, ct);
        var result = await ReadStorefrontViewAsync(db, tx, row, true, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<StorefrontPhoto?> ReadStorefrontImageAsync(Guid key, bool management, CancellationToken ct)
    {
        foreach(var kind in new[]{"logo","leaflet"}){
            if((await ReadDesignTargetAsync(kind,0,ct)).ImageId==key&&await ReadActiveDesignImageAsync(kind,0,ct,management) is {} design)return new(design.Bytes,design.MimeType);
        }
        await using var db = await OpenConnectionAsync(ct);
        var image = await db.QuerySingleOrDefaultAsync<ImageLocation>(StorefrontCommand("""
            SELECT a.BucketName,a.ObjectKey,a.MimeType FROM dbo.ImageAsset a JOIN dbo.ShopStorefront f
            ON f.Id=1 AND a.ImageKey IN (f.LogoKey,f.CoverKey) WHERE a.ImageKey=@key AND (@management OR NOT f.Hidden)
            """, new { key, management }, null, ct));
        if (image is null)
            return null;
        var path = GetStoragePath(image.BucketName, image.ObjectKey);
        try { return new(await File.ReadAllBytesAsync(path, ct), image.MimeType); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static StorefrontImage PrepareStorefrontImage(byte[] bytes, int width, int height)
    {
        if (bytes.Length > StorefrontImageLimit)
            throw new ShopOperationException("每张装修图片不能超过 2 MB。", 413, "storefront_image_too_large");
        if (DetectExtension(bytes) is not ("jpg" or "png" or "webp"))
            throw StorefrontInvalid("装修图片仅支持 JPG、PNG 或 WebP。");
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info is { Width: < 64 or > 4096 } or { Height: < 64 or > 4096 } ||
            (long)codec.Info.Width * codec.Info.Height > 12_000_000 || codec.FrameCount > 1)
            throw StorefrontInvalid("请选择可解码的静态图片，宽高需为 64–4096 像素，总像素最多 1200 万。");

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var source = new SKBitmap(info);
        if (codec.GetPixels(info, source.GetPixels()) != SKCodecResult.Success)
            throw StorefrontInvalid("图片损坏或内容不完整。");
        using var destination = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(destination);
        canvas.Clear(SKColors.Transparent);
        var scale = Math.Max((float)width / info.Width, (float)height / info.Height);
        var x = (width - info.Width * scale) / 2;
        var y = (height - info.Height * scale) / 2;
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, new SKRect(x, y, width - x, height - y),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        canvas.Flush();
        var logo = width == height;
        using var output = destination.Encode(logo ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 86);
        if (output is null)
            throw StorefrontInvalid("无法生成装修图片。");
        return new(output.ToArray(), width, height, logo ? "png" : "jpg", logo ? "image/png" : "image/jpeg");
    }

    private async Task<Guid> StoreStorefrontImageAsync(Npgsql.NpgsqlConnection db, Npgsql.NpgsqlTransaction tx, Guid shopKey,
        string variant, StorefrontImage image, CancellationToken ct)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(image.Bytes));
        var objectKey = $"shops/{shopKey:N}/{variant}-{hash[..32]}.{image.Extension}";
        var path = GetStoragePath("shop-media", objectKey);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temp, image.Bytes, ct);
                File.Move(temp, path, false);
            }
            finally { File.Delete(temp); }
        }
        return await db.QuerySingleAsync<Guid>(StorefrontCommand("""
            INSERT INTO dbo.ImageAsset(OwnerType,OwnerKey,StorageProvider,BucketName,ObjectKey,MimeType,Length,Variant,Width,Height,ContentHash)
            VALUES('Shop',@shopKey,'FileSystem','shop-media',@objectKey,@MimeType,@length,@variant,@Width,@Height,@hash)
            ON CONFLICT(StorageProvider,BucketName,ObjectKey) DO UPDATE SET ContentHash=excluded.ContentHash
            RETURNING ImageKey
            """, new { shopKey, objectKey, length = (long)image.Bytes.Length, variant, image.Width, image.Height, image.MimeType, hash }, tx, ct));
    }

    public async Task<StorefrontFeaturedOption[]> ReadFeaturedOptionsAsync(string? search,CancellationToken ct)
    {
        if(search?.Length>120)throw StorefrontInvalid("商品名称不能超过120字。");
        await using var db=await OpenConnectionAsync(ct);
        var rows=await db.QueryAsync<StorefrontFeaturedOption>(new CommandDefinition("""
            SELECT Id::int Id,Name,Price FROM dbo.Product WHERE Published AND NOT Deleted
                AND (@search='' OR strpos(lower(Name),lower(@search))>0)
            ORDER BY Name,Id LIMIT 50
            """,new{search=search?.Trim()??""},cancellationToken:ct));
        var result=new List<StorefrontFeaturedOption>();
        foreach(var row in rows){
            var main=await GetImageAsync(row.Id,ct);var gallery=await GetGalleryAsync(row.Id,ct,false);var mainInGallery=false;var position=0;
            foreach(var photo in gallery){
                position++;var file=await GetGalleryImageAsync(row.Id,photo.ImageKey,ct,false);if(file is null)continue;
                mainInGallery|=main is not null&&string.Equals(file.Path,main.Path,StringComparison.OrdinalIgnoreCase);
                result.Add(row with{ImageKey=photo.ImageKey,ImageLabel=$"图片{position}"+(photo.IsPrimary?" · 主图":"")});
            }
            if(main is not null&&!mainInGallery)result.Add(row with{ImageLabel="当前主图"});
        }
        return result.ToArray();
    }
    private async Task ValidateFeaturedSlidesAsync(StorefrontSlideSelection[] slides,CancellationToken ct){
        if(slides.Length>6||slides.Any(x=>x.ProductId<=0||x.ImageKey==Guid.Empty)||slides.Distinct().Count()!=slides.Length)throw StorefrontInvalid("请选择最多六张不重复的本店商品图片，同一商品可以选择不同图片。");
        var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var slide in slides){
            if(await GetItemAsync(slide.ProductId,ct,false) is null)throw StorefrontInvalid("轮播商品不存在或已下架。");
            var image=slide.ImageKey is {} key?await GetGalleryImageAsync(slide.ProductId,key,ct,false):await GetImageAsync(slide.ProductId,ct);
            if(image is null)throw StorefrontInvalid("图片不可用或不属于当前商品，请刷新后重新选择。");
            if(!files.Add(Path.GetFullPath(image.Path)))throw StorefrontInvalid("同一张商品图片不能重复选择。");
        }
    }
    public async Task<StorefrontView> SaveFeaturedProductsAsync(Guid actor,StorefrontFeaturedSave input,CancellationToken ct)
    {
        if(input.Slides is null&&(input.ProductIds is not{Length:<=6}||input.ProductIds.Any(id=>id<=0)||input.ProductIds.Distinct().Count()!=input.ProductIds.Length))throw StorefrontInvalid("请选择最多六个不重复的本店商品。");
        var slides=input.Slides??input.ProductIds.Select(id=>new StorefrontSlideSelection(id)).ToArray();
        var current=await ReadStorefrontAsync(true,ct);
        return await SaveStorefrontAsync(actor,new(input.Revision,current.Announcement,current.ThemeColor,slides.Select(x=>x.ProductId).Distinct().ToArray(),current.LogoKey,current.CoverKey,FeaturedImages:slides),ct);
    }
    private static ShopOperationException StorefrontInvalid(string detail) => new(detail, 400, "storefront_invalid");
}
