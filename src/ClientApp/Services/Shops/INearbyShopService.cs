namespace eShop.ClientApp.Services.Shops;

public enum NearbySort
{
    Distance,
    Rating
}

public sealed record NearbyShop(
    int Id,
    string Name,
    string CategoryName,
    string Address,
    double Latitude,
    double Longitude,
    int DistanceMeters,
    decimal? Rating,
    bool IsOpen,
    int DeliveryRadiusMeters,
    bool SupportsPickup,
    string? CoverImageUrl, string? Phone = null, string? WeChatId = null, string? WeChatQrUrl = null, string? BusinessHoursMessage = null,DateTime? OpenedOnUtc=null);

public sealed record NearbyShopPage(int Total, NearbyShop[] Items);

public interface INearbyShopService
{
    Task<NearbyShopPage> GetNearbyAsync(
        double latitude,
        double longitude,
        int radiusMeters,
        string? category,
        NearbySort sort,
        int take,
        int skip,
        CancellationToken cancellationToken, bool publicListing = false);
}
