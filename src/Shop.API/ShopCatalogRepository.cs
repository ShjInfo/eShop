using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;

namespace eShop.Shop.API;

public sealed partial class ShopCatalogRepository
{
    private const int MaximumImageLength = 25 * 1024 * 1024;
    private readonly string _connectionString;
    internal string ConnectionString => _connectionString;
    private readonly string _storageRoot;
    private readonly string? _platformRegistry;
    private readonly IHttpClientFactory? _clients;

    public ShopCatalogRepository(IConfiguration configuration, IWebHostEnvironment environment, IOptions<ShopStorageOptions> storageOptions, IHttpClientFactory? clients = null)
    {
        _connectionString = configuration.GetConnectionString("shopdb")
            ?? throw new InvalidOperationException("Connection string 'shopdb' is required.");
        _storageRoot = Path.GetFullPath(storageOptions.Value.Root, environment.ContentRootPath);
        _platformRegistry=configuration["PlatformRegistry:Url"]?.TrimEnd('/');
        _clients=clients;
    }

    public async Task<ShopSummary?> GetShopAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT ShopInstanceKey, GlobalShopId, OwnerGlobalPersonId, Name,
                           PlatformBaseUrl, DefaultCurrencyCode
            FROM dbo.ShopInstance WHERE Id = 1;
            """;
        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<ShopSummary>(new CommandDefinition(sql, cancellationToken: cancellationToken));
    }

    public async Task<eShop.ServiceDefaults.OwnedResource> GetOwnershipAsync(CancellationToken ct)
    {
        await using var connection = await OpenConnectionAsync(ct);
        var person = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            "SELECT OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1 AND IsActive;", cancellationToken: ct));
        return new(person, Active: person.HasValue);
    }
    public async Task<bool> IsShopOwnerAsync(Guid globalPersonId, CancellationToken cancellationToken)
    {
        if (globalPersonId == Guid.Empty) return false;
        var owner = await GetOwnershipAsync(cancellationToken);
        return owner.Active && owner.OwnerPersonGuid == globalPersonId;
    }

    public async Task<CatalogPage> GetItemsAsync(int pageIndex, int pageSize, string? name, bool includeUnpublished, CancellationToken cancellationToken, bool? published = null, string? category = null, string? brand = null, string? tag = null, int? productId = null, long? supplierId = null)
    {
        const string countSql = """
            SELECT COUNT(*) FROM dbo.Product p
            WHERE NOT Deleted AND (CAST(@supplierId AS bigint) IS NULL OR EXISTS(SELECT 1 FROM dbo.CatalogSupplierProduct sp WHERE sp.ProductId=p.Id AND sp.SupplierId=@supplierId)) AND (CAST(@productId AS integer) IS NULL OR Id=@productId) AND (@includeUnpublished OR Published) AND (CAST(@published AS boolean) IS NULL OR Published=@published) AND (CAST(@category AS text) IS NULL OR trim(CatalogTypeName)=@category) AND (CAST(@brand AS text) IS NULL OR trim(CatalogBrandName)=@brand) AND (CAST(@tag AS text) IS NULL OR EXISTS(SELECT 1 FROM unnest(Tags) t WHERE trim(t)=@tag)) AND (@name IS NULL OR Name LIKE @name || '%');
            """;
        const string itemsSql = """
            SELECT p.Published, s.ShopInstanceKey ShopKey, p.ProductKey, p.Id::int Id, p.Name, COALESCE(p.ShortDescription,p.FullDescription) Description,
                   p.Price, p.StockQuantity AvailableQuantity, LEAST(p.StockQuantity,2147483647)::int AvailableStock,
                   s.InventoryEnabled,
                   0 RestockThreshold, 0 MaxStockThreshold, false OnReorder,
                   p.CatalogBrandId,p.CatalogTypeId,p.CatalogBrandName,p.CatalogTypeName,p.Tags,COALESCE(p.Gtin,'') Barcode,p.VariantConfiguration::text VariantJson,
                   COALESCE((SELECT sp.SupplierId FROM dbo.CatalogSupplierProduct sp WHERE sp.ProductId=p.Id AND sp.IsPrimary),0) SupplierId,
                   COALESCE((SELECT cs.Name FROM dbo.CatalogSupplierProduct sp JOIN dbo.CatalogSupplier cs ON cs.Id=sp.SupplierId WHERE sp.ProductId=p.Id AND sp.IsPrimary),'') SupplierName,
                   image.ObjectKey PictureFileName
            FROM dbo.Product p CROSS JOIN dbo.ShopInstance s
            LEFT JOIN LATERAL (
                SELECT a.ObjectKey
                FROM dbo.ImageAsset a
                WHERE a.OwnerType='Product' AND a.OwnerKey=p.ProductKey
                  AND a.Variant IN ('catalog','detail','thumbnail','gallery','original')
                ORDER BY a.IsPrimary DESC, CASE a.Variant WHEN 'catalog' THEN 0 WHEN 'detail' THEN 1 ELSE 2 END, a.DisplayOrder
                LIMIT 1
            ) image ON TRUE
            WHERE NOT p.Deleted AND (CAST(@supplierId AS bigint) IS NULL OR EXISTS(SELECT 1 FROM dbo.CatalogSupplierProduct sp WHERE sp.ProductId=p.Id AND sp.SupplierId=@supplierId)) AND (CAST(@productId AS integer) IS NULL OR p.Id=@productId) AND (@includeUnpublished OR p.Published) AND (CAST(@published AS boolean) IS NULL OR p.Published=@published) AND (CAST(@category AS text) IS NULL OR trim(p.CatalogTypeName)=@category) AND (CAST(@brand AS text) IS NULL OR trim(p.CatalogBrandName)=@brand) AND (CAST(@tag AS text) IS NULL OR EXISTS(SELECT 1 FROM unnest(p.Tags) t WHERE trim(t)=@tag)) AND (@name IS NULL OR p.Name LIKE @name || '%')
            ORDER BY p.Name, p.Id
            LIMIT @pageSize OFFSET @offset;
            """;
        var normalizedName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        var parameters = new { name = normalizedName, includeUnpublished, published, productId, supplierId, category=string.IsNullOrWhiteSpace(category)?null:category.Trim(), brand=string.IsNullOrWhiteSpace(brand)?null:brand.Trim(), tag=string.IsNullOrWhiteSpace(tag)?null:tag.Trim(), offset = pageIndex * pageSize, pageSize };
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var count = await connection.ExecuteScalarAsync<long>(new CommandDefinition(countSql, parameters, cancellationToken: cancellationToken));
        var items = (await connection.QueryAsync<ShopCatalogItem>(new CommandDefinition(itemsSql, parameters, cancellationToken: cancellationToken))).AsList();
        ApplyFacets(items);
        return new CatalogPage(pageIndex, pageSize, count, items);
    }

    public async Task<ShopCatalogItem?> GetItemAsync(int id, CancellationToken cancellationToken, bool includeUnpublished = false)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await ReadItemAsync(connection, null, id, cancellationToken, includeUnpublished);
    }

    private static async Task<ShopCatalogItem?> ReadItemAsync(NpgsqlConnection connection, NpgsqlTransaction? tx,
        int id, CancellationToken cancellationToken, bool includeUnpublished = true)
    {
        const string sql = """
            SELECT p.Published, s.ShopInstanceKey ShopKey, p.ProductKey, p.Id::int Id, p.Name, COALESCE(p.ShortDescription,p.FullDescription) Description,
                   p.Price, p.StockQuantity AvailableQuantity, LEAST(p.StockQuantity,2147483647)::int AvailableStock,
                   s.InventoryEnabled,
                   0 RestockThreshold, 0 MaxStockThreshold, false OnReorder,
                   p.CatalogBrandId,p.CatalogTypeId,p.CatalogBrandName,p.CatalogTypeName,p.Tags,COALESCE(p.Gtin,'') Barcode,p.VariantConfiguration::text VariantJson,
                   COALESCE((SELECT sp.SupplierId FROM dbo.CatalogSupplierProduct sp WHERE sp.ProductId=p.Id AND sp.IsPrimary),0) SupplierId,
                   COALESCE((SELECT cs.Name FROM dbo.CatalogSupplierProduct sp JOIN dbo.CatalogSupplier cs ON cs.Id=sp.SupplierId WHERE sp.ProductId=p.Id AND sp.IsPrimary),'') SupplierName,
                   image.ObjectKey PictureFileName
            FROM dbo.Product p CROSS JOIN dbo.ShopInstance s
            LEFT JOIN LATERAL (
                SELECT a.ObjectKey FROM dbo.ImageAsset a
                WHERE a.OwnerType='Product' AND a.OwnerKey=p.ProductKey
                ORDER BY a.IsPrimary DESC, CASE a.Variant WHEN 'catalog' THEN 0 WHEN 'detail' THEN 1 ELSE 2 END, a.DisplayOrder
                LIMIT 1
            ) image ON TRUE
            WHERE p.Id=@id AND NOT p.Deleted AND (@includeUnpublished OR p.Published);
            """;
        var item = await connection.QuerySingleOrDefaultAsync<ShopCatalogItem>(new CommandDefinition(sql, new { id, includeUnpublished }, tx, cancellationToken: cancellationToken));
        if (item is not null) ApplyFacets([item]);
        return item;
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
            "SELECT ProductKey FROM dbo.Product WHERE Id=@id AND NOT Deleted;", new { id }, cancellationToken: cancellationToken));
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
            UPDATE dbo.ImageAsset SET IsPrimary=false WHERE OwnerType='Product' AND OwnerKey=@ProductKey AND @variant='catalog';
            DELETE FROM dbo.ImageAsset WHERE OwnerType='Product' AND OwnerKey=@ProductKey AND Variant=@variant;
            INSERT INTO dbo.ImageAsset(OwnerType,OwnerKey,StorageProvider,BucketName,ObjectKey,MimeType,Length,Variant,DisplayOrder,ContentHash,IsPrimary)
            VALUES('Product',@ProductKey,'FileSystem','shop-media',@objectKey,@contentType,@length,@variant,0,@hash,(@variant='catalog'));
            """;
        await using var imageTransaction=await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("SELECT Id FROM dbo.Product WHERE Id=@id FOR UPDATE",new{id},imageTransaction,cancellationToken:cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.ShopDesignActive SET ImageId=NULL,Revision=@revision WHERE Kind='product' AND ProductId=@id",new{id,revision=Guid.NewGuid()},imageTransaction,cancellationToken:cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            identity.ProductKey,
            variant,
            objectKey,
            contentType,
            length = (long)bytes.Length,
            hash
        }, imageTransaction, cancellationToken: cancellationToken));
        await imageTransaction.CommitAsync(cancellationToken);
        return await GetItemAsync(id, cancellationToken, includeUnpublished: true);
    }

    public async Task<ImageFile?> GetImageAsync(int id, CancellationToken cancellationToken, bool includeUnpublished = false)
    {
        if(await ReadDesignProductFileAsync(id,cancellationToken) is {} design)return design;
        const string sql = """
            SELECT a.BucketName,a.ObjectKey,a.MimeType
            FROM dbo.Product p
            CROSS JOIN dbo.ShopInstance s
            JOIN dbo.ImageAsset a ON
                (a.OwnerType='Product' AND a.OwnerKey=p.ProductKey)
                OR (a.OwnerType='Shop' AND a.OwnerKey=s.ShopInstanceKey AND a.Variant NOT IN ('storefront-logo','storefront-cover'))
            WHERE p.Id=@id AND NOT p.Deleted AND (@includeUnpublished OR p.Published)
            ORDER BY CASE WHEN a.OwnerType='Product' THEN 0 ELSE 1 END,
                     a.IsPrimary DESC, CASE a.Variant WHEN 'catalog' THEN 0 WHEN 'detail' THEN 1 WHEN 'thumbnail' THEN 2 ELSE 3 END,
                     a.DisplayOrder LIMIT 1;
            """;
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var image = await connection.QuerySingleOrDefaultAsync<ImageLocation>(new CommandDefinition(sql, new { id }, cancellationToken: cancellationToken));
        if (image is null) return null;
        var path = GetStoragePath(image.BucketName, image.ObjectKey);
        return File.Exists(path) ? new ImageFile(path, image.MimeType) : null;
    }

    private async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            var active = await connection.ExecuteScalarAsync<bool?>(new CommandDefinition("SELECT IsActive FROM dbo.ShopInstance WHERE Id=1;", cancellationToken: cancellationToken));
            if (active == false) throw new BadHttpRequestException("该店铺已被平台停用。", StatusCodes.Status423Locked);
            if(!string.IsNullOrWhiteSpace(_platformRegistry))
            {
                var key=await connection.ExecuteScalarAsync<Guid>(new CommandDefinition("SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1",cancellationToken:cancellationToken));
                try
                {
                    using var client=_clients?.CreateClient("PlatformRegistry")??new HttpClient{Timeout=TimeSpan.FromSeconds(5)};
                    var disabled=await client.GetFromJsonAsync<Guid[]>($"{_platformRegistry}/api/shops/disabled-keys",cancellationToken)
                        ??throw new HttpRequestException("Missing registry state.");
                    if(disabled.Contains(key))throw new BadHttpRequestException("该店铺已被平台停用。",StatusCodes.Status423Locked);
                }
                catch(Exception ex) when(ex is HttpRequestException || ex is TaskCanceledException&&!cancellationToken.IsCancellationRequested)
                {throw new BadHttpRequestException("平台状态暂不可确认，请稍后重试。",StatusCodes.Status503ServiceUnavailable);}
            }
            await ShopProductMetadata.EnsureAsync(connection,cancellationToken);
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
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
            item.CatalogBrand = new CatalogBrand(item.CatalogBrandId, string.IsNullOrWhiteSpace(item.CatalogBrandName)?"本店":item.CatalogBrandName);
            item.CatalogType = new CatalogType(item.CatalogTypeId, string.IsNullOrWhiteSpace(item.CatalogTypeName)?"分店商品":item.CatalogTypeName);
        }
    }

    public static async Task<byte[]> ReadWithLimitAsync(Stream source, CancellationToken cancellationToken, long limit)
    {
        using var destination = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            if (destination.Length + read > limit) throw new InvalidDataException($"Image cannot exceed {limit} bytes.");
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return destination.ToArray();
    }

    public static async Task<byte[]> ReadWithLimitAsync(Stream source, CancellationToken cancellationToken)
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

    public static string? DetectExtension(ReadOnlySpan<byte> bytes)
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


