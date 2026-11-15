using eShop.Shop.API;
using Microsoft.Extensions.Caching.Memory;

namespace eShop.PlatformAdmin.API;

internal static class FeaturedProductEndpoints
{
    internal static void MapFeaturedProducts(this WebApplication app)
    {
        app.MapGet("/api/shops/{id:int}/featured-products", async (int id, int? limit, HttpContext context,
            PlatformAdminRepository repository, FeaturedProductCache featured, CancellationToken ct) =>
        {
            if (id <= 0 || limit is <= 0) return Results.BadRequest();
            if (await PlatformMessageAccess.CheckAsync(context) is { } denied) return denied;
            if (!(await repository.GetShopOwnershipAsync(id, ct)).Active) return Results.NotFound();
            context.Response.Headers.CacheControl = "private, no-store";
            try
            {
                var products = await featured.GetAsync(id, ct);
                return Results.Ok(products.Take(Math.Min(limit ?? 6, 6)));
            }
            catch (ShopRegistrationException error)
            {
                return Results.Problem(error.Message, statusCode: error.StatusCode);
            }
            catch (BadHttpRequestException error)
            {
                return Results.Problem("该店铺暂不可访问。", statusCode: error.StatusCode);
            }
        }).RequireAuthorization("ShopApplicant");
    }
}

internal sealed class FeaturedProductCache(HostedShopRuntime runtime) : IDisposable
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 2048 });
    private readonly SemaphoreSlim[] _stripes = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    internal async Task<StoreFeaturedProduct[]> GetAsync(int shopId, CancellationToken ct)
    {
        if (_cache.TryGetValue<StoreFeaturedProduct[]>(shopId, out var cached) && cached is not null) return cached;

        var gate = _stripes[shopId % _stripes.Length];
        await gate.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue<StoreFeaturedProduct[]>(shopId, out cached) && cached is not null) return cached;
            var catalog = await runtime.OpenAsync(shopId, ct);
            var products = await catalog.GetFeaturedProductsAsync(shopId, ct);
            _cache.Set(shopId, products, new MemoryCacheEntryOptions
            {
                Size = 1,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60)
            });
            return products;
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        _cache.Dispose();
        foreach (var gate in _stripes) gate.Dispose();
    }
}
