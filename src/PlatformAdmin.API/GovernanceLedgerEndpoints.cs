using System.Globalization;
using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class GovernanceLedgerEndpoints
{
    private const decimal FeeCap = .03m;
    private sealed record SourceRow(decimal Revenue, decimal Cost, int CoveredShops, int EligibleShops, decimal ServiceFeeRate, string SourceReference, DateTime PublishedAt);

    internal static void MapGovernanceLedger(this WebApplication app)
    {
        var ledger = app.MapGroup("/api/governance/ledger").RequireAuthorization();
        ledger.MapGet("", QueryAsync);
        ledger.MapGet("/export", QueryAsync);
        MapCloseEndpoints(ledger);
        MapLedgerStatus(ledger);
    }

    private static async Task<IResult> QueryAsync(HttpContext context, IConfiguration configuration, string month,
        string? format, CancellationToken ct)
    {
        if (!GovernanceAccess.Registered(context.User)) return Results.Forbid();
        await using var db = new NpgsqlConnection(configuration.GetConnectionString("platformdb"));
        if (!await GovernanceAccess.CanReadAsync(context.User, db, null, ledger: true, ct)) return Results.Forbid();
        context.Response.Headers.CacheControl = "no-store";
        var export = context.Request.Path.Value!.EndsWith("/export", StringComparison.OrdinalIgnoreCase);
        if (export && format is not ("csv" or "pdf")) return Results.BadRequest();
        if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var period)) return Results.BadRequest();
        var row = await db.QuerySingleOrDefaultAsync<SourceRow>(new CommandDefinition("""
            SELECT revenue,cost,covered_shops AS CoveredShops,eligible_shops AS EligibleShops,
                   service_fee_rate AS ServiceFeeRate,source_reference AS SourceReference,published_at AS PublishedAt
            FROM dbo.platform_pnl_monthly WHERE month_start=@period AND published_at<=now()
            """, new { period }, cancellationToken:ct));
        if (row is null) return Results.Problem("该月平台账本尚未发布。", statusCode: 404);
        decimal? coverageRate = row.EligibleShops == 0 ? null :
            decimal.Round((decimal)row.CoveredShops / row.EligibleShops, 6, MidpointRounding.AwayFromZero);
        var generatedAt = DateTimeOffset.UtcNow;
        if (!export) return Results.Ok(new
        {
            month, row.Revenue, row.Cost, netIncome = row.Revenue - row.Cost, coverageRate,
            row.CoveredShops, row.EligibleShops, row.ServiceFeeRate, feeCap = FeeCap, row.SourceReference, row.PublishedAt, generatedAt
        });

        static string Rate(decimal? rate) => rate.HasValue
            ? rate.Value.ToString("0.##%", CultureInfo.InvariantCulture) : "不适用";
        object?[][] rows =
        [
            ["月份", month], ["生成时间（UTC）", generatedAt.ToString("O", CultureInfo.InvariantCulture)],
            ["收入（元）", row.Revenue], ["成本（元）", row.Cost], ["净收益（元）", row.Revenue - row.Cost],
            ["覆盖店铺数", row.CoveredShops.ToString(CultureInfo.InvariantCulture)], ["应覆盖店铺数", row.EligibleShops.ToString(CultureInfo.InvariantCulture)],
            ["数据来源", row.SourceReference], ["发布时间（UTC）", row.PublishedAt.ToString("O", CultureInfo.InvariantCulture)],
            ["覆盖率", Rate(coverageRate)], ["服务费率", Rate(row.ServiceFeeRate)], ["费率上限", Rate(FeeCap)]
        ];
        var exportRows = format == "pdf" ? rows[2..] : rows;
        var report = new ReportDocument("平台公开月度账本", month, generatedAt, ["项目", "数值"], exportRows.Length, exportRows, []);
        using var stream = new MemoryStream();
        if (format == "csv") await CsvReportWriter.WriteAsync(stream, report, ct);
        else PdfReportWriter.Write(stream, report, "平台", ct);
        return Results.File(stream.ToArray(), format == "csv" ? "text/csv; charset=utf-8" : "application/pdf",
            $"platform-ledger-{month}.{format}");
    }
}
