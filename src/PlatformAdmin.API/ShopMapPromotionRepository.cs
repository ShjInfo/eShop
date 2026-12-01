using System.Text.Json;
using Dapper;

namespace eShop.Shop.API;

public sealed record ShopMapPromotion(int ProductId, string ProductName, string Title, DateTimeOffset EndsAt, bool HasImage, string Description = "");
public sealed record MapPromotionProduct(int ProductId,string ProductName,DateTimeOffset StartsAt,DateTimeOffset EndsAt,bool HasImage,bool IsPercentage=false,decimal Discount=0);

public sealed partial class ShopCatalogRepository
{
    private sealed record MapOfferRow(int ProductId, string ProductName, string OfferJson, bool HasImage);
    public async Task<ShopMapPromotion?> ReadMapPromotionAsync(int? productId, CancellationToken ct)
    {
        var now=DateTimeOffset.UtcNow;
        var product=(await ReadMapPromotionProductsAsync(productId,ct)).FirstOrDefault(p=>p.StartsAt<=now && now<p.EndsAt);
        return product is null ? null : new(product.ProductId,product.ProductName,"限时优惠",product.EndsAt,product.HasImage);
    }
    public async Task<MapPromotionProduct[]> ReadMapPromotionProductsAsync(int? productId,CancellationToken ct)
    {
        await using var db = await OpenConnectionAsync(ct);
        var rows = await db.QueryAsync<MapOfferRow>(new CommandDefinition("""
            SELECT p.Id::int ProductId,p.Name ProductName,(p.VariantConfiguration->'Offer')::text OfferJson,
                EXISTS(SELECT 1 FROM dbo.ImageAsset i WHERE i.OwnerType='Product' AND i.OwnerKey=p.ProductKey
                    AND i.MimeType IN ('image/jpeg','image/png','image/webp')) HasImage
            FROM dbo.Product p WHERE p.Published AND NOT p.Deleted
                AND (CAST(@productId AS int) IS NULL OR p.Id=@productId)
                AND p.VariantConfiguration->'Offer' IS NOT NULL
                AND p.VariantConfiguration->'Offer' <> 'null'::jsonb
            ORDER BY p.Id
            """, new { productId }, cancellationToken: ct));
        var now = DateTimeOffset.UtcNow;
        var products=new List<MapPromotionProduct>();
        foreach (var row in rows)
        {
            ShopProductOffer? offer;
            try { offer = JsonSerializer.Deserialize<ShopProductOffer>(row.OfferJson); }
            catch (JsonException) { continue; }
            if (offer is null || offer.Discount<=0 || offer.IsPercentage && offer.Discount>100 || offer.StartsAt>=offer.EndsAt || offer.EndsAt<=now) continue;
            products.Add(new(row.ProductId,row.ProductName,offer.StartsAt,offer.EndsAt,row.HasImage,offer.IsPercentage,offer.Discount));
            if(products.Count>=200)break;
        }
        return products.ToArray();
    }
    internal static bool MapOfferActive(ShopProductOffer? offer, DateTimeOffset now) =>
        offer is { Discount: > 0 } && (!offer.IsPercentage || offer.Discount <= 100) && offer.StartsAt <= now && now < offer.EndsAt;

    public async Task<ImageFile?> ReadMapPromotionImageAsync(int productId, CancellationToken ct)
    {
        if (await ReadMapPromotionAsync(productId, ct) is not { HasImage: true }) return null;
        await using var db = await OpenConnectionAsync(ct);
        var image = await db.QuerySingleOrDefaultAsync<ImageLocation>(new CommandDefinition("""
            SELECT i.BucketName,i.ObjectKey,i.MimeType FROM dbo.Product p JOIN dbo.ImageAsset i
                ON i.OwnerType='Product' AND i.OwnerKey=p.ProductKey
            WHERE p.Id=@productId AND p.Published AND NOT p.Deleted AND i.MimeType IN ('image/jpeg','image/png','image/webp')
            ORDER BY i.IsPrimary DESC,i.DisplayOrder,i.ObjectKey LIMIT 1
            """, new { productId }, cancellationToken: ct));
        if (image is null) return null;
        var path = GetStoragePath(image.BucketName, image.ObjectKey);
        return File.Exists(path) ? new(path, image.MimeType) : null;
    }
}
