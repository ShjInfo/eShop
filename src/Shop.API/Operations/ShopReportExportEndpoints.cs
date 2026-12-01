using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using static eShop.Shop.API.ShopReportEndpoints;

namespace eShop.Shop.API;

internal static class ShopReportExportEndpoints
{
    private const string Csv = "text/csv; charset=utf-8";
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string Pdf = "application/pdf";
    private static readonly SemaphoreSlim ExportSlots = new(2);

    internal static void MapShopReportExports(this RouteGroupBuilder group, Func<HttpContext, ShopOperationsRepository> repository) =>
        group.MapGet("/reports/{report}/export", (HttpContext context, string report) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, false,
                (db, actor, ct) => ExportAsync(context, db, actor, report, ct)));

    private static async Task<IResult> ExportAsync(HttpContext context, NpgsqlConnection db, Guid actor,
        string report, CancellationToken ct)
    {
        var query = context.Request.Query;
        if (report is not ("trial-balance" or "income-statement" or "balance-sheet" or "cash-flow" or "ledger"))
            throw ShopProcurement.Invalid("不支持的报表类型。");
        var format = Single(query, "format");
        var contentType = format switch
        {
            "csv" => Csv,
            "xlsx" => Xlsx,
            "pdf" => Pdf,
            _ => throw ShopProcurement.Invalid("导出格式请使用 csv、xlsx 或 pdf。")
        };
        var period = Single(query, "period");
        var from = Date(query, "from");
        var to = Date(query, "to");
        var accountId = ShopProcurementEndpoints.QueryNumber<long>(query, "accountId");
        var auxiliary = Single(query, "auxiliary");
        if (!await ExportSlots.WaitAsync(0, ct))
            throw Unavailable();

        FileStream? file = null;
        try
        {
            var generated = DateTimeOffset.UtcNow;
            var document = await ShopReportExport.BuildAsync(db, report, period, from, to, accountId, auxiliary, generated, ct);
            try
            {
                file = OpenTemporaryFile();
                if (format == "csv")
                    await CsvReportWriter.WriteAsync(file, document, ct);
                else if (format == "xlsx")
                    XlsxReportWriter.Write(file, document, ct);
                else
                {
                    var shopName = await db.QuerySingleAsync<string>(new CommandDefinition(
                        "SELECT Name FROM dbo.ShopInstance WHERE Id=1", cancellationToken: ct));
                    PdfReportWriter.Write(file, document, shopName, ct);
                }
                await file.FlushAsync(ct);
                file.Position = 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or System.Xml.XmlException or PdfSharp.PdfSharpException or TypeInitializationException)
            {
                context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ShopReportExport")
                    .LogError("Could not generate {Report} as {Format}: {ErrorType}", report, format, error.GetType().Name);
                throw Unavailable();
            }

            // Audit after successful generation, using a transaction that touches only the audit table.
            await using var audit = await db.BeginTransactionAsync(ct);
            await ShopAuditWriter.WriteAsync(db, audit, "AccountingReportExport", Guid.NewGuid(), "Export", actor,
                null, new { Report = report, document.Period, Format = format, document.RowCount, GeneratedAtUtc = generated }, ct);
            await audit.CommitAsync(ct);

            context.Response.Headers["X-Export-Rows"] = document.RowCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var name = FormattableString.Invariant($"eshop-{report}-{document.Period}-{generated:yyyyMMddHHmm}.{format}");
            var result = Results.File(file, contentType, name);
            file = null; // The file result owns the stream and deletes it when the response ends.
            return result;
        }
        finally
        {
            ExportSlots.Release();
            if (file is not null)
                await file.DisposeAsync();
        }
    }

    private static FileStream OpenTemporaryFile() =>
        CreatePrivateExportFile(Path.Combine(Path.GetTempPath(), $"eshop-report-{Guid.NewGuid():N}.tmp"), deleteOnClose: true);

    internal static FileStream CreatePrivateExportFile(string path, bool deleteOnClose = false)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous | (deleteOnClose ? FileOptions.DeleteOnClose : FileOptions.None)
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static ShopOperationException Unavailable() =>
        new("报表导出暂时不可用，请稍后重试。", 503, "export_unavailable");
}
