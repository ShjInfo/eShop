using Dapper;

namespace eShop.Shop.API;

internal sealed record StoreFeaturedProduct(int Id, string Name, decimal Price, string Currency, string ImageUrl);

public sealed partial class ShopCatalogRepository
{
    private sealed record FeaturedRow(int Id, string Name, decimal Price, string Currency, string Bucket, string ObjectKey);

    internal async Task<StoreFeaturedProduct[]> GetFeaturedProductsAsync(int shopId, CancellationToken ct)
    {
        const string sql = """
            WITH sales AS (
                SELECT item.productid, sum(item.quantity) AS units
                FROM dbo.shoporderitem item JOIN dbo.shoporder o ON o.id=item.shoporderid
                WHERE item.productid IS NOT NULL AND o.orderstatus IN (2,3) AND o.paymentstatus=1
                GROUP BY item.productid
            )
            SELECT p.id::int AS "Id",p.name AS "Name",p.price AS "Price",s.defaultcurrencycode AS "Currency",
                   picture.bucketname AS "Bucket",picture.objectkey AS "ObjectKey"
            FROM dbo.product p CROSS JOIN dbo.shopinstance s
            JOIN LATERAL (
                SELECT a.bucketname,a.objectkey FROM dbo.imageasset a
                WHERE a.ownertype='Product' AND a.ownerkey=p.productkey
                    AND a.mimetype IN ('image/jpeg','image/png','image/webp')
                ORDER BY a.isprimary DESC, CASE a.variant WHEN 'catalog' THEN 0 WHEN 'detail' THEN 1
                    WHEN 'thumbnail' THEN 2 ELSE 3 END, a.displayorder, a.id LIMIT 1
            ) picture ON true
            LEFT JOIN sales ON sales.productid=p.id
            WHERE s.id=1 AND s.isactive AND p.published AND NOT p.deleted
                AND (NOT p.trackinventory OR
                    CASE WHEN s.inventoryenabled THEN EXISTS (
                        SELECT 1 FROM dbo.InventoryBalance b
                        WHERE b.ProductId=p.id AND b.QuantityAvailable>0
                    ) ELSE p.stockquantity>0 END)
            ORDER BY (p.tags && ARRAY['推荐','featured']::text[]) DESC, COALESCE(sales.units,0) DESC,
                     p.updatedonutc DESC, p.id
            LIMIT 24
            """;
        await using var db = await OpenConnectionAsync(ct);
        var candidates = await db.QueryAsync<FeaturedRow>(new CommandDefinition(sql, cancellationToken: ct));
        return candidates.Where(r => File.Exists(GetStoragePath(r.Bucket, r.ObjectKey))).Take(6)
            .Select(r => new StoreFeaturedProduct(r.Id, r.Name, r.Price, r.Currency,
                $"/platform-admin-api/api/hosted-shops/{shopId}/api/catalog/items/{r.Id}/pic")).ToArray();
    }
}
