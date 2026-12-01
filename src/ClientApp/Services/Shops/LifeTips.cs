using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using eShop.LifeTips;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    public async Task<LifeTip[]> GetTodayLifeTipsAsync(CancellationToken ct)
    {
        using var response = await client.GetAsync(PublicUrl("api/life-tips/today"), ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(LifeTipsJson.Default.LifeTipArray, ct) ?? [];
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(LifeTip[]))]
internal sealed partial class LifeTipsJson : JsonSerializerContext;
