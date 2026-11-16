using Dapper;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System.Security.Claims;
using System.Text.RegularExpressions;

namespace eShop.PlatformAdmin.API;

internal static partial class ShopContactEndpoints
{
    internal static void MapShopContacts(this WebApplication app)
    {
        var routes = app.MapGroup("/api/shops/{id:int}/contact").RequireAuthorization("ShopApplicant");
        routes.AddEndpointFilter(async (request, next) =>
        {
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(request);
        });
        routes.MapGet("", async (int id, HttpContext context, PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (await PlatformMessageAccess.CheckAsync(context) is { } denied) return denied;
            return await repo.ReadContactAsync(id, ct) is { } contact ? Results.Ok(contact) : Results.NotFound();
        });
        routes.MapGet("/qr", async (int id, HttpContext context, PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (await PlatformMessageAccess.CheckAsync(context) is { } denied) return denied;
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return await repo.ReadContactQrAsync(id, ct) is { } png ? Results.File(png, "image/png") : Results.NotFound();
        });
        routes.MapPost("/actions/{kind}", async (int id, string kind, HttpContext context,
            PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (kind is not ("phone" or "wechat" or "nav")) return Results.BadRequest();
            if (Actor(context) is not { } actor) return Results.Forbid();
            if (await PlatformMessageAccess.CheckAsync(context) is { } denied) return denied;
            var status = await repo.RecordContactActionAsync(id, actor, kind, ct);
            if (status == 429) context.Response.Headers.RetryAfter = "60";
            return status switch
            {
                200 => Results.NoContent(),
                429 => Results.Problem("联系操作过于频繁，请一分钟后再试。", statusCode: 429,
                    extensions: new Dictionary<string, object?> { ["code"] = "contact_rate_limited" }),
                _ => Results.NotFound()
            };
        });
        routes.MapGet("/settings", async (int id, HttpContext context, IAuthorizationService auth,
            PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (!await OwnsAsync(id, context, auth, repo, ct)) return Results.Forbid();
            return Results.Ok(await repo.ReadContactSettingsAsync(id, ct));
        });
        routes.MapPut("/settings", async (int id, ShopContactSettings input, HttpContext context,
            IAuthorizationService auth, PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (!await OwnsAsync(id, context, auth, repo, ct)) return Results.Forbid();
            var phone = Clean(input.Phone);
            var wechat = Clean(input.WeChatId);
            if ((phone is not null && !PhonePattern().IsMatch(phone))
                || (wechat is not null && !WechatPattern().IsMatch(wechat))
                || (input.Qr is not null && !IsPng(input.Qr)))
                return Results.Problem("请输入有效电话、微信号，并上传不超过 256 KiB 的 PNG 二维码。", statusCode: 400);
            var revision = Guid.NewGuid();
            await repo.SubmitContactAsync(id, input with { Phone = phone, WeChatId = wechat, Revision = revision },
                Actor(context)!, ct);
            return Results.Ok(new { revision });
        }).WithMetadata(new RequestSizeLimitAttribute(384 * 1024));

        var review = app.MapGroup("/api/platform/shops/{id:int}/contact").RequireAuthorization("PlatformAdmin");
        review.MapGet("", async (int id, PlatformAdminRepository repo, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return await repo.ReadContactSettingsAsync(id, ct, pendingOnly: true) is { } draft
                ? Results.Ok(draft) : Results.NotFound();
        });
        review.MapPost("/review", async (int id, ShopContactReview input, HttpContext context,
            PlatformAdminRepository repo, CancellationToken ct) =>
        {
            if (Actor(context) is not { } actor) return Results.Forbid();
            return await repo.ReviewContactAsync(id, input, actor, ct) ? Results.NoContent() : Results.Conflict();
        });
    }

