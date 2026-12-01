using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace eShop.ClientApp.Services.Shops;

internal sealed record ShopReportFilter(int Report, string Period, string Account = null, string Auxiliary = null)
{
    internal DateOnly? From { get; init; }
    internal DateOnly? To { get; init; }

    internal string LedgerFilters => Report == 1
        ? Parameter("accountId", Account) + Parameter("auxiliary", Auxiliary)
        : "";

    internal string LedgerDateFilters
    {
        get
        {
            if (Report != 1 || !From.HasValue && !To.HasValue)
                return "";
            if (From is not { } from || To is not { } to || from > to)
                throw new FormatException("请选择有效的明细账日期范围，开始日期不能晚于结束日期。");
            return Parameter("from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) +
                Parameter("to", to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
    }

    internal string ExportPath(ShopReportFormat format)
    {
        var report = Report switch
        {
            0 or 2 => "trial-balance",
            1 => "ledger",
            3 => "income-statement",
            4 => "balance-sheet",
            5 => "cash-flow",
            _ => throw new FormatException("请选择要导出的报表。")
        };
        var dates = LedgerDateFilters;
        return $"/accounting/reports/{report}/export?format={format.Extension}" +
            (dates.Length == 0 ? Parameter("period", Period) : dates) + LedgerFilters;
    }

    internal static bool CanExport(string role, int version) =>
        version >= 13 && role is "Owner" or "Accountant" or "Viewer";

    private static string Parameter(string key, string value) =>
        string.IsNullOrWhiteSpace(value) ? "" : $"&{key}={Uri.EscapeDataString(value)}";
}

internal sealed record ShopReportFormat(string Label, string Extension, string MediaType)
{
    internal static IReadOnlyList<ShopReportFormat> All { get; } = Array.AsReadOnly<ShopReportFormat>(
    [
        new("CSV", "csv", "text/csv"),
        new("Excel", "xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
        new("PDF", "pdf", "application/pdf")
    ]);

    internal string AttachmentName(HttpContentHeaders headers)
    {
        var disposition = headers.ContentDisposition;
        var name = (disposition?.FileNameStar ?? disposition?.FileName)?.Trim('"');
        if (!string.Equals(disposition?.DispositionType, "attachment", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(headers.ContentType?.MediaType, MediaType, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(name) || name.Length > 128 ||
            !name.EndsWith("." + Extension, StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(name[..^(Extension.Length + 1)], @"\Aeshop-[a-z0-9_-]+\z"))
            throw ShopReportDownload.InvalidFile();
        return name;
    }
}

internal sealed record ShopReportDownload(string FileName, Stream Content) : IDisposable
{
    public void Dispose() => Content.Dispose();

    internal static ShopOperationsRequestException InvalidFile() =>
        new(HttpStatusCode.ServiceUnavailable, "服务返回的报表文件无效，请重新导出。", "export_invalid_file");
}

public sealed partial class ShopRegistrationService
{
    internal Task<ShopReportDownload> DownloadReportAsync(ShopOperationsTarget shop, ShopReportFilter filter,
        ShopReportFormat format, CancellationToken ct) => DownloadReportAsync(shop, filter.ExportPath(format), format, ct);

    internal async Task<ShopReportDownload> DownloadReportAsync(ShopOperationsTarget shop, string path,
        ShopReportFormat format, CancellationToken ct)
    {
        var root = shop.Direct ? "api/shop" : $"api/hosted-shops/{shop.Id}/api/shop";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        return await SendAsync<ShopReportDownload>(HttpMethod.Get, path, null, null, timeout.Token, root,
            shop.Direct, shopOperation: true, readDownload: ReadFileAsync);

        async Task<ShopReportDownload> ReadFileAsync(HttpResponseMessage response, CancellationToken token)
        {
            var name = format.AttachmentName(response.Content.Headers);
            var cache = OperatingSystem.IsWindows() ? Path.GetTempPath() : FileSystem.CacheDirectory;
            var file = new FileStream(Path.Combine(cache, $"eshop-report-{Guid.NewGuid():N}.tmp"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            try
            {
                await response.Content.CopyToAsync(file, token);
                if (file.Length == 0 || (response.Content.Headers.ContentLength is long length && file.Length != length))
                    throw ShopReportDownload.InvalidFile();
                file.Position = 0;
                return new(name, file);
            }
            catch
            {
                await file.DisposeAsync();
                throw;
            }
        }
    }
}
