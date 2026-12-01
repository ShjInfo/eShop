using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using eShop.Festivals;

namespace eShop.ClientApp.Services.Shops;
public static class FestivalThemeState
{
    private static FestivalDisplay _current;
    public static FestivalDisplay Current => _current is null ? null : PlatformFestivalRules.Display(_current.Festival is {} item ? [item] : [], DateTimeOffset.UtcNow);
    public static event EventHandler Changed;
    internal static void Apply(FestivalDisplay value) { _current = value; Changed?.Invoke(null, EventArgs.Empty); }
}
public sealed partial class ShopRegistrationService
{
    public async Task<StreetCalendarMonth> GetStreetCalendarAsync(int year,int month,CancellationToken ct)
    {
        using var response=await client.GetAsync(PublicUrl($"api/festivals/calendar?year={year}&month={month}"),ct);response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(FestivalJsonContext.Default.StreetCalendarMonth,ct)??throw new InvalidOperationException("节日日历暂不可用。");
    }
    public async Task<FestivalDisplay> GetPlatformFestivalAsync(CancellationToken ct)
    {
        using var response = await client.GetAsync(PublicUrl("api/festivals/public"), ct); response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync(FestivalJsonContext.Default.FestivalDisplay, ct) ?? PlatformFestivalRules.Display([], DateTimeOffset.UtcNow);
        FestivalThemeState.Apply(result); return result;
    }
    public Task<FestivalEditor[]> GetFestivalEditorsAsync(CancellationToken ct) => SendAsync(HttpMethod.Get, "", null, FestivalJsonContext.Default.FestivalEditorArray, ct, "api/platform/festivals");
    public Task<FestivalEditor> SaveFestivalAsync(SavePlatformFestival request, CancellationToken ct) => SendAsync(HttpMethod.Put, $"/{request.Draft.Id}", JsonContent.Create(request, FestivalJsonContext.Default.SavePlatformFestival), FestivalJsonContext.Default.FestivalEditor, ct, "api/platform/festivals");
}
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FestivalDisplay))]
[JsonSerializable(typeof(StreetCalendarMonth))]
[JsonSerializable(typeof(FestivalEditor[]))]
[JsonSerializable(typeof(SavePlatformFestival))]
internal partial class FestivalJsonContext : JsonSerializerContext;
