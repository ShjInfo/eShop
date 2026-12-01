using System.Globalization;
using System.Net;
using System.Text.Json;

namespace eShop.WebApp.Services.Workspace;

public sealed record WebMapSettings(string Key, string? SecurityJsCode = null);
public sealed record WebMapShop(int Id, string Name, string CategoryName, string Address,
    double Latitude, double Longitude, int DistanceMeters, decimal? Rating, bool IsOpen,
    int DeliveryRadiusMeters, bool SupportsPickup, string? BusinessHoursMessage = null,DateTime? OpenedOnUtc=null,string[]? MatchingProducts=null);
public sealed record WebMapShopPage(int Total, WebMapShop[] Items,bool SearchLimited=false);
public sealed record WebMapPromotion(int ProductId, string ProductName, string Title, DateTimeOffset EndsAt, bool HasImage, string Description = "");
public sealed record WebCommunityMapOffice(Guid Id,string DistrictName,string CaptainName,string Address,string Hours,string Contact,double Latitude,double Longitude,int DistanceMeters);
public sealed record WebCommunityMapOfficePage(int Total,WebCommunityMapOffice[] Items);
public sealed record WebNearestPlatformCommunity(Guid Id,string Name,double Latitude,double Longitude,int DistanceMeters);
public sealed record WebLocalDiscoveryProduct(int Id,string Name,decimal Price,string CategoryName,bool DailyDeal,bool Lottery,bool NewOrSpecial,string? LotteryTerms,string? OfferDescription,bool HasImage,Guid? ImageKey=null);
public sealed record WebLocalShopDiscovery(WebLocalDiscoveryProduct[] Items,string CurrencyCode){public WebLocalDiscoveryProduct[] Featured{get;init;}=[];}

