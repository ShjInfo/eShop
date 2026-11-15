using System.Globalization;
using Dapper;
using eShop.ServiceDefaults;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class GovernanceLedgerEndpoints
{
    private sealed record Line(string Category, decimal Amount);
    private sealed record ImportInput(string Month, string SourceReference, Line[] Lines);
    private sealed record CloseInput(string Month, int CoveredShops, int EligibleShops, decimal ServiceFeeRate, string SourceReference);
    private sealed record MonthInput(string Month, string? Reason);
    private sealed record Snapshot(DateTime? PublishedAt);
    private sealed record Change(string Month, string Action, string? Reason = null, string? SourceReference = null,
        Line[]? Lines = null, int CoveredShops = 0, int EligibleShops = 0, decimal ServiceFeeRate = 0);

    private static void MapCloseEndpoints(RouteGroupBuilder ledger)
    {
        ledger.MapPost("/lines/import", (HttpContext context, IConfiguration config, ImportInput input, CancellationToken ct) =>
            ApplyAsync(context, config, new(input.Month, "import", SourceReference: input.SourceReference, Lines: input.Lines), ct));
        ledger.MapPost("/close", (HttpContext context, IConfiguration config, CloseInput input, CancellationToken ct) =>
            ApplyAsync(context, config, new(input.Month, "close", SourceReference: input.SourceReference,
                CoveredShops: input.CoveredShops, EligibleShops: input.EligibleShops, ServiceFeeRate: input.ServiceFeeRate), ct));
        ledger.MapPost("/publish", (HttpContext context, IConfiguration config, MonthInput input, CancellationToken ct) =>
            ApplyAsync(context, config, new(input.Month, "publish"), ct));
        ledger.MapPost("/reopen", (HttpContext context, IConfiguration config, MonthInput input, CancellationToken ct) =>
            ApplyAsync(context, config, new(input.Month, "reopen", input.Reason), ct));
    }

    private static async Task<IResult> ApplyAsync(HttpContext context, IConfiguration config, Change change, CancellationToken ct)
    {
        if (context.User.IsInRole("Guests")) return Results.Unauthorized();
        var actor = context.User.FindFirst("sub")?.Value ??
            context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!context.User.IsInRole(SystemAdministrator.Role) || !context.User.IsInRole("Registered") ||
            string.IsNullOrWhiteSpace(actor)) return Results.Forbid();
        if (!DateOnly.TryParseExact(change.Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var month) || change.Month != month.ToString("yyyy-MM", CultureInfo.InvariantCulture))
            return Results.BadRequest();
        var source = change.SourceReference?.Trim();
        var reason = change.Reason?.Trim();
        if (change.Action is "close" or "import" && (string.IsNullOrEmpty(source) || source.Length > 200))
            return Results.BadRequest();
        if (change.Action == "reopen" && (string.IsNullOrEmpty(reason) || reason.Length > 1000))
            return Results.BadRequest();
        if (change.Action == "close" && (change.CoveredShops < 0 || change.EligibleShops < change.CoveredShops ||
            change.ServiceFeeRate is < 0 or > FeeCap || decimal.Round(change.ServiceFeeRate,6) != change.ServiceFeeRate))
            return Results.BadRequest();
        if (change.Action == "import" && (change.Lines is not { Length: > 0 and <= 10000 } ||
            change.Lines.Any(line => line is null || line.Category is not ("revenue" or "cost") ||
                decimal.Round(line.Amount,2) != line.Amount || line.Amount is <= -100000000000000m or >= 100000000000000m)))
            return Results.BadRequest();

        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var args = new { month, source, actor, reason, change.Action, change.CoveredShops, change.EligibleShops, change.ServiceFeeRate };
        Task<int> Execute(string sql, object? parameters = null) => db.ExecuteAsync(new CommandDefinition(sql, parameters ?? args, tx, cancellationToken:ct));
        await Execute("SELECT pg_advisory_xact_lock(751039, @month - DATE '2000-01-01')");
        var snapshot = await db.QuerySingleOrDefaultAsync<Snapshot>(new CommandDefinition(
            "SELECT published_at AS PublishedAt FROM dbo.platform_pnl_monthly WHERE month_start=@month", args, tx, cancellationToken:ct));
        var before = snapshot is null ? "open" : snapshot.PublishedAt is null ? "closed" : "published";
        var after = before;
        DateTime? publishedAt = snapshot?.PublishedAt;
        if (before == "published" && change.Action is "import" or "close")
            return Results.Conflict(new { detail = "已发布月份须先重开。" });

        switch (change.Action)
        {
            case "import":
                var existing = await db.QueryAsync<Line>(new CommandDefinition("""
                    SELECT category,amount FROM dbo.platform_pnl_line WHERE month_start=@month AND source_reference=@source
                    ORDER BY category COLLATE "C",amount
                    """, args, tx, cancellationToken:ct));
                var lines = change.Lines!.OrderBy(line => line.Category,StringComparer.Ordinal).ThenBy(line => line.Amount).ToArray();
                if (existing.SequenceEqual(lines)) return Results.Ok(new { change.Month, changed = false });
                await Execute("DELETE FROM dbo.platform_pnl_line WHERE month_start=@month AND source_reference=@source");
                await Execute("""
                    INSERT INTO dbo.platform_pnl_line(month_start,category,amount,source_reference,imported_by)
                    SELECT @month,category,amount,@source,@actor FROM unnest(@categories,@amounts) AS l(category,amount)
                    """, new { month, source, actor, categories = lines.Select(line => line.Category).ToArray(),
                        amounts = lines.Select(line => line.Amount).ToArray() });
                await Execute("DELETE FROM dbo.platform_pnl_monthly WHERE month_start=@month");
                after = "open";
                break;
            case "close":
                var count = await Execute("""
                    INSERT INTO dbo.platform_pnl_monthly(month_start,revenue,cost,covered_shops,eligible_shops,
                        service_fee_rate,source_reference,published_at)
                    SELECT @month,coalesce(sum(amount) FILTER (WHERE category='revenue'),0),
                        coalesce(sum(amount) FILTER (WHERE category='cost'),0),@CoveredShops,@EligibleShops,
                        @ServiceFeeRate,@source,NULL
                    FROM dbo.platform_pnl_line WHERE month_start=@month
                    HAVING count(*) FILTER (WHERE source_reference=@source)>0
                    ON CONFLICT (month_start) DO UPDATE SET revenue=excluded.revenue,cost=excluded.cost,
                      covered_shops=excluded.covered_shops,eligible_shops=excluded.eligible_shops,
                      service_fee_rate=excluded.service_fee_rate,source_reference=excluded.source_reference,published_at=NULL
                    """);
                if (count == 0) return Results.Conflict(new { detail = "请先导入对应财务批次明细。" });
                after = "closed";
                break;
            case "publish":
                if (snapshot is null) return Results.Conflict(new { detail = "请先月结。" });
                if (publishedAt.HasValue) return Results.Ok(new { change.Month, publishedAt, changed = false });
                publishedAt = await db.ExecuteScalarAsync<DateTime>(new CommandDefinition("""
                    UPDATE dbo.platform_pnl_monthly SET published_at=now() WHERE month_start=@month RETURNING published_at
                    """, args, tx, cancellationToken:ct));
                after = "published";
                break;
            case "reopen":
                if (before != "published") return Results.Conflict(new { detail = "仅已发布月份可重开。" });
                publishedAt = null;
                after = "closed";
                break;
        }

        await Execute("""
            INSERT INTO dbo.platform_pnl_close_audit(month_start,action,actor,reason,before_state,after_state)
            VALUES(@month,@Action,@actor,@reason,@before,@after)
            """, new { month, change.Action, actor, reason = reason ?? source, before, after });
        if (change.Action == "reopen") await Execute("UPDATE dbo.platform_pnl_monthly SET published_at=NULL WHERE month_start=@month");
        await tx.CommitAsync(ct);
        return Results.Ok(new { change.Month, publishedAt, changed = true, state = after });
    }
}
