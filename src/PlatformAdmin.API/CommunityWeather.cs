using System.Globalization;
using System.Net;
using System.Text.Json;
using eShop.Community;
using Microsoft.Extensions.Caching.Memory;

namespace eShop.PlatformAdmin.API;

public sealed class QWeatherService(IConfiguration configuration,IHttpClientFactory clients,IMemoryCache cache,WeatherConfigurationStore? settings=null)
{
    private readonly SemaphoreSlim _gate=new(1,1);
    internal static bool ValidHost(string host)=>Uri.TryCreate("https://"+host,UriKind.Absolute,out var uri)&&string.Equals(host,uri.Host,StringComparison.OrdinalIgnoreCase)&&uri.Host.EndsWith(".qweatherapi.com",StringComparison.OrdinalIgnoreCase)&&uri.IsDefaultPort&&uri.AbsolutePath=="/"&&uri.Query.Length==0&&uri.Fragment.Length==0&&uri.UserInfo.Length==0;
    public async Task<CommunityWeather> Read(NearestPlatformCommunity community,CancellationToken ct)
    {
        QWeatherCredentials credentials;
        try{credentials=settings is null?WeatherConfigurationStore.EnvironmentCredentials(configuration):await settings.Active(ct);}
        catch(InvalidOperationException){return new(false,"天气配置待管理员核对。");}
        if(!credentials.Enabled)return new(false,"天气服务已停用。");
        if(!credentials.Complete)return new(false,"天气服务尚未配置。");
        var key=FormattableString.Invariant($"qweather:{credentials.Version}:{community.Id}:{community.Latitude:R}:{community.Longitude:R}");
        if(cache.TryGetValue<CommunityWeather>(key,out var hit)&&hit is not null)return hit with{Cached=hit.Available};
        await _gate.WaitAsync(ct);
        try
        {
            if(cache.TryGetValue<CommunityWeather>(key,out hit)&&hit is not null)return hit with{Cached=hit.Available};
            var result=await Fetch(credentials,community,false,ct);
            cache.Set(key,result,new MemoryCacheEntryOptions{AbsoluteExpirationRelativeToNow=result.Available?TimeSpan.FromMinutes(5):TimeSpan.FromMinutes(1),Size=1});
            return result;
        }
        finally{_gate.Release();}
    }
    internal Task<CommunityWeather> Test(QWeatherCredentials credentials,NearestPlatformCommunity community,CancellationToken ct)=>Fetch(credentials,community,true,ct);
    private async Task<CommunityWeather> Fetch(QWeatherCredentials credentials,NearestPlatformCommunity community,bool diagnostics,CancellationToken ct)
    {
        try
        {
            // Only a published platform community centre is sent to the provider, never customer GPS.
            var path=FormattableString.Invariant($"https://{credentials.ApiHost}/weather/v1/current/{community.Latitude:F2}/{community.Longitude:F2}?lang=zh");
            using var request=new HttpRequestMessage(HttpMethod.Get,path);
            request.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",QWeatherJwtProvider.Create(credentials.PrivateKeyPem,credentials.DeveloperId,credentials.ProjectId,credentials.CredentialId,DateTimeOffset.UtcNow));
            using var response=await clients.CreateClient("QWeather").SendAsync(request,ct);
            if(!response.IsSuccessStatusCode)return new(false,diagnostics?$"和风天气返回HTTP {(int)response.StatusCode}。请核对JWT标识、公钥、接口权限及服务额度。":"天气暂不可用，请稍后重试。");
            var body=await response.Content.ReadAsByteArrayAsync(ct);if(body.Length>128*1024)return new(false,"天气返回资料过大，请稍后重试。");
            using var json=JsonDocument.Parse(body);return Parse(json.RootElement,DateTimeOffset.UtcNow);
        }
        catch(Exception error)when(error is HttpRequestException or JsonException or TaskCanceledException or FormatException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Org.BouncyCastle.Security.SecurityUtilityException)
        {if(ct.IsCancellationRequested)throw;return new(false,diagnostics?"连接测试失败，请检查JWT私钥、API Host、服务器时间及网络后重试。":"天气暂不可用，请稍后重试。");}
    }
    internal static CommunityWeather Parse(JsonElement root,DateTimeOffset now)
    {
        if(root.ValueKind!=JsonValueKind.Object)return new(false,"天气资料暂不可用。");
        if(root.TryGetProperty("validTime",out _))return ParseCurrent(root,now);
        static string Text(JsonElement item,string name)=>item.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()??"":"";
        if(Text(root,"code")!="200"||!root.TryGetProperty("now",out var weather)||!DateTimeOffset.TryParse(Text(weather,"obsTime"),CultureInfo.InvariantCulture,DateTimeStyles.None,out var observed)||observed>now.AddMinutes(10)||observed<now.AddHours(-3))return new(false,"天气资料暂未更新。");
        var temperature=Text(weather,"temp");var description=Text(weather,"text");var icon=Text(weather,"icon");
        if(!decimal.TryParse(temperature,NumberStyles.Number,CultureInfo.InvariantCulture,out var degrees)||degrees is < -100 or > 70||description.Length is 0 or >40||icon.Length>6)return new(false,"天气资料暂不可用。");
        var attribution=new List<string>{"和风天气"};
        if(root.TryGetProperty("refer",out var refer))foreach(var field in new[]{"sources","license"})if(refer.TryGetProperty(field,out var entries)&&entries.ValueKind==JsonValueKind.Array)foreach(var value in entries.EnumerateArray())if(value.ValueKind==JsonValueKind.String&&value.GetString() is {} text)attribution.Add(text);
        return new(true,"",description,temperature,icon,Text(weather,"feelsLike"),Text(weather,"windDir")+" "+Text(weather,"windScale")+"级",Text(weather,"humidity"),observed,false,attribution.Distinct().ToArray());
    }
    private static CommunityWeather ParseCurrent(JsonElement root,DateTimeOffset now)
    {
        static string Text(JsonElement item,string name)=>item.ValueKind==JsonValueKind.Object&&item.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()??"":"";
        static decimal? Number(JsonElement item,string name)=>item.ValueKind==JsonValueKind.Object&&item.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.Number&&value.TryGetDecimal(out var number)?number:null;
        static JsonElement Object(JsonElement item,string name)=>item.ValueKind==JsonValueKind.Object&&item.TryGetProperty(name,out var value)?value:default;
        if(!DateTimeOffset.TryParse(Text(root,"validTime"),CultureInfo.InvariantCulture,DateTimeStyles.None,out var observed)||observed>now.AddMinutes(10)||observed<now.AddHours(-3))return new(false,"天气资料暂未更新。");
        var temperature=Object(root,"temperature");var degrees=Number(temperature,"value");var condition=Object(root,"condition");var text=Text(condition,"text");var icon=Text(condition,"code");
        if(degrees is null or < -100 or > 70||Text(temperature,"unit")!="°C"||text.Length is 0 or >40||icon.Length>6)return new(false,"天气资料暂不可用。");
        var humidity=Number(root,"humidity");var wind=Object(root,"wind");var compass=Text(Object(wind,"direction"),"compass");
        var direction=compass switch{"n"=>"北风","nne"=>"北东北风","ne"=>"东北风","ene"=>"东东北风","e"=>"东风","ese"=>"东东南风","se"=>"东南风","sse"=>"南东南风","s"=>"南风","ssw"=>"南西南风","sw"=>"西南风","wsw"=>"西西南风","w"=>"西风","wnw"=>"西西北风","nw"=>"西北风","nnw"=>"北西北风","none"=>"无风","vrb"=>"风向不定",_=>""};
        string Display(decimal? value)=>value?.ToString("0.#",CultureInfo.InvariantCulture)??"—";
        var attribution=new List<string>{"和风天气"};var metadata=Object(root,"metadata");if(metadata.ValueKind==JsonValueKind.Object&&metadata.TryGetProperty("attributions",out var entries)&&entries.ValueKind==JsonValueKind.Array)foreach(var item in entries.EnumerateArray())if(item.ValueKind==JsonValueKind.String&&item.GetString() is {} source)attribution.Add(source);
        return new(true,"",text,Display(degrees),icon,Display(Number(Object(root,"feelsLike"),"value")),direction+" "+Display(Number(wind,"scale"))+"级",humidity is >=0 and <=1?Display(humidity*100):"—",observed,false,attribution.Distinct().ToArray());
    }
}

public static class CommunityWeatherEndpoints
{
    public static void MapCommunityWeather(this WebApplication app)
    {
        app.MapGet("/api/community-captains/{id:guid}/weather/public",async(Guid id,HttpContext http,PlatformAdminRepository repo,QWeatherService weather)=>
        {
            http.Response.Headers.CacheControl="no-store";
            var community=await repo.ReadPublicCommunityAsync(id,http.RequestAborted);
            return community is null?Results.NotFound():Results.Ok(await weather.Read(community,http.RequestAborted));
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
    }
}