    private static string? Actor(HttpContext context) =>
        context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);

    private static async Task<bool> OwnsAsync(int id, HttpContext context, IAuthorizationService auth,
        PlatformAdminRepository repo, CancellationToken ct) =>
        Actor(context) is not null &&
        (await auth.AuthorizeAsync(context.User, await repo.GetShopOwnershipAsync(id, ct), OwnershipRequirement.Shop)).Succeeded;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsPng(byte[] image) =>
        image.Length is >= 33 and <= 262144 &&
        image.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
        image.AsSpan(12, 4).SequenceEqual("IHDR"u8) &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(16)) is > 0 and <= 1024 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(20)) is > 0 and <= 1024;

    [GeneratedRegex(@"\A(?:1[0-9]{10}|\+[1-9][0-9]{7,14})\z")]
    private static partial Regex PhonePattern();
    [GeneratedRegex(@"\A[a-zA-Z0-9_-]{1,64}\z")]
    private static partial Regex WechatPattern();
}

internal sealed record ShopContactSettings(string? Phone, string? WeChatId, byte[]? Qr,
    bool ShowPhone, bool ShowWechat, Guid? Revision = null);
internal sealed record ShopContactReview(Guid Revision, bool Approved);
internal sealed record PublicShopContact(string? Phone, string? WeChatId, string? WeChatQrUrl);

public sealed partial class PlatformAdminRepository
{
    private const string ContactVisible = """
        FROM dbo.shop s JOIN dbo.person p ON p.id=s.ownerid AND p.active AND NOT p.deleted
        JOIN LATERAL (
            SELECT status,latitude,longitude FROM dbo.shopapplication a WHERE a.shopid=s.id
            ORDER BY a.createdonutc DESC,a.id DESC LIMIT 1
        ) latest ON latest.status=2
        WHERE s.id=@id AND NOT s.isdisabled
        """;

    internal async Task<PublicShopContact?> ReadContactAsync(int id, CancellationToken ct)
    {
        const string sql = """
            SELECT CASE WHEN s.showphone THEN s.phone END Phone,
                CASE WHEN s.showwechat THEN s.wechatid END WeChatId,
                CASE WHEN s.showwechat AND s.wechatqr IS NOT NULL
                    THEN '/platform-admin-api/api/shops/'||s.id||'/contact/qr' END WeChatQrUrl
            """ + " " + ContactVisible;
        await using var db = new NpgsqlConnection(_connectionString);
        return await db.QuerySingleOrDefaultAsync<PublicShopContact>(new CommandDefinition(sql, new { id }, cancellationToken: ct));
    }

    internal async Task<byte[]?> ReadContactQrAsync(int id, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        return await db.QuerySingleOrDefaultAsync<byte[]>(new CommandDefinition(
            "SELECT s.wechatqr " + ContactVisible + " AND s.showwechat", new { id }, cancellationToken: ct));
    }

    internal async Task<ShopContactSettings?> ReadContactSettingsAsync(int id, CancellationToken ct, bool pendingOnly = false)
    {
        const string draft = """
            SELECT phone, wechat_id WeChatId, qr, show_phone ShowPhone, show_wechat ShowWechat, revision
            FROM dbo.shop_contact_pending WHERE shop_id=@id
            """;
        const string approved = """
            SELECT phone, wechatid WeChatId, wechatqr Qr, showphone, showwechat, NULL::uuid Revision
            FROM dbo.shop WHERE id=@id
            """;
        await using var db = new NpgsqlConnection(_connectionString);
        var pending = await db.QuerySingleOrDefaultAsync<ShopContactSettings>(new CommandDefinition(draft, new { id }, cancellationToken: ct));
        return pendingOnly || pending is not null ? pending :
            await db.QuerySingleOrDefaultAsync<ShopContactSettings>(new CommandDefinition(approved, new { id }, cancellationToken: ct));
    }

