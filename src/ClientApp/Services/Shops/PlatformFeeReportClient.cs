using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using eShop.PlatformBilling;
using eShop.Platform.AI;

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

    internal Task<PlatformJournalPage> ReadNativeJournalAsync(string month, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/journal?month=" + Uri.EscapeDataString(month), null, PlatformFeeReportJson.Default.PlatformJournalPage, ct, AccountingRoot);

    internal Task SaveNativeJournalAsync(PlatformJournalInput input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/journal", JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformJournalInput),
            PlatformFeeReportJson.Default.Object, ct, AccountingRoot);

    internal Task<OpeningAiAnswer> AskHeadquartersVoucherAiAsync(PlatformVoucherAiQuestion input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/journal/guidance", JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformVoucherAiQuestion),
            PlatformFeeReportJson.Default.OpeningAiAnswer, ct, AccountingRoot);

    internal async Task<string> RecognizeNativeJournalAsync(PlatformJournalAttachment input, CancellationToken ct)
    {
        var answer = await SendAsync(HttpMethod.Post, "/journal/recognize",
            JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformJournalAttachment),
            PlatformFeeReportJson.Default.PlatformJournalRecognizedText, ct, AccountingRoot);
        return answer.Text;
    }

    internal Task<byte[]> ReadNativeJournalFileAsync(Guid voucher, Guid? evidence, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, evidence is { } key ? $"/journal/{voucher:D}/evidence/{key:D}" : $"/journal/{voucher:D}/attachment",
            null, PlatformFeeReportJson.Default.ByteArray, ct, AccountingRoot,
            readDownload: (response, token) => response.Content.ReadAsByteArrayAsync(token));

    internal Task<PlatformLedgerPeriod> ReadNativeLedgerPeriodAsync(string month, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/ledger/period?month=" + Uri.EscapeDataString(month), null,
            PlatformFeeReportJson.Default.PlatformLedgerPeriod, ct, AccountingRoot);

    internal Task ChangeNativeLedgerPeriodAsync(PlatformLedgerPeriodInput input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/ledger/period", JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformLedgerPeriodInput),
            PlatformFeeReportJson.Default.Object, ct, AccountingRoot);

    internal Task ApproveNativeInvestorAsync(string query, PlatformInvestorApproval input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/investor-package/releases" + query, JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformInvestorApproval),
            PlatformFeeReportJson.Default.Object, ct, AccountingRoot);

    internal Task SaveNativeDisclosureAsync(string query, PlatformInvestorDisclosure input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/investor-package/disclosure" + query, JsonContent.Create(input, PlatformFeeReportJson.Default.PlatformInvestorDisclosure),
            PlatformFeeReportJson.Default.Object, ct, AccountingRoot);
}

internal sealed record PlatformJournalRecognizedText(string Text);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PlatformLedgerMonthStatus))]
[JsonSerializable(typeof(PlatformVoucherAiQuestion))]
[JsonSerializable(typeof(OpeningAiAnswer))]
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
[JsonSerializable(typeof(PlatformJournalPage))]
[JsonSerializable(typeof(PlatformJournalInput))]
[JsonSerializable(typeof(PlatformJournalAttachment))]
[JsonSerializable(typeof(PlatformJournalRecognizedText))]
[JsonSerializable(typeof(PlatformLedgerPeriod))]
[JsonSerializable(typeof(PlatformLedgerPeriodInput))]
[JsonSerializable(typeof(PlatformInvestorApproval))]
[JsonSerializable(typeof(PlatformInvestorDisclosure))]
[JsonSerializable(typeof(object))]
internal partial class PlatformFeeReportJson : JsonSerializerContext;
