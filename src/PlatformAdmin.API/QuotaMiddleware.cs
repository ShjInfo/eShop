using System.Globalization;
using System.Security.Claims;
using Dapper;
using eShop.ServiceDefaults;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record Quota(string Metric, string? ShopRouteParameter = null, bool ReadOnly = false);
internal sealed record QuotaDecision(long Limit, long Count, string Kind);

internal static class QuotaMonth
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    internal static DateOnly Start(DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, Zone);
        return new(local.Year, local.Month, 1);
    }

    internal static DateTimeOffset Reset(DateOnly period)
    {
        var midnight = period.AddMonths(1).ToDateTime(TimeOnly.MinValue);
        return new(midnight, Zone.GetUtcOffset(midnight));
    }
}

internal sealed class QuotaRepository(IConfiguration configuration)
{
    internal NpgsqlConnection Connect() => new(configuration.GetConnectionString("platformdb"));

    internal async Task<int?> ResolveOwnedShopAsync(Guid personId, CancellationToken ct)
    {
        const string sql = """
            SELECT s.id FROM dbo.shop s JOIN dbo.person p ON p.id=s.ownerid
            WHERE p.personguid=@personId AND p.active AND NOT p.deleted AND NOT s.isdisabled
            ORDER BY s.id LIMIT 2
            """;
        await using var db = Connect();
        var ids = (await db.QueryAsync<int>(new CommandDefinition(sql, new { personId }, cancellationToken: ct))).AsList();
        return ids.Count == 1 ? ids[0] : null;
    }

    internal async Task<QuotaDecision> ReadAsync(string subjectType, string subjectId, string metric,
        DateOnly periodStart, CancellationToken ct)
    {
        const string sql = """
            SELECT p.free_limit AS "Limit",COALESCE(u.count,0) count,'observe' kind
            FROM billing.quota_plan p
            LEFT JOIN billing.shop_plan s ON @subjectType='shop' AND s.shop_id::text=@subjectId
            LEFT JOIN billing.usage_counter u ON u.subject_type=@subjectType AND u.subject_id=@subjectId
                AND u.metric=@metric AND u.period_start=@periodStart
            WHERE p.metric=@metric AND p.code=COALESCE(s.plan_code,'free')
            """;
        await using var db = Connect();
        return await db.QuerySingleAsync<QuotaDecision>(new CommandDefinition(sql,
            new { subjectType, subjectId, metric, periodStart }, cancellationToken: ct));
    }

    internal async Task<QuotaDecision> CountAsync(string subjectType, string subjectId, string actor, string metric,
        DateOnly periodStart, string path, CancellationToken ct)
    {
        const string sql = """
            WITH plan AS MATERIALIZED (
                SELECT p.free_limit,
                       CASE WHEN p.overage_unit_price > 0 THEN COALESCE(s.overage_override,p.overage_enabled)
                            ELSE false END AS overage_enabled,
                       p.overage_unit_price,p.currency
                FROM billing.quota_plan p
                LEFT JOIN billing.shop_plan s ON @subjectType='shop' AND s.shop_id::text=@subjectId
                WHERE p.metric=@metric AND p.code=COALESCE(s.plan_code,'free')
            ), counted AS (
                INSERT INTO billing.usage_counter AS u
                    (subject_type,subject_id,metric,period_start,count,overage_count)
                SELECT @subjectType,@subjectId,@metric,@periodStart,1,
                    CASE WHEN free_limit=0 AND overage_enabled THEN 1 ELSE 0 END FROM plan
                ON CONFLICT (subject_type,subject_id,metric,period_start)
                DO UPDATE SET count=u.count+1,
                    overage_count=u.overage_count+CASE WHEN u.count >= (SELECT free_limit FROM plan)
                        AND (SELECT overage_enabled FROM plan) THEN 1 ELSE 0 END
                RETURNING count
            ), decision AS (
                SELECT free_limit AS "Limit",count,
                    CASE WHEN count<=free_limit THEN 'allow' WHEN overage_enabled THEN 'overage' ELSE 'reject' END kind,
                    overage_unit_price,currency
                FROM counted CROSS JOIN plan
            ), event AS (
                INSERT INTO billing.usage_event(subject_type,subject_id,metric,period_start,kind,path,actor,unit_price,currency)
                SELECT @subjectType,@subjectId,@metric,@periodStart,kind,@path,@actor,
                    CASE WHEN kind='overage' THEN overage_unit_price ELSE 0 END,currency
                FROM decision
            )
            SELECT "Limit",count,kind FROM decision
            """;
        await using var db = Connect();
        return await db.QuerySingleAsync<QuotaDecision>(new CommandDefinition(sql,
            new { subjectType, subjectId, actor, metric, periodStart, path }, cancellationToken: ct));
    }

