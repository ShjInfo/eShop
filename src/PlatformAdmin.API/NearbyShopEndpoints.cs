using System.Globalization;
using eShop.Nearby;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public static class NearbyShopEndpoints
{
    public static void MapNearbyShops(this WebApplication app)
    {
        app.MapGet("/api/shops/nearby", (HttpContext context, PlatformAdminRepository repository, CancellationToken ct) =>
            QueryAsync(context, repository, publicListing: false, ct))
            .RequireAuthorization("ShopApplicant").WithMetadata(new Quota("nearby"));
        app.MapGet("/api/shops/nearby/public", (HttpContext context, PlatformAdminRepository repository, CancellationToken ct) =>
            QueryAsync(context, repository, publicListing: true, ct))
            .AllowAnonymous().RequireRateLimiting("public-nearby");
    }

    private static async Task<IResult> QueryAsync(HttpContext context, PlatformAdminRepository repository,
        bool publicListing, CancellationToken ct)
    {
        var query = context.Request.Query;
        if (!TryCoordinate("lat", 90, out var lat) || !TryCoordinate("lng", 180, out var lng)
            || !TryInteger("radiusMeters", NearbyRadius.Default, out var radius) || !NearbyRadius.Options.Contains(radius)
            || !TryInteger("categoryId", 0, out var category) || (category <= 0 && !string.IsNullOrEmpty(query["categoryId"]))
            || !TryInteger("take", 20, out var take) || take is < 1 or > 100
            || !TryInteger("skip", 0, out var skip) || skip < 0)
            return Results.BadRequest("附近店铺查询参数无效。");

        var sort = query.TryGetValue("sort", out var value) ? value.ToString() : "distance";
        if (sort is not ("distance" or "rating"))
            return Results.BadRequest("排序方式须为 distance 或 rating。");
        if (!publicListing && !context.Items.ContainsKey(typeof(QuotaMiddleware)) &&
            await PlatformMessageAccess.CheckAsync(context) is { } denied) return denied;
        context.Response.Headers.CacheControl = "no-store";
        var page = await repository.GetNearbyShopsAsync(lat, lng, radius,
            category == 0 ? null : category, sort == "rating", take, skip, ct);
        if (publicListing)
            page = page with { Items = page.Items.Select(shop => shop with
                { Phone = null, WeChatId = null, WeChatQrUrl = null }).ToArray() };
        return Results.Ok(page);

        bool TryCoordinate(string key, int limit, out double number) =>
            double.TryParse(query[key], NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            && double.IsFinite(number) && Math.Abs(number) <= limit;

        bool TryInteger(string key, int fallback, out int number)
        {
            number = fallback;
            return !query.TryGetValue(key, out var raw) || (key == "categoryId" && raw.Count == 1 && raw[0] == "")
                || int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        }
    }
}

public sealed record NearbyShopPage(int Total, NearbyShopEntry[] Items);

public sealed record NearbyShopEntry(int Id, string Name, string CategoryName, string Address,
    double Latitude, double Longitude, int DistanceMeters, decimal? Rating, bool IsOpen,
    int DeliveryRadiusMeters, bool SupportsPickup, string? CoverImageUrl,
    string? Phone = null, string? WeChatId = null, string? WeChatQrUrl = null);

public sealed partial class PlatformAdminRepository
{
    public async Task<NearbyShopPage> GetNearbyShopsAsync(double latitude, double longitude, int radiusMeters,
        int? categoryId, bool byRating, int take, int skip, CancellationToken ct)
    {
        const string sql = """
            WITH latest AS (
                SELECT DISTINCT ON (ShopId) ShopId, Status, HostingMode, Latitude, Longitude
                FROM dbo.ShopApplication WHERE ShopId IS NOT NULL
                ORDER BY ShopId,CreatedOnUtc DESC,Id DESC
            )
            SELECT s.Id,s.Name,COALESCE(NULLIF(c.Name,''),'分类信息缺失') CategoryName,
                COALESCE(NULLIF(TRIM(CONCAT(a.City,' ',a.Address1,' ',a.Address2)),''),'地址未填写') Address,
                l.Latitude,l.Longitude,0 DistanceMeters,s.Rating,s.IsOpen,s.DeliveryRadiusMeters,s.SupportsPickup,
                CASE WHEN s.CoverImageUrl='/platform-admin-api/api/shops/' || s.Id || '/cover'
                     THEN s.CoverImageUrl END CoverImageUrl,
                CASE WHEN s.showphone THEN s.phone END Phone,
                CASE WHEN s.showwechat THEN s.wechatid END WeChatId,
                CASE WHEN s.showwechat AND s.wechatqr IS NOT NULL
                    THEN '/platform-admin-api/api/shops/'||s.id||'/contact/qr' END WeChatQrUrl
            FROM dbo.Shop s
            JOIN latest l ON l.ShopId=s.Id AND l.Status=2 AND l.HostingMode='platform'
            JOIN dbo.Person p ON p.Id=s.OwnerId AND p.Active AND NOT p.Deleted
            LEFT JOIN dbo.ShopCategory c ON c.Id=s.ShopCategoryId
            LEFT JOIN dbo.Address a ON a.Id=s.AddressId
            WHERE NOT s.IsDisabled AND s.DatabaseProvisioningStatus=2
                AND (@categoryId IS NULL OR s.ShopCategoryId=@categoryId)
                AND l.Latitude BETWEEN -90 AND 90 AND l.Longitude BETWEEN -180 AND 180
                AND (l.Latitude <> 0 OR l.Longitude <> 0);
            """;
        await using var db = new NpgsqlConnection(_connectionString);
        var rows = await db.QueryAsync<NearbyShopEntry>(new CommandDefinition(sql, new { categoryId }, cancellationToken: ct));
        var within = rows.Select(shop => (Shop: shop, Distance: Distance(latitude, longitude, shop.Latitude, shop.Longitude)))
            .Where(item => item.Distance <= radiusMeters).ToArray();
        var ordered = byRating
            ? within.OrderByDescending(item => item.Shop.Rating).ThenBy(item => item.Distance)
            : within.OrderBy(item => item.Distance);
        return new(within.Length, ordered.ThenBy(item => item.Shop.Id).Skip(skip).Take(take)
            .Select(item => item.Shop with { DistanceMeters = (int)Math.Round(item.Distance) }).ToArray());
    }

    private static double Distance(double lat, double lng, double otherLat, double otherLng)
    {
        const double radians = Math.PI / 180;
        var deltaLat = Math.Sin((otherLat - lat) * radians / 2);
        var deltaLng = Math.Sin((otherLng - lng) * radians / 2);
        var haversine = deltaLat * deltaLat
            + Math.Cos(lat * radians) * Math.Cos(otherLat * radians) * deltaLng * deltaLng;
        return 12_742_000 * Math.Asin(Math.Sqrt(Math.Clamp(haversine, 0, 1)));
    }
}
