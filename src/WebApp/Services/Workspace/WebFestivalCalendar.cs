using eShop.Festivals;
namespace eShop.WebApp.Services.Workspace;
public static class WebFestivalCalendar
{
    public static async Task<FestivalDisplay> Read(IHttpClientFactory clients, CancellationToken ct = default)
    {
        try { return await clients.CreateClient("WebPlatform").GetFromJsonAsync<FestivalDisplay>("api/festivals/public", ct) ?? PlatformFestivalRules.Display([], DateTimeOffset.UtcNow); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return PlatformFestivalRules.Display([], DateTimeOffset.UtcNow); }
    }
}
