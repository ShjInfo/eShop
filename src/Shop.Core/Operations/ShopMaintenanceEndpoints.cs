using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopMaintenanceEndpoints
{
    private const string Operation = "ShopMaintenance";

    // Only a host with a trusted platform authorization service should supply the platform check.
    public static RouteGroupBuilder MapShopMaintenance(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository,
        Func<HttpContext, CancellationToken, Task<bool>>? verifyPlatformAdministrator = null)
    {
        var group = routes.MapGroup("/api/shop").RequireAuthorization();
        group.MapGet("/capabilities", (HttpContext context, CancellationToken ct) =>
            InvokeAsync(context, repository, verifyPlatformAdministrator, async (db, actor, role) =>
            {
                var row = await db.QuerySingleOrDefaultAsync<CapabilityRow>(new CommandDefinition("""
                    SELECT (SELECT max(Version) FROM dbo.DatabaseVersion) AS SchemaVersion,
                           (SELECT max(Version) FROM dbo.SchemaMigration) AS FeatureVersion,
                           WriteMode,InventoryEnabled
                    FROM dbo.ShopInstance WHERE Id=1
                    """, cancellationToken: ct));
                return Results.Ok(ToDto(row, role));
            }, ct));

        group.MapPost("/maintenance", (HttpContext context, ShopMaintenanceRequest? request, CancellationToken ct) =>
            InvokeAsync(context, repository, verifyPlatformAdministrator, async (db, actor, role) =>
            {
                if (role is not ("Owner" or "PlatformAdmin"))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                return Results.Ok(await ChangeModeAsync(db, actor, role, ReadKey(context), request, ct));
            }, ct));
        return group;
    }

    private static async Task<IResult> InvokeAsync(HttpContext context,
        Func<HttpContext, ShopOperationsRepository> repository,
        Func<HttpContext, CancellationToken, Task<bool>>? verifyPlatformAdministrator,
        Func<NpgsqlConnection, Guid, string, Task<IResult>> operation, CancellationToken ct)
    {
        if (context.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();
        if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) || actor == Guid.Empty)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        try
        {
            await using var db = await repository(context).OpenAsync(ct);
            var role = await ShopStaffAuthorization.IsOwnerAsync(db, actor, ct) ? "Owner"
                : verifyPlatformAdministrator is not null && await verifyPlatformAdministrator(context, ct) ? "PlatformAdmin"
                : await ShopStaffAuthorization.GetRoleAsync(db, actor, ct);
            return role is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : await operation(db, actor, role);
        }
        catch (ShopOperationException error)
        {
            return Results.Problem(detail: error.Message, statusCode: error.StatusCode, type: error.Type);
        }
        catch (NpgsqlException error) when (error.IsTransient && !ct.IsCancellationRequested)
        {
            return Results.Problem(detail: "暂时无法确认店铺状态。", statusCode: 503, type: "platform_unavailable");
        }
    }

    private static async Task<ShopCapabilitiesDto> ChangeModeAsync(NpgsqlConnection db, Guid actor, string role,
        string? key, ShopMaintenanceRequest? request, CancellationToken ct)
    {
        var reason = request?.Reason?.Trim();
        if (request is null || request.Mode is < 0 or > 2 || string.IsNullOrWhiteSpace(reason) ||
            reason.Length > 500 || reason.Any(char.IsControl))
            throw new ShopOperationException("请选择维护模式并填写有效原因，最多 500 字。", 400);
        if (string.IsNullOrWhiteSpace(key) || key.Length > 160 || key.Any(char.IsControl))
            throw new ShopOperationException("请输入有效的 Idempotency-Key，最多 160 字。", 400);

        await using var tx = await db.BeginTransactionAsync(ct);
        // Do not take a shared gate lock first. This operation releases or changes the gate itself.
        var shop = await db.QuerySingleOrDefaultAsync<LockedShop>(new CommandDefinition("""
            SELECT ShopInstanceKey,OwnerGlobalPersonId,WriteMode,InventoryEnabled
            FROM dbo.ShopInstance WHERE Id=1 FOR UPDATE
            """, transaction: tx, cancellationToken: ct)) ?? throw StatusUnavailable();
        if (role == "Owner" && shop.OwnerGlobalPersonId != actor)
            throw new ShopOperationException("无权切换本店维护模式。", 403, "forbidden");

        var mode = request.Mode;
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { mode, reason })));
        var args = new { operation = Operation, key, fingerprint };
        var inserted = await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopOperationRequest(Operation,RequestKey,RequestHash) VALUES(@operation,@key,@fingerprint)
            ON CONFLICT(Operation,RequestKey) DO NOTHING
            """, args, tx, cancellationToken: ct));
        if (inserted == 0)
        {
            var prior = await db.QuerySingleAsync<RequestRow>(new CommandDefinition("""
                SELECT RequestHash,ResultJson::text AS ResultJson FROM dbo.ShopOperationRequest
                WHERE Operation=@operation AND RequestKey=@key FOR UPDATE
                """, args, tx, cancellationToken: ct));
            if (!string.Equals(prior.RequestHash, fingerprint, StringComparison.Ordinal))
                throw new ShopOperationException("幂等键已用于不同的维护请求。", 409, "duplicate_request");
            var result = JsonSerializer.Deserialize<ShopCapabilitiesDto>(prior.ResultJson)!;
            await tx.CommitAsync(ct);
            return result with { Role = role };
        }

        var capabilities = await db.QuerySingleAsync<CapabilityRow>(new CommandDefinition("""
            UPDATE dbo.ShopInstance SET WriteMode=@mode WHERE Id=1
            RETURNING (SELECT max(Version) FROM dbo.DatabaseVersion) AS SchemaVersion,
                      (SELECT max(Version) FROM dbo.SchemaMigration) AS FeatureVersion,WriteMode,InventoryEnabled
            """, new { mode }, tx, cancellationToken: ct));
        var response = ToDto(capabilities, role);
        await ShopAuditWriter.WriteAsync(db, tx, Operation, shop.ShopInstanceKey, "SetWriteMode", actor,
            new { shop.WriteMode, shop.InventoryEnabled }, new { WriteMode = mode, shop.InventoryEnabled, Reason = reason }, ct);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ShopOperationRequest SET ResultJson=CAST(@json AS jsonb)
            WHERE Operation=@operation AND RequestKey=@key
            """, new { operation = Operation, key, json = JsonSerializer.Serialize(response) }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return response;
    }

    private static ShopCapabilitiesDto ToDto(CapabilityRow? row, string role)
    {
        if (row is not { SchemaVersion: > 0, FeatureVersion: > 0 })
            throw StatusUnavailable();
        return new(row.SchemaVersion.Value, row.FeatureVersion.Value, row.WriteMode,
            row.InventoryEnabled, row.InventoryEnabled, role);
    }

    private static ShopOperationException StatusUnavailable() =>
        new("无法确认店铺数据库版本或维护状态。", 503, "platform_unavailable");

    private static string? ReadKey(HttpContext context)
    {
        var keys = context.Request.Headers["Idempotency-Key"];
        return keys.Count == 1 ? keys[0] : null;
    }

    private sealed record CapabilityRow(int? SchemaVersion, int? FeatureVersion, short WriteMode, bool InventoryEnabled);
    private sealed record LockedShop(Guid ShopInstanceKey, Guid OwnerGlobalPersonId, short WriteMode, bool InventoryEnabled);
    private sealed record RequestRow(string RequestHash, string ResultJson);
}