public static class WebMapEndpoints
{
    public static void MapWebMap(this WebApplication app)
    {
        app.MapGet("/map/shops/{id:int}/discovery/image/{product:int}/{key:guid}",async(int id,int product,Guid key,HttpContext http,IHttpClientFactory clients,CancellationToken ct)=>{
            http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            if(id<=0||product<=0||key==Guid.Empty)return Results.BadRequest();
            using var reply=await clients.CreateClient("WebPlatform").GetAsync($"api/shops/{id}/local-discovery/image/{product}/{key}",ct);
            if(!reply.IsSuccessStatusCode)return Results.StatusCode((int)reply.StatusCode);
            var mime=reply.Content.Headers.ContentType?.MediaType;if(mime is not("image/png" or "image/jpeg" or "image/webp"))return Results.NotFound();
            return Results.Bytes(await reply.Content.ReadAsByteArrayAsync(ct),mime);
        }).AllowAnonymous();
        var routes = app.MapGroup("/map").AllowAnonymous();
        routes.MapGet("/communities/{id:guid}/weather",async(Guid id,HttpContext http,IHttpClientFactory clients)=>
        {
            http.Response.Headers.CacheControl="no-store";
            using var response=await clients.CreateClient("WebPlatform").GetAsync($"api/community-captains/{id}/weather/public",http.RequestAborted);
            if(!response.IsSuccessStatusCode)return Results.Ok(new eShop.Community.CommunityWeather(false,"天气暂不可用。"));
            return Results.Ok(await response.Content.ReadFromJsonAsync<eShop.Community.CommunityWeather>(http.RequestAborted));
        });
        routes.MapGet("/communities", async (double lat, double lng, HttpContext http, IHttpClientFactory clients) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!double.IsFinite(lat) || !double.IsFinite(lng) || Math.Abs(lat) > 90 || Math.Abs(lng) > 180) return Results.BadRequest();
            var gps = EShop.Maui.Amap.CoordinateConverter.Gcj02ToWgs84(lat, lng);
            using var response = await clients.CreateClient("WebPlatform").GetAsync(FormattableString.Invariant($"api/community-captains/adjacent/public?lat={gps.Latitude:R}&lng={gps.Longitude:R}"), http.RequestAborted);
            if (!response.IsSuccessStatusCode) return Results.Problem("附近平台小区暂不可用，请重试。", statusCode: 503);
            var items = await response.Content.ReadFromJsonAsync<WebNearestPlatformCommunity[]>(http.RequestAborted) ?? [];
            return Results.Ok(items.Select(item => { var center = EShop.Maui.Amap.CoordinateConverter.Wgs84ToGcj02(item.Latitude, item.Longitude); return item with { Latitude = center.Latitude, Longitude = center.Longitude }; }));
        });
        routes.MapGet("/calendar.js", () => Results.Text(eShop.Festivals.StreetCalendarPresentation.Script, "text/javascript; charset=utf-8"));
        routes.MapGet("/calendar.css", () => Results.Text(eShop.Festivals.StreetCalendarPresentation.Css, "text/css; charset=utf-8"));
        routes.MapGet("/calendar/month", async (int year, int month, HttpContext http, IHttpClientFactory clients) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (year is < eShop.Festivals.StreetCalendarRules.MinYear or > eShop.Festivals.StreetCalendarRules.MaxYear || month is < 1 or > 12) return Results.BadRequest("日历月份无效。");
            using var response = await clients.CreateClient("WebPlatform").GetAsync($"api/festivals/calendar?year={year}&month={month}", http.RequestAborted);
            if (!response.IsSuccessStatusCode) return Results.Problem("节日日历暂不可用，请重试。", statusCode: 503);
            return Results.Ok(await response.Content.ReadFromJsonAsync<eShop.Festivals.StreetCalendarMonth>(http.RequestAborted));
        });
        routes.MapGet("/nearest-community",async(HttpContext http,IHttpClientFactory clients)=>{
            http.Response.Headers.CacheControl="no-store";
            if(!double.TryParse(http.Request.Query["lat"],NumberStyles.Float,CultureInfo.InvariantCulture,out var lat)||
                !double.TryParse(http.Request.Query["lng"],NumberStyles.Float,CultureInfo.InvariantCulture,out var lng)||
                !double.IsFinite(lat)||!double.IsFinite(lng)||Math.Abs(lat)>90||Math.Abs(lng)>180)return Results.BadRequest();
            var gps=EShop.Maui.Amap.CoordinateConverter.Gcj02ToWgs84(lat,lng);
            using var reply=await clients.CreateClient("WebPlatform").GetAsync(FormattableString.Invariant($"api/community-captains/nearest/public?lat={gps.Latitude:R}&lng={gps.Longitude:R}"),http.RequestAborted);
            if(reply.StatusCode==HttpStatusCode.NoContent)return Results.NoContent();
            if(!reply.IsSuccessStatusCode)return Results.StatusCode((int)reply.StatusCode);
            var nearest=await reply.Content.ReadFromJsonAsync<WebNearestPlatformCommunity>(http.RequestAborted);
            if(nearest is null)return Results.NoContent();
            var center=EShop.Maui.Amap.CoordinateConverter.Wgs84ToGcj02(nearest.Latitude,nearest.Longitude);
            return Results.Ok(nearest with{Latitude=center.Latitude,Longitude=center.Longitude});
        });
        routes.MapGet("/calendar",async(HttpContext http,IHttpClientFactory clients)=>{
            http.Response.Headers.CacheControl="no-store";
            var display=await WebFestivalCalendar.Read(clients,http.RequestAborted);
            return Results.Ok(new{display.ServerNow,display.Today,Festival=display.Festival is {} item?new{item.Name,item.Date,DaysLeft=display.DaysLeft??0,Creative=item}:null,Html=display.Festival is {} festival?eShop.Festivals.FestivalPresentation.Html(festival,display.DaysLeft??0):"节日待更新"});
        });
        routes.MapGet("/templates",()=>Results.Ok(eShop.ShopCards.ShopCardTemplates.All));
        routes.MapGet("/shops/{id:int}/design-public/{kind}",async(int id,string kind,IHttpClientFactory clients,CancellationToken ct)=>{
            if(kind is not("logo" or "leaflet"))return Results.NotFound();
            using var reply=await clients.CreateClient("WebPlatform").GetAsync($"api/shops/{id}/design-public/{kind}",ct);
            if(!reply.IsSuccessStatusCode)return Results.StatusCode((int)reply.StatusCode);
            if(reply.Content.Headers.ContentType?.MediaType!="image/png")return Results.StatusCode(502);
            return Results.Bytes(await reply.Content.ReadAsByteArrayAsync(ct),"image/png");
        });
        routes.AddEndpointFilter(async (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "no-store";
            invocation.HttpContext.Response.Headers.XContentTypeOptions = "nosniff";
            try { return await next(invocation); }
            catch (Exception error) when (error is HttpRequestException or JsonException or TaskCanceledException)
            { return Results.Problem("地图服务暂不可用，请稍后重试。", statusCode: 503); }
        });
        routes.MapGet("/config", async (IHttpClientFactory clients, CancellationToken ct) =>
        {
            // This endpoint exposes only the existing browser SDK configuration, never a server REST key.
            using var response = await clients.CreateClient("WebPlatform").GetAsync("map-config", ct);
            if (!response.IsSuccessStatusCode) return Results.Problem("地图尚未配置或暂不可用。", statusCode: 503);
            var settings = await response.Content.ReadFromJsonAsync<WebMapSettings>(ct);
            return settings is { Key.Length: > 0 and <= 256 } ? Results.Ok(settings)
                : Results.Problem("地图尚未配置或暂不可用。", statusCode: 503);
        });
        // Reuse the same WGS84 picker and bundled Leaflet assets as ClientApp, on this origin.
        routes.MapGet("/picker", (IHttpClientFactory clients, CancellationToken ct) => PickerAsset(clients, "shop-location.html", "text/html; charset=utf-8", ct));
        routes.MapGet("/shops/{id:int}/card",async(int id,IHttpClientFactory clients,CancellationToken ct)=>
        {
            var card=await WebPublicCards.ReadAsync<WebPublicShopCard>(clients,$"api/public/cards/shops/{id}",ct);
            return card is null?Results.NotFound():Results.Ok(card);
        });
        routes.MapGet("/shops/{id:int}/discovery",async(int id,IHttpClientFactory clients,CancellationToken ct)=>
        {
            if(id<=0)return Results.BadRequest();
            using var reply=await clients.CreateClient("WebPlatform").GetAsync($"api/shops/{id}/local-discovery",ct);
            if(!reply.IsSuccessStatusCode)return Results.StatusCode((int)reply.StatusCode);
            return Results.Ok(await reply.Content.ReadFromJsonAsync<WebLocalShopDiscovery>(ct));
        });
        routes.MapGet("/shops/{id:int}/discovery/image/{product:int}",async(int id,int product,IHttpClientFactory clients,CancellationToken ct)=>
        {
            if(id<=0||product<=0)return Results.BadRequest();
            using var reply=await clients.CreateClient("WebPlatform").GetAsync($"api/shops/{id}/local-discovery/image/{product}",ct);
            if(!reply.IsSuccessStatusCode)return Results.StatusCode((int)reply.StatusCode);
            var mime=reply.Content.Headers.ContentType?.MediaType;
            if(mime is not("image/png" or "image/jpeg" or "image/webp"))return Results.NotFound();
            return Results.Bytes(await reply.Content.ReadAsByteArrayAsync(ct),mime);
        });
        routes.MapGet("/community-offices",async(HttpContext http,IHttpClientFactory clients)=>
        {
            var query=http.Request.Query;
            if(!double.TryParse(query["lat"],NumberStyles.Float,CultureInfo.InvariantCulture,out var lat)||!double.TryParse(query["lng"],NumberStyles.Float,CultureInfo.InvariantCulture,out var lng)
                ||!double.IsFinite(lat)||!double.IsFinite(lng)||Math.Abs(lat)>90||Math.Abs(lng)>180||!int.TryParse(query["radiusMeters"],out var radius)||radius is not(200 or 500 or 1000 or 3000))return Results.BadRequest();
            var gps=EShop.Maui.Amap.CoordinateConverter.Gcj02ToWgs84(lat,lng);
            using var reply=await clients.CreateClient("WebPlatform").GetAsync(FormattableString.Invariant($"api/community-captains/nearby/public?lat={gps.Latitude:R}&lng={gps.Longitude:R}&radiusMeters={radius}"),http.RequestAborted);
            if(!reply.IsSuccessStatusCode)return Results.StatusCode((int)reply.StatusCode);
            var page=await reply.Content.ReadFromJsonAsync<WebCommunityMapOfficePage>(http.RequestAborted);
            if(page is null)return Results.StatusCode(503);
            return Results.Ok(page with{Items=page.Items.Select(office=>
            {
                var point=EShop.Maui.Amap.CoordinateConverter.Wgs84ToGcj02(office.Latitude,office.Longitude);
                return office with{Latitude=point.Latitude,Longitude=point.Longitude};
            }).ToArray()});
        });
        routes.MapGet("/shops/{id:int}/promotion", async (int id, IHttpClientFactory clients, CancellationToken ct) =>
        {
            if (id <= 0) return Results.BadRequest();
            using var reply = await clients.CreateClient("WebPlatform").GetAsync($"api/shops/{id}/map-promotion", ct);
            if (reply.StatusCode == HttpStatusCode.NoContent) return Results.NoContent();
            if (!reply.IsSuccessStatusCode) return Results.StatusCode((int)reply.StatusCode);
            return Results.Ok(await reply.Content.ReadFromJsonAsync<WebMapPromotion>(ct));
        });
        routes.MapGet("/shops/{id:int}/promotion/image/{product:int}", async (int id, int product, IHttpClientFactory clients, CancellationToken ct) =>
        {
            if (id <= 0 || product <= 0) return Results.BadRequest();
            using var reply = await clients.CreateClient("WebPlatform").GetAsync($"api/shops/{id}/map-promotion/image/{product}", HttpCompletionOption.ResponseHeadersRead, ct);
            if (!reply.IsSuccessStatusCode) return Results.StatusCode((int)reply.StatusCode);
            var mime = reply.Content.Headers.ContentType?.MediaType;
            if (mime is not ("image/jpeg" or "image/png" or "image/webp")) return Results.NotFound();
            await using var input = await reply.Content.ReadAsStreamAsync(ct);
            using var bytes = new MemoryStream(); var buffer = new byte[8192];
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                if (bytes.Length + read > 25 * 1024 * 1024) return Results.StatusCode(502);
                await bytes.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            return Results.Bytes(bytes.ToArray(), mime);
        });
        routes.MapGet("/leaflet/{file}", (string file, IHttpClientFactory clients, CancellationToken ct) =>
            file is "leaflet.js" or "leaflet.css" ? PickerAsset(clients, "leaflet/" + file,
                file.EndsWith(".js") ? "text/javascript; charset=utf-8" : "text/css; charset=utf-8", ct)
                : Task.FromResult<IResult>(Results.NotFound()));
        routes.MapGet("/shops", async (HttpContext http, IHttpClientFactory clients) =>
        {
            var query = http.Request.Query;
            if (!double.TryParse(query["lat"], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
                !double.TryParse(query["lng"], NumberStyles.Float, CultureInfo.InvariantCulture, out var lng) ||
                !double.IsFinite(lat) || !double.IsFinite(lng) || Math.Abs(lat) > 90 || Math.Abs(lng) > 180 ||
                !int.TryParse(query["radiusMeters"], out var radius) || radius is not (200 or 500 or 1000 or 3000) ||
                !int.TryParse(query["skip"].FirstOrDefault() ?? "0", out var skip) || skip is < 0 or > 10000 ||
                (query["sort"].FirstOrDefault() ?? "distance") is not ("distance" or "rating"))
                return Results.BadRequest("地图范围或排序参数无效。");
            var sort = query["sort"].FirstOrDefault() ?? "distance";
            var keyword=query["q"].ToString().Trim();var openOnly=false;
            if(keyword.Length>80||query["q"].Count>1||query["openOnly"].Count>1||query.ContainsKey("openOnly")&&!bool.TryParse(query["openOnly"],out openOnly))return Results.BadRequest("搜索条件无效。");
            // Map SDK coordinates are GCJ-02; the platform and ClientApp's stored points are WGS84.
            var gps = EShop.Maui.Amap.CoordinateConverter.Gcj02ToWgs84(lat, lng);
            var path = FormattableString.Invariant($"api/shops/nearby/public?lat={gps.Latitude:R}&lng={gps.Longitude:R}&radiusMeters={radius}&take=20&skip={skip}&sort={sort}&q={Uri.EscapeDataString(keyword)}&openOnly={openOnly.ToString().ToLowerInvariant()}");
            // Public browsing uses the same public directory as ClientApp; no user token is forwarded.
            using var response = await clients.CreateClient("WebPlatform").GetAsync(path, http.RequestAborted);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                http.Response.Headers.RetryAfter = "60";
                return Results.Problem("查询较频繁，请稍后再试。", statusCode: 429);
            }
            if (!response.IsSuccessStatusCode) return Results.Problem("暂时无法读取附近店铺，请稍后重试。", statusCode: 503);
            var page = await response.Content.ReadFromJsonAsync<WebMapShopPage>(http.RequestAborted);
            if (page is null) return Results.Problem("附近店铺数据暂不可用。", statusCode: 503);
            return Results.Ok(page with { Items = page.Items.Select(shop =>
            {
                var point = EShop.Maui.Amap.CoordinateConverter.Wgs84ToGcj02(shop.Latitude, shop.Longitude);
                return shop with { Latitude = point.Latitude, Longitude = point.Longitude };
            }).ToArray() });
        });
    }
    private static async Task<IResult> PickerAsset(IHttpClientFactory clients, string path, string contentType, CancellationToken ct)
    {
        using var reply = await clients.CreateClient("WebPlatform").GetAsync(path, ct);
        return reply.IsSuccessStatusCode ? Results.Bytes(await reply.Content.ReadAsByteArrayAsync(ct), contentType)
            : Results.Problem("选点地图暂不可用，请稍后重试。", statusCode: 503);
    }
}
