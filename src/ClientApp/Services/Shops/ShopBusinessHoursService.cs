using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace eShop.ClientApp.Services.Shops;

// HTTP contracts only. The shared platform backend owns validation and the business clock.
public sealed record ShopBusinessPeriod(string Start, string End);
public sealed record ShopBusinessDay(int DayOfWeek, ShopBusinessPeriod[] Periods);
public sealed record ShopBusinessException(DateOnly Date, ShopBusinessPeriod[] Periods);
public sealed record ShopBusinessHoursSettings(bool Enabled, string TimeZoneId, ShopBusinessDay[] Weekly,
    ShopBusinessException[] Exceptions, long Revision = 0);

public interface IShopBusinessHoursService
{
    Task<ShopBusinessHoursSettings> GetBusinessHoursAsync(int shopId, CancellationToken ct);
    Task<ShopBusinessHoursSettings> SaveBusinessHoursAsync(int shopId, ShopBusinessHoursSettings settings, CancellationToken ct);
}

public sealed partial class ShopRegistrationService : IShopBusinessHoursService
{
    public Task<ShopBusinessHoursSettings> GetBusinessHoursAsync(int shopId, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "", null, BusinessHoursJsonContext.Default.ShopBusinessHoursSettings, ct,
            $"api/shops/{shopId}/business-hours/settings", shopOperation: true);

    public Task<ShopBusinessHoursSettings> SaveBusinessHoursAsync(int shopId, ShopBusinessHoursSettings settings, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, "", JsonContent.Create(settings, BusinessHoursJsonContext.Default.ShopBusinessHoursSettings),
            BusinessHoursJsonContext.Default.ShopBusinessHoursSettings, ct, $"api/shops/{shopId}/business-hours/settings", shopOperation: true);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ShopBusinessHoursSettings))]
internal partial class BusinessHoursJsonContext : JsonSerializerContext;
