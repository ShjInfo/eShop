using System.Globalization;
using System.Text.Json;
using Dapper;
using eShop.Community;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record CommunityMapOffice(Guid Id,string DistrictName,string CaptainName,string Address,string Hours,string Contact,
    double Latitude,double Longitude,int DistanceMeters);
public sealed record CommunityMapOfficePage(int Total,CommunityMapOffice[] Items);
public sealed record NearestPlatformCommunity(Guid Id,string Name,double Latitude,double Longitude,int DistanceMeters);

public static class CommunityMapOfficeEndpoints
{
    public static void MapCommunityMapOffices(this WebApplication app)
    {
        app.MapGet("/api/community-captains/adjacent/public", async (HttpContext c, PlatformAdminRepository repo, CancellationToken ct) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            if (!double.TryParse(c.Request.Query["lat"], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
                !double.TryParse(c.Request.Query["lng"], NumberStyles.Float, CultureInfo.InvariantCulture, out var lng) ||
                !double.IsFinite(lat) || !double.IsFinite(lng) || Math.Abs(lat) > 90 || Math.Abs(lng) > 180) return Results.BadRequest();
            return Results.Ok(await repo.ReadAdjacentCommunitiesAsync(lat, lng, ct));
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
        app.MapGet("/api/community-captains/nearest/public",async(HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>{
            c.Response.Headers.CacheControl="no-store";
            if(!double.TryParse(c.Request.Query["lat"],NumberStyles.Float,CultureInfo.InvariantCulture,out var lat)||
                !double.TryParse(c.Request.Query["lng"],NumberStyles.Float,CultureInfo.InvariantCulture,out var lng)||
                !double.IsFinite(lat)||!double.IsFinite(lng)||Math.Abs(lat)>90||Math.Abs(lng)>180)return Results.BadRequest();
            var nearest=await repo.ReadNearestCommunityAsync(lat,lng,ct);
            return nearest is null?Results.NoContent():Results.Ok(nearest);
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
        app.MapGet("/api/community-captains/nearby/public",async(HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            c.Response.Headers.CacheControl="no-store";
            if(!double.TryParse(c.Request.Query["lat"],NumberStyles.Float,CultureInfo.InvariantCulture,out var lat)||
                !double.TryParse(c.Request.Query["lng"],NumberStyles.Float,CultureInfo.InvariantCulture,out var lng)||
                !double.IsFinite(lat)||!double.IsFinite(lng)||Math.Abs(lat)>90||Math.Abs(lng)>180||
                !int.TryParse(c.Request.Query["radiusMeters"],out var radius)||radius is not(200 or 500 or 1000 or 3000))return Results.BadRequest();
            return Results.Ok(await repo.ReadCommunityMapOfficesAsync(lat,lng,radius,ct));
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
    }
}
public sealed partial class PlatformAdminRepository
{
    internal async Task<NearestPlatformCommunity?> ReadPublicCommunityAsync(Guid id,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        var json=await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT document::text FROM community.district WHERE id=@id AND COALESCE((document->>'active')::boolean,true)",new{id},cancellationToken:ct));
        var district=json is null?null:JsonSerializer.Deserialize<CommunityDistrict>(json,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var center=district?.Center;
        return district is {Active:true}&&center?.Latitude is {} lat&&center.Longitude is {} lng&&double.IsFinite(lat)&&double.IsFinite(lng)&&Math.Abs(lat)<=90&&Math.Abs(lng)<=180&&(lat!=0||lng!=0)?new(district.Id,district.Name,lat,lng,0):null;
    }
    internal async Task<NearestPlatformCommunity?> ReadNearestCommunityAsync(double lat,double lng,CancellationToken ct)
        => (await ReadAdjacentCommunitiesAsync(lat, lng, ct)).FirstOrDefault();

    internal async Task<NearestPlatformCommunity[]> ReadAdjacentCommunitiesAsync(double lat,double lng,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        var documents=await db.QueryAsync<string>(new CommandDefinition("SELECT document::text FROM community.district WHERE COALESCE((document->>'active')::boolean,true)",cancellationToken:ct));
        return documents.Select(document=>JsonSerializer.Deserialize<CommunityDistrict>(document,new JsonSerializerOptions(JsonSerializerDefaults.Web))!)
            .Where(d=>d.Active&&d.Center is {Latitude:not null,Longitude:not null} center&&
                double.IsFinite(center.Latitude.Value)&&double.IsFinite(center.Longitude.Value)&&Math.Abs(center.Latitude.Value)<=90&&Math.Abs(center.Longitude.Value)<=180&&
                (center.Latitude.Value!=0||center.Longitude.Value!=0))
            .Select(d=>new NearestPlatformCommunity(d.Id,d.Name,d.Center.Latitude!.Value,d.Center.Longitude!.Value,(int)Math.Round(Distance(lat,lng,d.Center.Latitude.Value,d.Center.Longitude.Value))))
            .OrderBy(d=>d.DistanceMeters).ThenBy(d=>d.Id).Take(20).ToArray();
    }
    internal async Task<CommunityMapOfficePage> ReadCommunityMapOfficesAsync(double lat,double lng,int radius,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        var documents=await db.QueryAsync<string>(new CommandDefinition("""
            SELECT d.document::text FROM community.district d JOIN dbo.person p ON p.personguid::text=d.document->>'captainId'
            WHERE p.active AND NOT p.deleted AND COALESCE((d.document->>'active')::boolean,true)
            """,cancellationToken:ct));
        var visible=documents.Select(document=>JsonSerializer.Deserialize<CommunityDistrict>(document,new JsonSerializerOptions(JsonSerializerDefaults.Web))!)
            .Where(d=>d.Active&&d.CaptainId.HasValue&&d.Office.Latitude.HasValue&&d.Office.Longitude.HasValue
                &&double.IsFinite(d.Office.Latitude.Value)&&double.IsFinite(d.Office.Longitude.Value)
                &&Math.Abs(d.Office.Latitude.Value)<=90&&Math.Abs(d.Office.Longitude.Value)<=180
                &&(d.Office.Latitude!=0||d.Office.Longitude!=0))
            .Select(d=>new CommunityMapOffice(d.Id,d.Name,d.CaptainName,d.Office.Address,d.Office.Hours,d.Office.Contact,
                d.Office.Latitude!.Value,d.Office.Longitude!.Value,(int)Math.Round(Distance(lat,lng,d.Office.Latitude.Value,d.Office.Longitude.Value))))
            .Where(p=>p.DistanceMeters<=radius).OrderBy(p=>p.DistanceMeters).ThenBy(p=>p.Id).ToArray();
        return new(visible.Length,visible.Take(100).ToArray());
    }
}
