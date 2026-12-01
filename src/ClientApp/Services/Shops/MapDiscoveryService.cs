using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace eShop.ClientApp.Services.Shops;

public sealed record MapDiscoveryProduct(bool DailyDeal,bool Lottery,bool NewOrSpecial,int Id=0,string Name="",decimal Price=0,bool HasImage=false,Guid? ImageKey=null);
public sealed record MapShopDiscovery(MapDiscoveryProduct[] Items){public MapDiscoveryProduct[] Featured{get;init;}=[];public string CurrencyCode{get;init;}="";}
public interface IMapDiscoveryService
{
    Task<eShop.Community.CommunityWeather> GetCommunityWeatherAsync(Guid id,CancellationToken ct)=>Task.FromResult(new eShop.Community.CommunityWeather(false,"天气服务尚未配置。"));
    Task<eShop.Festivals.StreetCalendarMonth> GetStreetCalendarAsync(int year,int month,CancellationToken ct)=>throw new InvalidOperationException("节日日历暂不可用。");
    Task<MapPlatformCommunity[]> GetAdjacentCommunitiesAsync(double latitude,double longitude,CancellationToken ct)=>throw new InvalidOperationException("平台小区暂不可用。");
    Task<eShop.Festivals.FestivalDisplay> GetPlatformFestivalAsync(CancellationToken ct)=>Task.FromResult(eShop.Festivals.PlatformFestivalRules.Display([],DateTimeOffset.UtcNow));
    Task<MapPlatformCommunity?> GetNearestCommunityAsync(double latitude,double longitude,CancellationToken ct)=>Task.FromResult<MapPlatformCommunity?>(null);
    Task<NearbyShopPage?> SearchMapShopsAsync(double latitude,double longitude,int radius,string search,int take,int skip,CancellationToken ct)=>Task.FromResult<NearbyShopPage?>(null);
    Task<string?> GetMapIntroductionAsync(int shop,CancellationToken ct)=>Task.FromResult<string?>(null);
    Task<MapShopDiscovery> GetMapDiscoveryAsync(int shop,CancellationToken ct);
}
public sealed partial class ShopRegistrationService : IMapDiscoveryService
{
    public async Task<eShop.Community.CommunityWeather> GetCommunityWeatherAsync(Guid id,CancellationToken ct)
    {
        using var response=await client.GetAsync(PublicUrl($"api/community-captains/{id}/weather/public"),ct);response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(MapDiscoveryJsonContext.Default.CommunityWeather,ct)??new(false,"天气暂不可用。");
    }
    public async Task<MapPlatformCommunity[]> GetAdjacentCommunitiesAsync(double latitude,double longitude,CancellationToken ct)
    {
        using var response=await client.GetAsync(PublicUrl(FormattableString.Invariant($"api/community-captains/adjacent/public?lat={latitude:R}&lng={longitude:R}")),ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(MapDiscoveryJsonContext.Default.MapPlatformCommunityArray,ct)??[];
    }
    public async Task<MapPlatformCommunity?> GetNearestCommunityAsync(double latitude,double longitude,CancellationToken ct)
    {
        using var response=await client.GetAsync(PublicUrl(FormattableString.Invariant($"api/community-captains/nearest/public?lat={latitude:R}&lng={longitude:R}")),ct);
        if(response.StatusCode==System.Net.HttpStatusCode.NoContent)return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(MapDiscoveryJsonContext.Default.MapPlatformCommunity,ct);
    }
    public async Task<NearbyShopPage?> SearchMapShopsAsync(double latitude,double longitude,int radius,string search,int take,int skip,CancellationToken ct)
    {
        using var response=await client.GetAsync(PublicUrl(FormattableString.Invariant($"api/shops/nearby/public?lat={latitude:R}&lng={longitude:R}&radiusMeters={radius}&take={take}&skip={skip}&q={Uri.EscapeDataString(search)}")),ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.NearbyShopPage,ct);
    }
    public async Task<string?> GetMapIntroductionAsync(int shop,CancellationToken ct){
        using var response=await client.GetAsync(PublicUrl($"api/public/cards/shops/{shop}"),ct);if(!response.IsSuccessStatusCode)return null;
        using var document=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return document.RootElement.TryGetProperty("introduction",out var text)&&text.ValueKind==JsonValueKind.String?text.GetString():null;
    }
    public async Task<MapShopDiscovery> GetMapDiscoveryAsync(int shop,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,PublicUrl($"api/shops/{shop}/local-discovery"));
        using var response=await client.SendAsync(request,ct);
        if(!response.IsSuccessStatusCode)throw new InvalidOperationException("店铺活动暂时无法读取。");
        return await response.Content.ReadFromJsonAsync(MapDiscoveryJsonContext.Default.MapShopDiscovery,ct)
            ??throw new InvalidOperationException("店铺活动暂时无法读取。");
    }
}
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(MapShopDiscovery))]
[JsonSerializable(typeof(MapPlatformCommunity))]
[JsonSerializable(typeof(MapPlatformCommunity[]))]
[JsonSerializable(typeof(eShop.Community.CommunityWeather))]
internal partial class MapDiscoveryJsonContext:JsonSerializerContext;

public sealed record MapPlatformCommunity(Guid Id,string Name,double Latitude,double Longitude,int DistanceMeters);
