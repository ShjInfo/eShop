using System.Security.Claims;
using System.Text.Json;
using Dapper;
using eShop.Festivals;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private static readonly JsonSerializerOptions FestivalJson = new(JsonSerializerDefaults.Web);
    private sealed record FestivalRow(string DraftJson, string? PublishedJson, long Revision, DateTime UpdatedOnUtc);
    private static FestivalEditor Festival(FestivalRow row) => new(JsonSerializer.Deserialize<PlatformFestival>(row.DraftJson, FestivalJson)!,
        row.PublishedJson is null ? null : JsonSerializer.Deserialize<PlatformFestival>(row.PublishedJson, FestivalJson), row.Revision, new(DateTime.SpecifyKind(row.UpdatedOnUtc, DateTimeKind.Utc)));
    public async Task<FestivalEditor[]> ReadFestivals(CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        return (await db.QueryAsync<FestivalRow>(new CommandDefinition("SELECT draftjson::text DraftJson,publishedjson::text PublishedJson,revision Revision,updatedonutc UpdatedOnUtc FROM dbo.platformfestival ORDER BY (draftjson->>'date'),id", cancellationToken: ct))).Select(Festival).ToArray();
    }
    public async Task<FestivalEditor> SaveFestival(Guid id, SavePlatformFestival request, Guid actor, CancellationToken ct)
    {
        PlatformFestivalRules.Validate(request.Draft);
        if (id != request.Draft.Id || request.ExpectedRevision < 0) throw new ArgumentException("节日标识或版本无效。");
        await using var db = new NpgsqlConnection(_connectionString); await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))", new { key = "festival:" + id }, tx, cancellationToken: ct));
        var current = await db.QuerySingleOrDefaultAsync<FestivalRow>(new CommandDefinition("SELECT draftjson::text DraftJson,publishedjson::text PublishedJson,revision Revision,updatedonutc UpdatedOnUtc FROM dbo.platformfestival WHERE id=@id FOR UPDATE", new { id }, tx, cancellationToken: ct));
        if ((current?.Revision ?? 0) != request.ExpectedRevision) throw new ShopRegistrationException("节日配置已被修改，请重新读取后编辑。", 409);
        var json = JsonSerializer.Serialize(request.Draft, FestivalJson);
        var published = request.Publish ? json : current?.PublishedJson;
        var revision = request.ExpectedRevision + 1; var now = DateTime.UtcNow;
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.platformfestival(id,draftjson,publishedjson,revision,updatedonutc,updatedby)
            VALUES(@id,CAST(@json AS jsonb),CAST(@published AS jsonb),@revision,@now,@actor)
            ON CONFLICT(id) DO UPDATE SET draftjson=EXCLUDED.draftjson,publishedjson=EXCLUDED.publishedjson,revision=EXCLUDED.revision,updatedonutc=EXCLUDED.updatedonutc,updatedby=EXCLUDED.updatedby;
            INSERT INTO dbo.platformfestivalaudit(festivalid,revision,actor,published,payload,createdonutc)
            VALUES(@id,@revision,@actor,@publish,CAST(@json AS jsonb),@now);
            """, new { id, json, published, revision, now, actor, publish = request.Publish }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct); return Festival(new(json, published, revision, now));
    }
    internal static async Task InitializeFestivals(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct)
    {
        await db.ExecuteAsync(new CommandDefinition("""
            CREATE TABLE IF NOT EXISTS dbo.platformfestival(id uuid PRIMARY KEY,draftjson jsonb NOT NULL,publishedjson jsonb NULL,revision bigint NOT NULL,updatedonutc timestamptz NOT NULL,updatedby uuid NULL);
            CREATE TABLE IF NOT EXISTS dbo.platformfestivalaudit(id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,festivalid uuid NOT NULL,revision bigint NOT NULL,actor uuid NOT NULL,published boolean NOT NULL,payload jsonb NOT NULL,createdonutc timestamptz NOT NULL,UNIQUE(festivalid,revision));
            """, transaction: tx, cancellationToken: ct));
        await using var seed = typeof(PlatformAdminRepository).Assembly.GetManifestResourceStream("PlatformAdmin.API.Seeds.festivals-2026.json")!;
        var entries = await JsonSerializer.DeserializeAsync<PlatformFestival[]>(seed, FestivalJson, ct) ?? [];
        foreach (var item in entries)
        {
            PlatformFestivalRules.Validate(item); var json = JsonSerializer.Serialize(item, FestivalJson);
            await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.platformfestival(id,draftjson,publishedjson,revision,updatedonutc) VALUES(@id,CAST(@json AS jsonb),CAST(@json AS jsonb),1,now()) ON CONFLICT(id) DO NOTHING", new { id = item.Id, json }, tx, cancellationToken: ct));
        }
    }
}

public static class PlatformFestivalEndpoints
{
    public static void MapPlatformFestivals(this WebApplication app)
    {
        app.MapGet("/api/festivals/style.css",()=>Results.Text(FestivalPresentation.Css,"text/css; charset=utf-8")).AllowAnonymous();
        app.MapGet("/api/festivals/calendar", async (int year, int month, HttpContext c, PlatformAdminRepository repo, Microsoft.Extensions.Caching.Memory.IMemoryCache cache) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            if (year is < StreetCalendarRules.MinYear or > StreetCalendarRules.MaxYear || month is < 1 or > 12) return Results.BadRequest("日历月份无效。");
            var published = (await repo.ReadFestivals(c.RequestAborted)).Where(x => x.Published is not null).Select(x => x.Published!);
            return Results.Ok(StreetAlmanacProvider.Enrich(StreetCalendarRules.Month(year, month, published, DateTimeOffset.UtcNow), cache));
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
        app.MapGet("/api/festivals/calendar.js", () => Results.Text(StreetCalendarPresentation.Script, "text/javascript; charset=utf-8")).AllowAnonymous();
        app.MapGet("/api/festivals/calendar.css", () => Results.Text(StreetCalendarPresentation.Css, "text/css; charset=utf-8")).AllowAnonymous();
        app.MapGet("/api/festivals/public", async (HttpContext c, PlatformAdminRepository repo) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            return Results.Ok(PlatformFestivalRules.Display((await repo.ReadFestivals(c.RequestAborted)).Where(x => x.Published is not null).Select(x => x.Published!), DateTimeOffset.UtcNow));
        }).AllowAnonymous();
        var admin = app.MapGroup("/api/platform/festivals").RequireAuthorization();
        admin.AddEndpointFilter(async (context, next) =>
        {
            var c = context.HttpContext; c.Response.Headers.CacheControl = "no-store";
            var repo = c.RequestServices.GetRequiredService<PlatformAdminRepository>();
            if (!Guid.TryParse(c.User.FindFirstValue("global_person_id"), out var actor) || !await repo.IsPlatformAdminAsync(actor, c.RequestAborted)) return Results.Forbid();
            c.Items["festival-actor"] = actor;
            try { return await next(context); }
            catch (ArgumentException e) { return Results.Problem(e.Message, statusCode: 400); }
            catch (ShopRegistrationException e) { return Results.Problem(e.Message, statusCode: e.StatusCode); }
        });
        admin.MapGet("", async (PlatformAdminRepository repo, CancellationToken ct) => Results.Ok(await repo.ReadFestivals(ct)));
        admin.MapPut("/{id:guid}", async (Guid id, SavePlatformFestival request, HttpContext c, PlatformAdminRepository repo) => Results.Ok(await repo.SaveFestival(id, request, (Guid)c.Items["festival-actor"]!, c.RequestAborted)));
    }
}
