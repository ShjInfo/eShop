using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace eShop.ClientApp.Services.Shops;

public sealed record ShopLocationSettings(Guid ApplicationId, string Location, double? Latitude, double? Longitude, long Revision);
public interface IShopLocationService
{
    Task<ShopLocationSettings> GetShopLocationAsync(int shop, CancellationToken ct);
    Task<ShopLocationSettings> SaveShopLocationAsync(int shop, ShopLocationSettings input, CancellationToken ct);
    string LocationMapUrl(double? latitude, double? longitude);
}
public sealed partial class ShopRegistrationService : IShopLocationService
{
    public Task<ShopLocationSettings> GetShopLocationAsync(int shop, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "", null, ShopLocationJsonContext.Default.ShopLocationSettings, ct, $"api/shops/{shop}/location/settings", shopOperation: true);
    public Task<ShopLocationSettings> SaveShopLocationAsync(int shop, ShopLocationSettings input, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, "", JsonContent.Create(input, ShopLocationJsonContext.Default.ShopLocationSettings),
            ShopLocationJsonContext.Default.ShopLocationSettings, ct, $"api/shops/{shop}/location/settings", shopOperation: true);
    public string LocationMapUrl(double? latitude, double? longitude) => PublicUrl("shop-location.html") +
        (latitude.HasValue && longitude.HasValue ? FormattableString.Invariant($"?lat={latitude:R}&lng={longitude:R}") : "");
}
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ShopLocationSettings))]
internal partial class ShopLocationJsonContext : JsonSerializerContext;