    internal async Task SubmitContactAsync(int id, ShopContactSettings input, string actor, CancellationToken ct)
    {
        const string sql = """
            UPDATE dbo.shop SET showphone=showphone AND @ShowPhone,showwechat=showwechat AND @ShowWechat WHERE id=@id;
            INSERT INTO dbo.shop_contact_pending(shop_id,revision,phone,wechat_id,qr,show_phone,show_wechat)
            VALUES (@id,@Revision,@Phone,@WeChatId,@Qr,@ShowPhone,@ShowWechat)
            ON CONFLICT (shop_id) DO UPDATE SET revision=EXCLUDED.revision,phone=EXCLUDED.phone,
                wechat_id=EXCLUDED.wechat_id,qr=EXCLUDED.qr,
                show_phone=EXCLUDED.show_phone,show_wechat=EXCLUDED.show_wechat;
            INSERT INTO dbo.shop_contact_audit(shop_id,actor,action) VALUES (@id,@actor,'submit');
            """;
        await using var db = new NpgsqlConnection(_connectionString);
        await db.ExecuteAsync(new CommandDefinition(sql,
            new { id, actor, input.Revision, input.Phone, input.WeChatId, input.Qr, input.ShowPhone, input.ShowWechat },
            cancellationToken: ct));
    }

    internal async Task<bool> ReviewContactAsync(int id, ShopContactReview input, string actor, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT id FROM dbo.shop WHERE id=@id FOR UPDATE", new { id }, tx, cancellationToken: ct));
        const string remove = """
            DELETE FROM dbo.shop_contact_pending WHERE shop_id=@id AND revision=@Revision
            RETURNING phone,wechat_id WeChatId,qr,show_phone ShowPhone,show_wechat ShowWechat,revision
            """;
        var pending = await db.QuerySingleOrDefaultAsync<ShopContactSettings>(
            new CommandDefinition(remove, new { id, input.Revision }, tx, cancellationToken: ct));
        if (pending is null) return false;
        if (input.Approved)
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.shop SET phone=@Phone,wechatid=@WeChatId,wechatqr=@Qr,
                    showphone=@ShowPhone,showwechat=@ShowWechat WHERE id=@id
                """, new { id, pending.Phone, pending.WeChatId, pending.Qr, pending.ShowPhone, pending.ShowWechat },
                tx, cancellationToken: ct));
        await AuditContactAsync(db, tx, id, actor, input.Approved ? "approve" : "reject", ct);
        await tx.CommitAsync(ct);
        return true;
    }

    internal async Task<int> RecordContactActionAsync(int id, string actor, string kind, CancellationToken ct)
    {
        var condition = kind switch
        {
            "phone" => "AND s.showphone AND s.phone IS NOT NULL",
            "wechat" => "AND s.showwechat AND (s.wechatid IS NOT NULL OR s.wechatqr IS NOT NULL)",
            _ => """
                 AND latest.latitude BETWEEN -90 AND 90 AND latest.longitude BETWEEN -180 AND 180
                 AND (latest.latitude <> 0 OR latest.longitude <> 0)
                 """
        };
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var args = new { id, actor };
        await db.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock(@id, hashtext(@actor))", args, tx, cancellationToken: ct));
        if (!await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 " + ContactVisible + " " + condition + ")", args, tx, cancellationToken: ct))) return 404;
        if (await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            SELECT count(*) FROM dbo.shop_contact_audit
            WHERE shop_id=@id AND actor=@actor AND action IN ('phone','wechat','nav')
                AND created_at > statement_timestamp() - interval '1 minute'
            """, args, tx, cancellationToken: ct)) >= 3) return 429;
        await AuditContactAsync(db, tx, id, actor, kind, ct);
        await tx.CommitAsync(ct);
        return 200;
    }

    private static Task AuditContactAsync(NpgsqlConnection db, NpgsqlTransaction tx, int id, string actor,
        string action, CancellationToken ct) =>
        db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.shop_contact_audit(shop_id,actor,action,created_at)
            VALUES (@id,@actor,@action,statement_timestamp())
            """, new { id, actor, action }, tx, cancellationToken: ct));
}
