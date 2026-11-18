using System.Net.Http.Json;

namespace eShop.Ordering.API.Application.Commands;

public interface IProductSaleValidator
{
    Task<bool> CanSellAsync(IEnumerable<int> productIds, CancellationToken ct);
}

public sealed class ProductSaleValidator(HttpClient client) : IProductSaleValidator
{
    public async Task<bool> CanSellAsync(IEnumerable<int> productIds, CancellationToken ct)
    {
        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0) return false;
        var query = string.Join("&", ids.Select(id => $"ids={id}"));
        var items = await client.GetFromJsonAsync<List<SaleItem>>($"/api/catalog/items/by?{query}&api-version=1.0", ct);
        var now = DateTime.UtcNow;
        return items is not null && ids.All(id => items.Any(item => item.Id == id && item.IsAvailable
            && (!item.AvailableFrom.HasValue || item.AvailableFrom <= now)
            && (!item.AvailableUntil.HasValue || item.AvailableUntil > now)));
    }
    public sealed record SaleItem(int Id, bool IsAvailable, DateTime? AvailableFrom, DateTime? AvailableUntil);
}
