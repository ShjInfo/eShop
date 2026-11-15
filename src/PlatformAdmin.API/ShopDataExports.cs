using System.Security.Cryptography;
using System.Text;
using Dapper;
using eShop.ServiceDefaults;
using eShop.Shop.API;
using Microsoft.AspNetCore.Authorization;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record ShopDataExportRequest(string Type, DateOnly? From, DateOnly? To, string Format);
internal sealed record ShopDataExportTask(Guid Id, int ShopId, Guid OwnerId, string Kind, DateOnly? DateFrom,
    DateOnly? DateTo, string Status, DateTime CreatedAt, DateTime? ExpiresAt, DateTime? DownloadedAt,
    int? RowCount, string? Error, byte[]? TokenHash);

public static class ShopDataExportEndpoints
{
    public static IServiceCollection AddShopDataExports(this IServiceCollection services)
    {
        services.AddSingleton<ShopDataExports>();
        services.AddHostedService<ShopDataExportWorker>();
        return services;
    }

    public static void MapShopDataExports(this WebApplication app)
    {
        var routes = app.MapGroup("/api/shops/{id:int}/exports").RequireAuthorization();
        routes.MapPost("", async (int id, ShopDataExportRequest input, HttpContext context, ShopDataExports exports, CancellationToken ct) =>
        {
            if (!Equals(context.Items[typeof(QuotaMiddleware)], id) &&
                await AuthorizeAsync(id, context, ct) is { } denied) return denied;
            return await exports.CreateAsync(id, Actor(context), input, ct);
        }).WithMetadata(new Quota("export", "id"));
        routes.MapGet("", async (int id, HttpContext context, ShopDataExports exports, CancellationToken ct) =>
        {
            if (!Equals(context.Items[typeof(QuotaMiddleware)], id) &&
                await AuthorizeAsync(id, context, ct) is { } denied) return denied;
            return await exports.ListAsync(id, Actor(context), ct);
        }).WithMetadata(new Quota("export", "id", ReadOnly: true));
        routes.MapGet("/{taskId:guid}", async (int id, Guid taskId, HttpContext context, ShopDataExports exports, CancellationToken ct) =>
        {
            if (await AuthorizeAsync(id, context, ct) is { } denied) return denied;
            return await exports.DetailAsync(id, Actor(context), taskId, ct);
        });
        app.MapGet("/api/exports/download/{token}", async (string token, HttpContext context, ShopDataExports exports, CancellationToken ct) =>
        {
            if (await CheckSessionAsync(context) is { } denied) return denied;
            return await exports.DownloadAsync(token, context, ct);
        }).RequireAuthorization();
    }

    internal static Guid Actor(HttpContext context) => Guid.Parse(context.User.FindFirst("global_person_id")!.Value);

    private static async Task<IResult?> CheckSessionAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        if (context.User.IsInRole("Guests")) return Results.Unauthorized();
        if (context.User.IsInRole(SystemAdministrator.Role) || !AccountPermissions.CanManageShop(context.User) ||
            !Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) || actor == Guid.Empty)
            return Results.Forbid();
        return await PlatformMessageAccess.CheckAsync(context);
    }

    internal static async Task<IResult?> AuthorizeAsync(int shopId, HttpContext context, CancellationToken ct) =>
        await CheckSessionAsync(context) ?? await AuthorizeShopAsync(shopId, context, ct);

    internal static async Task<IResult?> AuthorizeShopAsync(int shopId, HttpContext context, CancellationToken ct)
    {
        var repository = context.RequestServices.GetRequiredService<PlatformAdminRepository>();
        var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
        var ownership = await repository.GetShopOwnershipAsync(shopId, ct);
        return (await authorization.AuthorizeAsync(context.User, ownership, OwnershipRequirement.Shop)).Succeeded
            ? null : Results.Forbid();
    }
}

