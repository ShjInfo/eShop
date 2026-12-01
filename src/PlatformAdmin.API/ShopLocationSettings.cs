using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record ShopLocationSettings(Guid ApplicationId, string Location, double? Latitude, double? Longitude, long Revision);

public static class ShopLocationEndpoints
{
    public static void MapShopLocation(this WebApplication app)
    {
        var settings = app.MapGroup("/api/shops/{id:int}/location/settings").RequireAuthorization("ShopApplicant");
        settings.AddEndpointFilter(async (request, next) =>
        {
            var c = request.HttpContext;
            c.Response.Headers.CacheControl = "no-store";
            if (await PlatformMessageAccess.CheckAsync(c) is { } denied) return denied;
            var id = int.Parse(c.Request.RouteValues["id"]!.ToString()!);
            var repo = c.RequestServices.GetRequiredService<PlatformAdminRepository>();
            var auth = c.RequestServices.GetRequiredService<IAuthorizationService>();
            if (!(await auth.AuthorizeAsync(c.User, await repo.GetShopOwnershipAsync(id, c.RequestAborted), OwnershipRequirement.Shop)).Succeeded)
                return Results.Forbid();
            try { return await next(request); }
            catch (ShopRegistrationException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        });
        settings.MapGet("", (int id, PlatformAdminRepository repo, CancellationToken ct) => repo.ReadShopLocationAsync(id, ct));
        settings.MapPut("", async (int id, ShopLocationSettings input, HttpContext c, PlatformAdminRepository repo, CancellationToken ct) =>
            Results.Ok(await repo.SaveShopLocationAsync(id, input, Guid.Parse(c.User.FindFirstValue("global_person_id")!),
                c.User.FindFirstValue("sub") ?? c.User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024));
    }
}

public sealed partial class PlatformAdminRepository
{
    private const string LocationSettingsSelect = """
        SELECT a.Id ApplicationId,a.Location,a.Latitude,a.Longitude,
            (SELECT count(*) FROM dbo.ShopApplicationLocationChange h WHERE h.ApplicationId=a.Id) Revision
        FROM dbo.ShopApplication a WHERE a.ShopId=@id
        ORDER BY a.CreatedOnUtc DESC,a.Id DESC LIMIT 1
        """;

    internal async Task<ShopLocationSettings> ReadShopLocationAsync(int id, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        return await db.QuerySingleOrDefaultAsync<ShopLocationSettings>(new CommandDefinition(LocationSettingsSelect, new { id }, cancellationToken: ct))
            ?? throw new ShopRegistrationException("本店暂无可配置的位置资料。", 404);
    }

    internal async Task<ShopLocationSettings> SaveShopLocationAsync(int id, ShopLocationSettings input, Guid owner, string actor, CancellationToken ct)
    {
        var location = input.Location?.Trim() ?? "";
        if (location.Length is < 1 or > 500 || input.Latitude is not { } lat || input.Longitude is not { } lng ||
            !double.IsFinite(lat) || !double.IsFinite(lng) || Math.Abs(lat) > 90 || Math.Abs(lng) > 180 || lat == 0 && lng == 0)
            throw new ShopRegistrationException("请填写不超过 500 字的地址，并在地图上选择有效的店铺位置。", 400);
        await using var db = new NpgsqlConnection(_connectionString); await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var allowed = await db.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition("""
            SELECT NOT s.IsDisabled AND s.DatabaseProvisioningStatus=2 AND p.Active AND NOT p.Deleted AND p.PersonGuid=@owner
            FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId WHERE s.Id=@id FOR UPDATE OF s,p
            """, new { id, owner }, tx, cancellationToken: ct));
        if (allowed != true) throw new ShopRegistrationException("无权修改本店位置，或店铺尚未开通。", 403);
        // Share the application lock with the review workflow; serialize version and audit writes.
        await LockApplicationAsync(db, tx, input.ApplicationId.ToString("D"), ct);
        var current = await db.QuerySingleOrDefaultAsync<ShopLocationSettings>(new CommandDefinition(LocationSettingsSelect, new { id }, tx, cancellationToken: ct));
        if (current is null || current.ApplicationId != input.ApplicationId || current.Revision != input.Revision)
            throw new ShopRegistrationException("店铺位置已变更，请重新读取后再保存。", 409);
        var approved = await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT Status=2 AND HostingMode='platform' FROM dbo.ShopApplication WHERE Id=@ApplicationId", current, tx, cancellationToken: ct));
        if (!approved) throw new ShopRegistrationException("仅已开通的平台托管店铺可以配置位置。", 409);
        if (current.Location == location && current.Latitude == lat && current.Longitude == lng) { await tx.CommitAsync(ct); return current; }
        var operation = Guid.NewGuid();
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input with { Location = location }));
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ShopApplication SET Location=@location,Latitude=@lat,Longitude=@lng WHERE Id=@ApplicationId;
            INSERT INTO dbo.ShopApplicationLocationChange(Id,ApplicationId,ReviewerSubject,ReviewerGlobalPersonId,RequestHash,
                OldLocation,OldLatitude,OldLongitude,NewLocation,NewLatitude,NewLongitude,Reason)
            VALUES(@operation,@ApplicationId,@actor,@owner,@hash,@oldLocation,@oldLat,@oldLng,@location,@lat,@lng,'店主在店铺装修中配置位置');
            UPDATE dbo.Address SET Address1=@location,Address2='',City='' WHERE Id=(SELECT AddressId FROM dbo.Shop WHERE Id=@id);
            """, new { id, current.ApplicationId, operation, actor, owner, hash, oldLocation = current.Location,
                oldLat = current.Latitude, oldLng = current.Longitude, location, lat, lng }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return new(current.ApplicationId, location, lat, lng, current.Revision + 1);
    }
}
