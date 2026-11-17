using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using SkiaSharp;

namespace eShop.Shop.API;

public sealed record StorefrontProduct(int Id, string Name, decimal Price);
public sealed record StorefrontView(Guid Revision, Guid? LogoKey, Guid? CoverKey, string? Announcement,
    string? ThemeColor, StorefrontProduct[] Featured, bool Hidden = false, string? ModerationReason = null);
public sealed record StorefrontSave(Guid Revision, string? Announcement, string? ThemeColor, int[] FeaturedProductIds,
    Guid? LogoKey, Guid? CoverKey, byte[]? LogoUpload = null, byte[]? CoverUpload = null);
public sealed record StorefrontModeration(Guid Revision, bool Hidden, string Reason);
public sealed record StorefrontPhoto(byte[] Bytes, string MimeType);

public sealed partial class ShopCatalogRepository
{
    private const int StorefrontImageLimit = 2 * 1024 * 1024;
    private static readonly HashSet<string> StorefrontColors = ["#155E63", "#1E3A8A", "#7C2D12", "#593D79", "#334155"];

    private sealed record StorefrontRow(Guid Revision, Guid? LogoKey, Guid? CoverKey, string? Announcement,
        string? ThemeColor, int[] FeaturedProductIds, bool Hidden, string? ModerationReason)
    {
        public StorefrontRow() : this(Guid.Empty, null, null, null, null, [], false, null) { }
    }
    private sealed record StorefrontImage(byte[] Bytes, int Width, int Height, string Extension, string MimeType);
    private const string StorefrontSelect = """
        SELECT Revision, LogoKey, CoverKey, Announcement, ThemeColor, FeaturedProductIds, Hidden, ModerationReason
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
        if (row is null)
            return new(Guid.Empty, null, null, null, null, []);
        if (row.Hidden && !management)
            return new(row.Revision, null, null, null, null, [], true);
        var featured = row.FeaturedProductIds.Length == 0 ? [] : (await db.QueryAsync<StorefrontProduct>(StorefrontCommand("""
            SELECT p.Id::int Id,p.Name,p.Price FROM unnest(@ids::int[]) WITH ORDINALITY AS f(id, position)
            JOIN dbo.Product p ON p.Id=f.id AND p.Published AND NOT p.Deleted ORDER BY f.position
            """, new { ids = row.FeaturedProductIds }, tx, ct))).ToArray();
        return new(row.Revision, row.LogoKey, row.CoverKey, row.Announcement, row.ThemeColor, featured,
            row.Hidden, management ? row.ModerationReason : null);
    }

    public async Task<StorefrontView> SaveStorefrontAsync(Guid actor, StorefrontSave input, CancellationToken ct)
    {
        var announcement = input.Announcement?.Trim();
        var color = input.ThemeColor?.ToUpperInvariant();
        var ids = input.FeaturedProductIds;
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

        var logo = input.LogoUpload is null ? null : PrepareStorefrontImage(input.LogoUpload, 512, 512);
        var cover = input.CoverUpload is null ? null : PrepareStorefrontImage(input.CoverUpload, 1200, 600);
        var row = new StorefrontRow(Guid.NewGuid(),
            logo is null ? input.LogoKey : await StoreStorefrontImageAsync(db, tx, shopKey, "storefront-logo", logo, ct),
            cover is null ? input.CoverKey : await StoreStorefrontImageAsync(db, tx, shopKey, "storefront-cover", cover, ct),
            string.IsNullOrWhiteSpace(announcement) ? null : announcement, color, ids,
            before?.Hidden ?? false, before?.ModerationReason);
        await db.ExecuteAsync(StorefrontCommand("""
            INSERT INTO dbo.ShopStorefront(Id,Revision,LogoKey,CoverKey,Announcement,ThemeColor,FeaturedProductIds,Hidden,ModerationReason)
            VALUES(1,@Revision,@LogoKey,@CoverKey,@Announcement,@ThemeColor,@FeaturedProductIds,@Hidden,@ModerationReason)
            ON CONFLICT(Id) DO UPDATE SET Revision=excluded.Revision,LogoKey=excluded.LogoKey,CoverKey=excluded.CoverKey,
                 Announcement=excluded.Announcement,ThemeColor=excluded.ThemeColor,FeaturedProductIds=excluded.FeaturedProductIds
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

    private static ShopOperationException StorefrontInvalid(string detail) => new(detail, 400, "storefront_invalid");
}
