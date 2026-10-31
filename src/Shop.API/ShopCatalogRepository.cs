using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace eShop.Shop.API;

public sealed class ShopCatalogRepository
{
    private const int MaximumImageLength = 25 * 1024 * 1024;
    private readonly string _connectionString;
    private readonly string _storageRoot;

    public ShopCatalogRepository(IConfiguration configuration, IWebHostEnvironment environment, IOptions<ShopStorageOptions> storageOptions)
    {
        _connectionString = configuration.GetConnectionString("shopdb")
            ?? throw new InvalidOperationException("Connection string 'shopdb' is required.");
        _storageRoot = Path.GetFullPath(storageOptions.Value.Root, environment.ContentRootPath);
    }

    public async Task<ShopSummary?> GetShopAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT TOP (1) ShopInstanceKey, GlobalShopId, OwnerGlobalPersonId, Name,
                           PlatformBaseUrl, DefaultCurrencyCode
            FROM dbo.ShopInstance WHERE Id = 1;
            """;
        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<ShopSummary>(new CommandDefinition(sql, cancellationToken: cancellationToken));
    }

    public async Task<bool> IsShopOwnerAsync(Guid globalPersonId, CancellationToken cancellationToken)
    {
        if (globalPersonId == Guid.Empty) return false;
        const string sql = "SELECT COUNT_BIG(*) FROM dbo.ShopInstance WHERE Id=1 AND OwnerGlobalPersonId=@globalPersonId AND IsActive=1;";
        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            sql, new { globalPersonId }, cancellationToken: cancellationToken)) == 1;
    }

    public async Task<CatalogPage> GetItemsAsync(int pageIndex, int pageSize, string? name, bool includeUnpublished, CancellationToken cancellationToken)
    {
        const string countSql = """
            SELECT COUNT_BIG(*) FROM dbo.Product
            WHERE Deleted=0 AND (@includeUnpublished=1 OR Published=1) AND (@name IS NULL OR Name LIKE @name + N'%');
            """;
        const string itemsSql = """
            SELECT s.ShopInstanceKey ShopKey, p.ProductKey, CONVERT(int,p.Id) Id, p.Name, COALESCE(p.ShortDescription,p.FullDescription) Description,
                   p.Price, CONVERT(int,CASE WHEN p.StockQuantity > 2147483647 THEN 2147483647 ELSE p.StockQuantity END) AvailableStock,
                   CONVERT(int,0) RestockThreshold, CONVERT(int,0) MaxStockThreshold, CONVERT(bit,0) OnReorder,
                   CONVERT(int,1) CatalogBrandId, CONVERT(int,1) CatalogTypeId,
                   image.ObjectKey PictureFileName
            FROM dbo.Product p
            OUTER APPLY (
                SELECT TOP (1) a.ObjectKey
                FROM dbo.ImageAsset a
                WHERE a.OwnerType=N'Product' AND a.OwnerKey=p.ProductKey
                  AND a.Variant IN (N'catalog',N'detail',N'thumbnail')
                ORDER BY CASE a.Variant WHEN N'catalog' THEN 0 WHEN N'detail' THEN 1 ELSE 2 END, a.DisplayOrder
            ) image
            WHERE p.Deleted=0 AND (@includeUnpublished=1 OR p.Published=1) AND (@name IS NULL OR p.Name LIKE @name + N'%')
            ORDER BY p.Name, p.Id
            OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
            """;
        var normalizedName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        var parameters = new { name = normalizedName, includeUnpublished, offset = pageIndex * pageSize, pageSize };
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var count = await connection.ExecuteScalarAsync<long>(new CommandDefinition(countSql, parameters, cancellationToken: cancellationToken));
        var items = (await connection.QueryAsync<ShopCatalogItem>(new CommandDefinition(itemsSql, parameters, cancellationToken: cancellationToken))).AsList();
        ApplyFacets(items);
        return new CatalogPage(pageIndex, pageSize, count, items);
    }

    public async Task<ShopCatalogItem?> GetItemAsync(int id, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT s.ShopInstanceKey ShopKey, p.ProductKey, CONVERT(int,p.Id) Id, p.Name, COALESCE(p.ShortDescription,p.FullDescription) Description,
                   p.Price, CONVERT(int,CASE WHEN p.StockQuantity > 2147483647 THEN 2147483647 ELSE p.StockQuantity END) AvailableStock,
                   CONVERT(int,0) RestockThreshold, CONVERT(int,0) MaxStockThreshold, CONVERT(bit,0) OnReorder,
                   CONVERT(int,1) CatalogBrandId, CONVERT(int,1) CatalogTypeId,
                   image.ObjectKey PictureFileName
            FROM dbo.Product p
            OUTER APPLY (
                SELECT TOP (1) a.ObjectKey FROM dbo.ImageAsset a
                WHERE a.OwnerType=N'Product' AND a.OwnerKey=p.ProductKey
                ORDER BY CASE a.Variant WHEN N'catalog' THEN 0 WHEN N'detail' THEN 1 ELSE 2 END, a.DisplayOrder
            ) image
            WHERE p.Id=@id AND p.Deleted=0;
            """;
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var item = await connection.QuerySingleOrDefaultAsync<ShopCatalogItem>(new CommandDefinition(sql, new { id }, cancellationToken: cancellationToken));
        if (item is not null) ApplyFacets([item]);
        return item;
    }

    public async Task<ShopCatalogItem> CreateItemAsync(ShopCatalogItem item, CancellationToken cancellationToken)
    {
        Validate(item);
        const string sql = """
            INSERT dbo.Product(Name,ShortDescription,Price,StockQuantity,TrackInventory,Published,Deleted)
            OUTPUT CONVERT(int,inserted.Id)
            VALUES(@Name,@Description,@Price,@AvailableStock,1,1,0);
            """;
        await using var connection = await OpenConnectionAsync(cancellationToken);
        item.Id = await connection.ExecuteScalarAsync<int>(new CommandDefinition(sql, item, cancellationToken: cancellationToken));
        return (await GetItemAsync(item.Id, cancellationToken))!;
    }

    public async Task<ShopCatalogItem?> UpdateItemAsync(int id, ShopCatalogItem item, CancellationToken cancellationToken)
    {
        Validate(item);
        const string sql = """
            UPDATE dbo.Product SET Name=@Name,ShortDescription=@Description,Price=@Price,
                StockQuantity=@AvailableStock,UpdatedOnUtc=SYSUTCDATETIME()
            WHERE Id=@Id AND Deleted=0;
            """;
        item.Id = id;
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(sql, item, cancellationToken: cancellationToken));
        return affected == 0 ? null : await GetItemAsync(id, cancellationToken);
    }

    public async Task<bool> DeleteItemAsync(int id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE dbo.Product SET Deleted=1,Published=0,UpdatedOnUtc=SYSUTCDATETIME() WHERE Id=@id AND Deleted=0;";
        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteAsync(new CommandDefinition(sql, new { id }, cancellationToken: cancellationToken)) != 0;
    }

    public async Task<ShopCatalogItem?> SaveImageAsync(int id, string variant, Stream content, string contentType, CancellationToken cancellationToken)
    {
        if (variant is not ("thumbnail" or "catalog" or "detail" or "original"))
            throw new ArgumentException("Invalid image variant.", nameof(variant));

        var bytes = await ReadWithLimitAsync(content, cancellationToken);
        var extension = DetectExtension(bytes);
        if (extension is null) throw new InvalidDataException("Only JPEG, PNG, WebP, GIF or BMP images are supported.");

        await using var connection = await OpenConnectionAsync(cancellationToken);
        var identity = await connection.QuerySingleOrDefaultAsync<ProductImageIdentity>(new CommandDefinition(
            "SELECT ProductKey FROM dbo.Product WHERE Id=@id AND Deleted=0;", new { id }, cancellationToken: cancellationToken));
        if (identity is null) return null;

        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var objectKey = $"products/{identity.ProductKey:N}/{variant}-{hash[..24]}.{extension}";
        contentType = extension switch
        {
            "jpg" => "image/jpeg",
            "png" => "image/png",
            "webp" => "image/webp",
            "gif" => "image/gif",
            "bmp" => "image/bmp",
            _ => contentType
        };
        var path = GetStoragePath("shop-media", objectKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, cancellationToken);

        const string sql = """
            DELETE dbo.ImageAsset WHERE OwnerType=N'Product' AND OwnerKey=@ProductKey AND Variant=@variant;
            INSERT dbo.ImageAsset(OwnerType,OwnerKey,StorageProvider,BucketName,ObjectKey,MimeType,Length,Variant,DisplayOrder,ContentHash)
            VALUES(N'Product',@ProductKey,N'FileSystem',N'shop-media',@objectKey,@contentType,@length,@variant,0,@hash);
            """;
        await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            identity.ProductKey,
            variant,
            objectKey,
            contentType,
            length = (long)bytes.Length,
            hash
        }, cancellationToken: cancellationToken));
        return await GetItemAsync(id, cancellationToken);
    }

    public async Task<ImageFile?> GetImageAsync(int id, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT TOP (1) a.BucketName,a.ObjectKey,a.MimeType
            FROM dbo.Product p
            CROSS JOIN dbo.ShopInstance s
            JOIN dbo.ImageAsset a ON
                (a.OwnerType=N'Product' AND a.OwnerKey=p.ProductKey)
                OR (a.OwnerType=N'Shop' AND a.OwnerKey=s.ShopInstanceKey)
            WHERE p.Id=@id AND p.Deleted=0
            ORDER BY CASE WHEN a.OwnerType=N'Product' THEN 0 ELSE 1 END,
                     CASE a.Variant WHEN N'catalog' THEN 0 WHEN N'detail' THEN 1 WHEN N'thumbnail' THEN 2 ELSE 3 END,
                     a.DisplayOrder;
            """;
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var image = await connection.QuerySingleOrDefaultAsync<ImageLocation>(new CommandDefinition(sql, new { id }, cancellationToken: cancellationToken));
        if (image is null) return null;
        var path = GetStoragePath(image.BucketName, image.ObjectKey);
        return File.Exists(path) ? new ImageFile(path, image.MimeType) : null;
    }

    private async Task<SqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private string GetStoragePath(string bucket, string objectKey)
    {
        var bucketRoot = Path.GetFullPath(Path.Combine(_storageRoot, bucket));
        var path = Path.GetFullPath(Path.Combine(bucketRoot, objectKey.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(bucketRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid image object key.");
        return path;
    }

    private static void ApplyFacets(IEnumerable<ShopCatalogItem> items)
    {
        foreach (var item in items)
        {
            item.CatalogBrand = new CatalogBrand(1, "本店");
            item.CatalogType = new CatalogType(1, "分店商品");
        }
    }

    private static void Validate(ShopCatalogItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Name)) throw new ArgumentException("Product name is required.");
        if (item.Price < 0) throw new ArgumentOutOfRangeException(nameof(item.Price));
        if (item.AvailableStock < 0) throw new ArgumentOutOfRangeException(nameof(item.AvailableStock));
    }

    private static async Task<byte[]> ReadWithLimitAsync(Stream source, CancellationToken cancellationToken)
    {
        using var destination = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            if (destination.Length + read > MaximumImageLength) throw new InvalidDataException("Image cannot exceed 25 MB.");
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return destination.ToArray();
    }

    private static string? DetectExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff) return "jpg";
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] {0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a})) return "png";
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8,4).SequenceEqual("WEBP"u8)) return "webp";
        if (bytes.Length >= 6 && (bytes[..6].SequenceEqual("GIF87a"u8) || bytes[..6].SequenceEqual("GIF89a"u8))) return "gif";
        if (bytes.Length >= 2 && bytes[..2].SequenceEqual("BM"u8)) return "bmp";
        return null;
    }

    private sealed record ProductImageIdentity(Guid ProductKey);
    private sealed record ImageLocation(string BucketName, string ObjectKey, string MimeType);
}

public sealed record ImageFile(string Path, string MimeType);