    internal async Task CloseAsync(DateOnly currentPeriod, CancellationToken ct)
    {
        const string sql = """
            INSERT INTO billing.overage_receivable(subject_type,subject_id,metric,period_start,currency,quantity,amount)
            SELECT subject_type,subject_id,metric,period_start,currency,count(*),round(sum(unit_price),2)
            FROM billing.usage_event WHERE kind='overage' AND period_start<@currentPeriod
            GROUP BY subject_type,subject_id,metric,period_start,currency
            ON CONFLICT (subject_type,subject_id,metric,period_start,currency) DO UPDATE
            SET quantity=excluded.quantity,amount=excluded.amount
            WHERE billing.overage_receivable.quantity<excluded.quantity
            """;
        await using var db = Connect();
        await db.ExecuteAsync(new CommandDefinition(sql, new { currentPeriod }, cancellationToken: ct));
    }
}

internal sealed class QuotaCloseWorker(QuotaRepository repository, TimeProvider clock, ILogger<QuotaCloseWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15), clock);
        do
        {
            try { await repository.CloseAsync(QuotaMonth.Start(clock.GetUtcNow()), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogError(error, "Unable to close quota receivables"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

internal sealed class QuotaMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, QuotaRepository repository, TimeProvider clock)
    {
        var quota = context.GetEndpoint()?.Metadata.GetMetadata<Quota>();
        if (quota is null)
        {
            await next(context);
            return;
        }

        var actor = context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (context.User.Identity?.IsAuthenticated != true || context.User.IsInRole("Guests") || string.IsNullOrWhiteSpace(actor))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var subjectType = "user";
        var subjectId = actor;
        if (quota.ShopRouteParameter is { } route && int.TryParse(Convert.ToString(context.Request.RouteValues[route]), out var shopId))
        {
            if (await ShopDataExportEndpoints.AuthorizeAsync(shopId, context, context.RequestAborted) is { } denied)
            {
                await denied.ExecuteAsync(context);
                return;
            }
            subjectType = "shop";
            subjectId = shopId.ToString(CultureInfo.InvariantCulture);
            context.Items[typeof(QuotaMiddleware)] = shopId;
        }
        else if (await PlatformMessageAccess.CheckAsync(context) is { } denied)
        {
            await denied.ExecuteAsync(context);
            return;
        }
        else
        {
            if (context.Request.Headers.TryGetValue("X-Quota-Shop", out var requested))
            {
                if (requested.Count != 1 || !int.TryParse(requested[0], NumberStyles.None, CultureInfo.InvariantCulture, out var selected) || selected <= 0)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }
                if (await ShopDataExportEndpoints.AuthorizeShopAsync(selected, context, context.RequestAborted) is { } forbidden)
                {
                    await forbidden.ExecuteAsync(context);
                    return;
                }
                subjectType = "shop";
                subjectId = selected.ToString(CultureInfo.InvariantCulture);
            }
            else if (AccountPermissions.CanManageShop(context.User) &&
                Guid.TryParse(context.User.FindFirstValue("global_person_id"), out var personId) &&
                await repository.ResolveOwnedShopAsync(personId, context.RequestAborted) is { } ownedShop)
            {
                subjectType = "shop";
                subjectId = ownedShop.ToString(CultureInfo.InvariantCulture);
            }
            context.Items[typeof(QuotaMiddleware)] = true;
        }

        var period = QuotaMonth.Start(clock.GetUtcNow());
        var result = quota.ReadOnly
            ? await repository.ReadAsync(subjectType, subjectId, quota.Metric, period, context.RequestAborted)
            : await repository.CountAsync(subjectType, subjectId, actor, quota.Metric, period,
                context.Request.Path.Value ?? "", context.RequestAborted);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Quota-Limit"] = result.Limit.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["X-Quota-Remaining"] = Math.Max(0, result.Limit - result.Count).ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["X-Quota-Reset"] = QuotaMonth.Reset(period).ToString("O", CultureInfo.InvariantCulture);
        context.Response.Headers["X-Quota-Metric"] = quota.Metric;
        if (result.Kind == "reject")
        {
            await Results.Json(new { code = "quota_exceeded", detail = "本月额度已用完，请联系平台升级额度。", contact = "平台客服" },
                statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
