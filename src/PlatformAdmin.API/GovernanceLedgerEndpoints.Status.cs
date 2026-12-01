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
        var row = await db.QuerySingleOrDefaultAsync<MonthlyRow>(new CommandDefinition("""
            SELECT revenue Revenue,cost Cost,covered_shops CoveredShops,eligible_shops EligibleShops,
                service_fee_rate ServiceFeeRate,source_reference SourceReference,published_at PublishedAt
            FROM dbo.platform_pnl_monthly WHERE month_start=@start
            """, new { start }, cancellationToken: ct));
        var lines = await db.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*)::integer FROM dbo.platform_pnl_line WHERE month_start=@start", new { start }, cancellationToken: ct));
        var state = row is null ? (lines == 0 ? "empty" : "open") : row.PublishedAt is null ? "closed" : "published";
        return Results.Ok(new PlatformLedgerMonthStatus(month, state, row?.Revenue ?? 0, row?.Cost ?? 0,
            (row?.Revenue ?? 0) - (row?.Cost ?? 0), row?.CoveredShops ?? 0, row?.EligibleShops ?? 0,
            row?.ServiceFeeRate ?? 0, row?.SourceReference, row?.PublishedAt, lines));
    }

    private sealed record MonthlyRow(decimal Revenue, decimal Cost, int CoveredShops, int EligibleShops,
        decimal ServiceFeeRate, string? SourceReference, DateTime? PublishedAt);
}
