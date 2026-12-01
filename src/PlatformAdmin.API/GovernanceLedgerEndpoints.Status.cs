using System.Globalization;
using Dapper;
using eShop.PlatformBilling;
using eShop.ServiceDefaults;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class GovernanceLedgerEndpoints
{
    internal static void MapLedgerStatus(RouteGroupBuilder ledger) => ledger.MapGet("/status", StatusAsync);

    private static async Task<IResult> StatusAsync(HttpContext context, IConfiguration config, string month, CancellationToken ct)
    {
        if (context.User.IsInRole("Guests")) return Results.Unauthorized();
        if (!context.User.IsInRole(SystemAdministrator.Role) || !context.User.IsInRole("Registered")) return Results.Forbid();
        if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || month != start.ToString("yyyy-MM", CultureInfo.InvariantCulture))
            return Results.BadRequest();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        var row = await db.QuerySingleAsync<MonthlyRow>(new CommandDefinition("""
            SELECT coalesce(m.revenue,l.revenue,0) Revenue, coalesce(m.cost,l.cost,0) Cost,
                coalesce(m.covered_shops,0) CoveredShops, coalesce(m.eligible_shops,0) EligibleShops,
                coalesce(m.service_fee_rate,0) ServiceFeeRate, m.source_reference SourceReference,
                m.published_at PublishedAt, m.month_start IS NOT NULL HasSnapshot, l.line_count LineCount
            FROM (
                SELECT count(*)::integer line_count, sum(amount) FILTER (WHERE category='revenue') revenue,
                    sum(amount) FILTER (WHERE category='cost') cost
                FROM dbo.platform_pnl_line WHERE month_start=@start
            ) l
            LEFT JOIN dbo.platform_pnl_monthly m ON m.month_start=@start
            """, new { start }, cancellationToken: ct));
        var state = !row.HasSnapshot ? (row.LineCount == 0 ? "empty" : "open") : row.PublishedAt is null ? "closed" : "published";
        return Results.Ok(new PlatformLedgerMonthStatus(month, state, row.Revenue, row.Cost,
            row.Revenue - row.Cost, row.CoveredShops, row.EligibleShops,
            row.ServiceFeeRate, row.SourceReference, row.PublishedAt, row.LineCount));
    }

    private sealed record MonthlyRow(decimal Revenue, decimal Cost, int CoveredShops, int EligibleShops,
        decimal ServiceFeeRate, string? SourceReference, DateTime? PublishedAt, bool HasSnapshot, int LineCount);
}
