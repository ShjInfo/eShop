using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using eShop.PlatformBilling;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    private const string ExpenseRoot = "api/platform/responsibility-centers";
    private const string AccountingRoot = "api/platform/fee-report/accounting";

    internal Task<PlatformFeeReport> ReadPlatformFeeReportAsync(string month, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "?month=" + Uri.EscapeDataString(month), null,
            PlatformFeeReportJson.Default.PlatformFeeReport, ct, "api/platform/fee-report");

    internal Task<PlatformFeeAccountingHeader> ReadPlatformExpenseAccountsAsync(CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/header", null, PlatformFeeReportJson.Default.PlatformFeeAccountingHeader, ct, AccountingRoot);

    internal Task<PlatformExpenseBook> ReadHeadquartersExpensesAsync(string month, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/expenses/headquarters?month=" + Uri.EscapeDataString(month), null,
            PlatformFeeReportJson.Default.PlatformExpenseBook, ct, ExpenseRoot);

    internal Task<PlatformResponsibilityReport> ReadDistrictExpensesAsync(string month, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "?month=" + Uri.EscapeDataString(month), null,
            PlatformFeeReportJson.Default.PlatformResponsibilityReport, ct, ExpenseRoot);

    internal Task RegisterHeadquartersExpenseAccountAsync(PlatformFeeAccountingSetup input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/setup", JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformFeeAccountingSetup),
            PlatformFeeReportJson.Default.Object, ct, AccountingRoot);

    internal Task RegisterDistrictExpenseAccountAsync(Guid districtId, PlatformDistrictBankInput input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/{districtId:D}/bank-accounts", JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformDistrictBankInput),
            PlatformFeeReportJson.Default.Object, ct, ExpenseRoot);

    internal Task RecordPlatformExpenseAsync(PlatformExpenseInput input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, input.CenterKey == "hq" ? "/expenses/headquarters" : "/expenses",
            JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformExpenseInput), PlatformFeeReportJson.Default.Object, ct, ExpenseRoot);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PlatformFeeReport))]
[JsonSerializable(typeof(PlatformFeeAccountingHeader))]
[JsonSerializable(typeof(PlatformExpenseBook))]
[JsonSerializable(typeof(PlatformResponsibilityReport))]
[JsonSerializable(typeof(PlatformFeeAccountingSetup))]
[JsonSerializable(typeof(PlatformDistrictBankInput))]
[JsonSerializable(typeof(PlatformExpenseInput))]
[JsonSerializable(typeof(object))]
internal partial class PlatformFeeReportJson : JsonSerializerContext;
