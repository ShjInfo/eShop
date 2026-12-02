using eShop.PlatformBilling;
using eShop.Shop.API;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private static async Task<IResult> ExportJournalAsync(string? month, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        var result = await ReadJournalAsync(month, http, repository, config, ct);
        if (result is not IValueHttpResult { Value: PlatformJournalPage journal }) return result;
        var vouchers = journal.Vouchers.Where(voucher => voucher.State == "posted").ToArray();
        if (vouchers.Length == 0) return Results.NotFound(new { detail = "本月暂无已过账总部凭证。" });
        if (vouchers.Sum(voucher => voucher.Lines.Length + 1) > 10000)
            return Results.Problem("本月凭证超过批量打印上限。", statusCode: 422);

        var rows = new List<object?[]>();
        var accounts = journal.Accounts.ToDictionary(account => account.Code, account => account.Name);
        var banks = journal.Banks.ToDictionary(bank => bank.Id, bank => bank.Label);
        foreach (var voucher in vouchers)
        {
            var number = $"PGV-{voucher.Id:D}";
            rows.AddRange(voucher.Lines.Select(line => new object?[]
            {
                number, voucher.PostingDate.ToString("yyyy-MM-dd"), voucher.Summary, line.PaymentNote,
                $"{line.AccountCode} {accounts.GetValueOrDefault(line.AccountCode)}",
                line.BankAccountId is { } bank ? $"{line.Auxiliary} {banks.GetValueOrDefault(bank) ?? $"银行账户 {bank}"}".Trim() : line.Auxiliary,
                line.Debit, line.Credit
            }));
            rows.Add([number, null, null, null, "凭证合计", null, voucher.Lines.Sum(line => line.Debit), voucher.Lines.Sum(line => line.Credit)]);
        }
        string[] columns = ["凭证号", "凭证日期", "凭证摘要", "款项备注", "会计科目", "辅助核算", "借方（元）", "贷方（元）"];
        var document = new ReportDocument("本月总部记账凭证", journal.Month, DateTimeOffset.UtcNow, columns, rows.Count, rows, []);
        using var output = new MemoryStream();
        PdfReportWriter.Write(output, document, "平台主体账套 · 总部", ct, scopeLabel: "范围",
            columnWeights: [2.1, 1, 1.6, 1.5, 1.3, 1.35, 1, 1], amountFormat: "#,##0.00");
        return Results.File(output.ToArray(), "application/pdf", $"platform-journal-{journal.Month}.pdf");
    }
}
