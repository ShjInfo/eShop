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

    internal Task<PlatformLedgerMonthStatus> ReadPlatformLedgerMonthAsync(string month, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/status?month=" + Uri.EscapeDataString(month), null,
            PlatformFeeReportJson.Default.PlatformLedgerMonthStatus, ct, "api/governance/ledger");

    internal Task<PlatformOpeningStatus> ReadPlatformOpeningAsync(CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/opening", null, PlatformFeeReportJson.Default.PlatformOpeningStatus, ct, AccountingRoot);

    internal Task SavePlatformOpeningAsync(PlatformOpeningInput input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/opening", JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformOpeningInput),
            PlatformFeeReportJson.Default.Object, ct, AccountingRoot);

    internal Task<PlatformFeeAccountingReport> ReadPlatformAccountingAsync(string month, int page, CancellationToken ct, int? shopId = null) =>
        SendAsync(HttpMethod.Get, FormattableString.Invariant($"?month={Uri.EscapeDataString(month)}&page={page}") + (shopId.HasValue ? FormattableString.Invariant($"&shopId={shopId.Value}") : ""), null,
            PlatformFeeReportJson.Default.PlatformFeeAccountingReport, ct, AccountingRoot);

    internal Task RecordPlatformGroupBuyingReceiptAsync(long campaignId, int shopId, PlatformFeeReceipt input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, FormattableString.Invariant($"/group-buying/{campaignId}/{shopId}/receipt"),
            JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformFeeReceipt), PlatformFeeReportJson.Default.Object, ct, AccountingRoot);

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

    internal Task<PlatformLedgerPage> ReadFinanceLedgerAsync(string query, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/ledger" + query, null, PlatformFeeReportJson.Default.PlatformLedgerPage, ct, AccountingRoot);

    internal Task<PlatformLedgerVoucher> ReadFinanceVoucherAsync(string number, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/ledger/voucher?number=" + Uri.EscapeDataString(number), null,
            PlatformFeeReportJson.Default.PlatformLedgerVoucher, ct, AccountingRoot);

    internal Task<PlatformStatements> ReadFinanceStatementsAsync(string query, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/statements" + query, null, PlatformFeeReportJson.Default.PlatformStatements, ct, AccountingRoot);

    internal Task<PlatformCycleReport> ReadFinanceCycleAsync(string query, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/settlement-cycle" + query, null, PlatformFeeReportJson.Default.PlatformCycleReport, ct, AccountingRoot);

    internal Task<PlatformInvestorPackage> ReadFinanceInvestorAsync(string query, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/investor-package" + query, null, PlatformFeeReportJson.Default.PlatformInvestorPackage, ct, AccountingRoot);

    internal Task<PlatformInvestorRelease[]> ReadFinanceInvestorReleasesAsync(string query, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/investor-package/releases" + query, null, PlatformFeeReportJson.Default.PlatformInvestorReleaseArray, ct, AccountingRoot);

    internal Task<byte[]> DownloadFinanceReportAsync(string section, string query, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, $"/{section}/export{query}", null, PlatformFeeReportJson.Default.ByteArray, ct,
            AccountingRoot, readDownload: (response, token) => response.Content.ReadAsByteArrayAsync(token));
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PlatformLedgerMonthStatus))]
[JsonSerializable(typeof(PlatformFeeReport))]
[JsonSerializable(typeof(PlatformFeeAccountingReport))]
[JsonSerializable(typeof(PlatformOpeningStatus))]
[JsonSerializable(typeof(PlatformOpeningInput))]
[JsonSerializable(typeof(PlatformFeeReceipt))]
[JsonSerializable(typeof(PlatformExpenseBook))]
[JsonSerializable(typeof(PlatformResponsibilityReport))]
[JsonSerializable(typeof(PlatformFeeAccountingSetup))]
[JsonSerializable(typeof(PlatformDistrictBankInput))]
[JsonSerializable(typeof(PlatformExpenseInput))]
[JsonSerializable(typeof(PlatformLedgerPage))]
[JsonSerializable(typeof(PlatformLedgerVoucher))]
[JsonSerializable(typeof(PlatformStatements))]
[JsonSerializable(typeof(PlatformCycleReport))]
[JsonSerializable(typeof(PlatformInvestorPackage))]
[JsonSerializable(typeof(PlatformInvestorRelease[]))]
[JsonSerializable(typeof(byte[]))]
[JsonSerializable(typeof(object))]
internal partial class PlatformFeeReportJson : JsonSerializerContext;
