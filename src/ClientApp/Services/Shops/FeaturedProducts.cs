#nullable enable

namespace eShop.ClientApp.Services.Shops;

public sealed record FeaturedProduct(int Id, string Name, decimal Price, string Currency, string ImageUrl);

public interface IFeaturedProductService
{
    Task<FeaturedProduct[]> GetFeaturedAsync(int shopId, CancellationToken ct);
    Task<byte[]?> GetFeaturedPhotoAsync(int shopId, FeaturedProduct product, CancellationToken ct);
}

public sealed partial class ShopRegistrationService : IFeaturedProductService
{
    public Task<FeaturedProduct[]> GetFeaturedAsync(int shopId, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "?limit=6", null, FeaturedProductJsonContext.Default.FeaturedProductArray,
            ct, $"api/shops/{shopId}/featured-products");

    public async Task<byte[]?> GetFeaturedPhotoAsync(int shopId, FeaturedProduct product, CancellationToken ct)
    {
        if (product.ImageUrl != $"/platform-admin-api/api/hosted-shops/{shopId}/api/catalog/items/{product.Id}/pic") return null;
        return await GetStoreProductPhotoAsync(shopId, product.Id, false, ct);
    }
}