internal sealed class ShopDataExports(IConfiguration configuration, HostedShopRuntime runtime,
    PlatformAdminRepository repository, ILogger<ShopDataExports> logger)
{
    private const int WorkerLock = 751042;
    private const string Fields = """
        id,shop_id AS ShopId,owner_id AS OwnerId,kind,date_from AS DateFrom,date_to AS DateTo,status,
        created_at AS CreatedAt,expires_at AS ExpiresAt,downloaded_at AS DownloadedAt,
        row_count AS RowCount,error,token_hash AS TokenHash
        """;
    private const string Tasks = "SELECT " + Fields + " FROM dbo.shop_data_export ";
    private readonly byte[]? _key = TokenKey(configuration);

    private static byte[]? TokenKey(IConfiguration configuration)
    {
        var secret = configuration["DataExports:TokenKey"] ?? configuration["Identity:IntrospectionSecret"];
        return string.IsNullOrWhiteSpace(secret) ? null : Encoding.UTF8.GetBytes(secret);
    }

    private string Token(Guid taskId) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(_key!, Encoding.UTF8.GetBytes($"eshop-shop-data-export-v1:{taskId:N}")));

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));
    private NpgsqlConnection Connect() => new(configuration.GetConnectionString("platformdb"));
    private string FilePath(int shopId, Guid taskId) =>
        Path.Combine(HostedShopRuntime.StorageDirectory(configuration, shopId), "private-exports", taskId.ToString("N") + ".csv");

    private static Task AuditAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid id, string kind, Guid? actor,
        CancellationToken ct) => db.ExecuteAsync(new CommandDefinition("""
        INSERT INTO dbo.shop_data_export_audit(task_id,event,actor) VALUES(@id,@kind,@actor)
        ON CONFLICT(task_id,event) DO NOTHING
        """, new { id, kind, actor }, tx, cancellationToken: ct));

    internal async Task<IResult> CreateAsync(int shopId, Guid actor, ShopDataExportRequest input, CancellationToken ct)
    {
        if (input.Type is not ("customers" or "orders") || input.Format != "csv" ||
            input.From > input.To || input.To == DateOnly.MaxValue)
            return Results.Problem("请选择顾客或订单、CSV 格式，并检查日期范围。", statusCode: 400);
        if (_key is null)
            return Results.Problem("导出服务暂不可用。", statusCode: 503);

        var shop = (await repository.GetManagedShopsAsync(shopId, ct)).SingleOrDefault();
        if (shop is null || shop.HostingMode == "self" || shop.DatabaseProvisioningStatus != 2)
            return Results.Problem("该店铺的托管数据服务尚不可用。", statusCode: 409);

        await using var db = Connect();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751043,@shopId)",
            new { shopId }, tx, cancellationToken: ct));
        var active = await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.shop_data_export WHERE shop_id=@shopId AND status IN ('queued','running'))
            """, new { shopId }, tx, cancellationToken: ct));
        if (active) return Results.Problem("本店已有一项导出正在处理。", statusCode: 409);
        var today = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT count(*)::int FROM dbo.shop_data_export WHERE shop_id=@shopId
            AND created_at>= (date_trunc('day',now() AT TIME ZONE 'Asia/Shanghai') AT TIME ZONE 'Asia/Shanghai')
            """, new { shopId }, tx, cancellationToken: ct));
        if (today >= 3) return Results.Problem("本店今天已创建三次导出，请明天再试。", statusCode: 429);

        var id = Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.shop_data_export(id,shop_id,owner_id,kind,date_from,date_to,status)
            VALUES(@id,@shopId,@actor,@Type,@From,@To,'queued')
            """, new { id, shopId, actor, input.Type, input.From, input.To }, tx, cancellationToken: ct));
        await AuditAsync(db, tx, id, "export-created", actor, ct);
        await tx.CommitAsync(ct);
        return Results.Accepted($"/api/shops/{shopId}/exports/{id}", new { taskId = id });
    }

    internal async Task<IResult> ListAsync(int shopId, Guid actor, CancellationToken ct)
    {
        await using var db = Connect();
        var rows = await db.QueryAsync<ShopDataExportTask>(new CommandDefinition(Tasks +
            "WHERE shop_id=@shopId AND owner_id=@actor ORDER BY created_at DESC,id DESC LIMIT 20",
            new { shopId, actor }, cancellationToken: ct));
        return Results.Ok(rows.Select(t => Summary(t, null)));
    }

    internal async Task<IResult> DetailAsync(int shopId, Guid actor, Guid taskId, CancellationToken ct)
    {
        await using var db = Connect();
        var task = await db.QuerySingleOrDefaultAsync<ShopDataExportTask>(new CommandDefinition(Tasks + "WHERE id=@taskId",
            new { taskId }, cancellationToken: ct));
        if (task is null) return Results.NotFound();
        if (task.ShopId != shopId || task.OwnerId != actor) return Results.Forbid();
        string? link = null;
        if (_key is not null && task.Status == "succeeded" && task.DownloadedAt is null &&
            task.ExpiresAt > DateTime.UtcNow && task.TokenHash is { } hash)
        {
            var token = Token(task.Id);
            if (CryptographicOperations.FixedTimeEquals(hash, Hash(token)))
                link = "/api/exports/download/" + token;
        }
        return Results.Ok(Summary(task, link));
    }

    private static object Summary(ShopDataExportTask task, string? link) => new
    {
        taskId = task.Id, type = task.Kind, format = "csv", from = task.DateFrom, to = task.DateTo,
        status = task.Status == "succeeded" && task.ExpiresAt <= DateTime.UtcNow ? "expired" : task.Status,
        task.RowCount, task.Error, task.CreatedAt, task.ExpiresAt, task.DownloadedAt, downloadUrl = link
    };

    internal async Task<IResult> DownloadAsync(string token, HttpContext context, CancellationToken ct)
    {
        if (token.Length != 64 || !token.All(Uri.IsHexDigit)) return Results.NotFound();
        var hash = Hash(token.ToLowerInvariant());
        await using var db = Connect();
        var task = await db.QuerySingleOrDefaultAsync<ShopDataExportTask>(new CommandDefinition(Tasks + "WHERE token_hash=@hash",
            new { hash }, cancellationToken: ct));
        if (task is null) return Results.NotFound();
        if (task.OwnerId != ShopDataExportEndpoints.Actor(context)) return Results.Forbid();
        if (await ShopDataExportEndpoints.AuthorizeShopAsync(task.ShopId, context, ct) is { } denied) return denied;

        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var id = task.Id;
        task = await db.QuerySingleAsync<ShopDataExportTask>(new CommandDefinition(Tasks + "WHERE id=@id FOR UPDATE",
            new { id }, tx, cancellationToken: ct));
        if (task.Status != "succeeded" || task.ExpiresAt <= DateTime.UtcNow || task.DownloadedAt is not null)
            return Results.Problem("下载链接已使用或过期。", statusCode: 410);

        FileStream file;
        try
        {
            file = new FileStream(FilePath(task.ShopId, task.Id), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException)
        {
            return Results.Problem("导出文件暂不可用，请稍后重试。", statusCode: 503);
        }
        try
        {
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.shop_data_export SET downloaded_at=now() WHERE id=@id",
                new { id }, tx, cancellationToken: ct));
            await AuditAsync(db, tx, id, "export-downloaded", task.OwnerId, ct);
            await tx.CommitAsync(ct);
            return Results.File(file, "text/csv; charset=utf-8", $"eshop-{task.Kind}-{task.CreatedAt:yyyyMMddHHmm}.csv");
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    internal async Task RunNextAsync(CancellationToken ct)
    {
        await using var db = Connect();
        await db.OpenAsync(ct);
        if (!await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT pg_try_advisory_lock(@WorkerLock)",
                new { WorkerLock }, cancellationToken: ct))) return;
        try
        {
            await ExpireAsync(db, ct);
            if (_key is null) return;
            // The database lock is held during file creation. A running row left by a dead worker can be reclaimed.
            var task = await db.QuerySingleOrDefaultAsync<ShopDataExportTask>(new CommandDefinition("""
                UPDATE dbo.shop_data_export SET status='running' WHERE id=(
                    SELECT id FROM dbo.shop_data_export WHERE status IN ('queued','running')
                    ORDER BY (status='running') DESC,created_at,id LIMIT 1
                ) RETURNING
                """ + " " + Fields, cancellationToken: ct));
            if (task is not null) await GenerateAsync(db, task, ct);
        }
        finally
        {
            await db.ExecuteAsync("SELECT pg_advisory_unlock(@WorkerLock)", new { WorkerLock });
        }
    }

    private async Task GenerateAsync(NpgsqlConnection db, ShopDataExportTask task, CancellationToken ct)
    {
        var id = task.Id;
        var path = FilePath(task.ShopId, id);
        var tmp = path + ".tmp";
        try
        {
            var ownership = await repository.GetShopOwnershipAsync(task.ShopId, ct);
            if (!ownership.Active || ownership.OwnerPersonGuid != task.OwnerId)
                throw new InvalidOperationException("导出任务的店铺归属已变更。");

            var catalog = await runtime.OpenAsync(task.ShopId, ct);
            await using var shop = new NpgsqlConnection(catalog.ConnectionString);
            var document = await ShopDataExportRows.BuildAsync(shop, task, ct);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Delete(tmp);
            await using (var file = ShopReportExportEndpoints.CreatePrivateExportFile(tmp))
                await CsvReportWriter.WriteAsync(file, document, ct);
            File.Move(tmp, path, overwrite: true);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.shop_data_export SET status='succeeded',row_count=@RowCount,
                    expires_at=clock_timestamp()+interval '24 hours',token_hash=@hash WHERE id=@id
                """, new { id, document.RowCount, hash = Hash(Token(id)) }, cancellationToken: ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            // If acknowledgement was lost, leave the completed file for the succeeding row or recovery.
            var state = await db.ExecuteScalarAsync<string>(new CommandDefinition(
                "SELECT status FROM dbo.shop_data_export WHERE id=@id", new { id }, cancellationToken: ct));
            if (state == "succeeded") return;
            File.Delete(tmp);
            File.Delete(path);
            logger.LogWarning("Shop data export {TaskId} failed: {Kind}", task.Id, error.GetType().Name);
            var message = error is ShopOperationException { Type: "export_too_large" }
                ? "导出超过 100,000 行，请缩小日期范围。" : "导出未完成，请稍后创建新任务。";
            await db.ExecuteAsync(new CommandDefinition(
                "UPDATE dbo.shop_data_export SET status='failed',error=@message WHERE id=@id",
                new { id, message }, cancellationToken: ct));
        }
    }

    private async Task ExpireAsync(NpgsqlConnection db, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        var expired = await db.QueryAsync<ShopDataExportTask>(new CommandDefinition(Tasks +
            "WHERE status='succeeded' AND expires_at<=now() ORDER BY expires_at LIMIT 50 FOR UPDATE SKIP LOCKED",
            transaction: tx, cancellationToken: ct));
        foreach (var task in expired)
        {
            File.Delete(FilePath(task.ShopId, task.Id));
            await db.ExecuteAsync(new CommandDefinition(
                "UPDATE dbo.shop_data_export SET status='expired' WHERE id=@Id", new { task.Id }, tx, cancellationToken: ct));
            await AuditAsync(db, tx, task.Id, "export-expired", null, ct);
        }
        await tx.CommitAsync(ct);
    }
}

internal sealed class ShopDataExportWorker(ShopDataExports exports, ILogger<ShopDataExportWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            do
            {
                try { await exports.RunNextAsync(stoppingToken); }
                catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Shop data export poll failed: {Kind}", error.GetType().Name);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
