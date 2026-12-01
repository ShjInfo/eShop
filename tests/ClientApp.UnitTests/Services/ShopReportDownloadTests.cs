using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.ExceptionServices;
using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Views;
using eShop.Shop.API;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class ShopReportDownloadTests
{
    private const BindingFlags InstanceMember = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags StaticMember = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Type FilterType = ReportType("ShopReportFilter");
    private static readonly Type FormatType = ReportType("ShopReportFormat");

    private static Type ReportType(string name) => typeof(ShopRegistrationService).Assembly.GetType(
        $"eShop.ClientApp.Services.Shops.{name}", throwOnError: true)!;

    private static object FormatAt(int index) =>
        ((System.Collections.IEnumerable)FormatType.GetProperty("All", StaticMember)!.GetValue(null)!)
        .Cast<object>().ElementAt(index);

    private static T Invoke<T>(MethodInfo method, object? target, params object[] arguments)
    {
        try
        {
            return (T)method.Invoke(target, arguments)!;
        }
        catch (TargetInvocationException error) when (error.InnerException is { } cause)
        {
            ExceptionDispatchInfo.Throw(cause);
            throw;
        }
    }

    private static string AttachmentName(object format, HttpContentHeaders headers) =>
        Invoke<string>(FormatType.GetMethod("AttachmentName", InstanceMember)!, format, headers);

    [TestMethod]
    public void ExplicitLedgerDatesAndAccountAreSharedByQueryAndExport()
    {
        var filter = new ShopReportFilter(1, "2026-11", "12", "合成 / a&b")
        {
            From = new DateOnly(2026, 11, 25),
            To = new DateOnly(2026, 12, 3)
        };
        var dates = "&from=2026-11-25&to=2026-12-03";
        Assert.AreEqual(dates, filter.LedgerDateFilters);
        var filters = "&accountId=12&auxiliary=" + Uri.EscapeDataString("合成 / a&b");
        Assert.AreEqual(filters, filter.LedgerFilters);
        Assert.AreEqual("/accounting/reports/ledger/export?format=csv" + dates + filters,
            filter.ExportPath(ShopReportFormat.All[0]));
        Assert.AreEqual("/accounting/reports/ledger/export?format=pdf" + dates,
            (filter with { Account = null!, Auxiliary = null! }).ExportPath(ShopReportFormat.All[2]));
        Assert.ThrowsExactly<FormatException>(() =>
            (filter with { From = new DateOnly(2026, 12, 4) }).ExportPath(ShopReportFormat.All[0]));
    }

    [TestMethod]
    public void LedgerAccountSearchIncludesInactiveMatchesByNameOrCode()
    {
        var inactive = new ShopAccountingAccount(1, "1001", "历史现金", 0, 1, null, 1, true, false, null);
        Assert.IsTrue(ShopAccountingPage.AccountMatches(inactive, " 001 "));
        Assert.IsTrue(ShopAccountingPage.AccountMatches(inactive, "现金"));
        Assert.IsTrue(ShopAccountingPage.AccountMatches(inactive, ""));
        Assert.IsFalse(ShopAccountingPage.AccountMatches(inactive, "存货"));
    }

    [TestMethod]
    [DataRow(0, "trial-balance")]
    [DataRow(1, "ledger")]
    [DataRow(2, "trial-balance")]
    [DataRow(3, "income-statement")]
    [DataRow(4, "balance-sheet")]
    [DataRow(5, "cash-flow")]
    public void UsesSelectedPeriodAndOnlyAppliesLedgerFiltersToLedger(int index, string report)
    {
        const string auxiliary = "order:合成 / a&b";
        var filter = Activator.CreateInstance(FilterType, index, "2026-11", "12", auxiliary);
        var path = Invoke<string>(FilterType.GetMethod("ExportPath", InstanceMember)!, filter, FormatAt(2));
        var query = $"/accounting/reports/{report}/export?format=pdf&period=2026-11";
        Assert.AreEqual(index == 1 ? query + "&accountId=12&auxiliary=" + Uri.EscapeDataString(auxiliary) : query, path);
    }

    [TestMethod]
    [DataRow("Owner", 15, true)]
    [DataRow("Accountant", 15, true)]
    [DataRow("Viewer", 15, true)]
    [DataRow("Cashier", 15, false)]
    [DataRow("Viewer", 12, false)]
    public void ExportRequiresReportReadAccess(string role, int version, bool expected) =>
        Assert.AreEqual(expected, Invoke<bool>(FilterType.GetMethod("CanExport", StaticMember)!, null, role, version));

    [TestMethod]
    [DataRow(0, "csv")]
    [DataRow(1, "xlsx")]
    [DataRow(2, "pdf")]
    public void AttachmentNameComesFromHeadersWithMatchingMediaTypeAndExtension(int index, string extension)
    {
        var format = FormatAt(index);
        var name = $"eshop-ledger-2026-11-01_2026-11-30-202611102212.{extension}";
        using var content = new ByteArrayContent([1]);
        content.Headers.ContentType = new MediaTypeHeaderValue((string)FormatType.GetProperty("MediaType", InstanceMember)!.GetValue(format)!);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
        {
            FileName = "invalid",
            FileNameStar = name
        };
        Assert.AreEqual(name, AttachmentName(format, content.Headers));
        content.Headers.ContentDisposition.FileName = name;
        content.Headers.ContentDisposition.FileNameStar = null;
        Assert.AreEqual(name, AttachmentName(format, content.Headers));
    }

    [TestMethod]
    [DataRow("eshop-trial-balance.csv", "text/csv", "attachment")]
    [DataRow("../eshop-trial-balance.pdf", "application/pdf", "attachment")]
    [DataRow("eshop-trial-balance.pdf", "application/problem+json", "attachment")]
    [DataRow("eshop-trial-balance.pdf", "application/pdf", "inline")]
    public void RejectsMismatchedOrUnsafeResponses(string name, string mediaType, string disposition)
    {
        using var content = new ByteArrayContent([1]);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue(disposition) { FileNameStar = name };
        var error = Assert.ThrowsExactly<ShopOperationsRequestException>(() => AttachmentName(FormatAt(2), content.Headers));
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, error.Status);
        Assert.AreEqual(HelpKeys.ReportInvalidFile, error.ProblemType);
    }

    [TestMethod]
    public void ViewerCanReadExportAndSpecificFailureHelpOnClosedPeriod()
    {
        var help = new HelpService();
        var viewer = new HelpContext(HelpKeys.Reports, null, HelpRoles.Viewer, 15, 2, 1, null);
        Assert.IsNotNull(help.Find(HelpKeys.ReportExport, viewer));
        Assert.IsNull(help.Find(HelpKeys.ReportExport, viewer with { Role = HelpRoles.Cashier }));
        Assert.AreEqual(HelpKeys.ReportExportTooLarge, help.ResolveFailure(viewer with { ErrorCode = "export_too_large" }, 409).Key);
        Assert.AreEqual(HelpKeys.ReportPeriodNotFound, help.ResolveFailure(viewer with { ErrorCode = "period_not_found" }, 404).Key);
        Assert.AreEqual(HelpKeys.Unavailable, help.ResolveFailure(viewer, 503).Key);
    }
}
