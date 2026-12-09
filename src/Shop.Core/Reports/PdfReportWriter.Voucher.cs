using System.Text;
using PdfSharp.Pdf;

namespace eShop.Shop.API;

internal static partial class PdfReportWriter
{
    internal static void WriteVoucher(Stream destination, ShopVoucherDetail voucher, string shopName,
        DateTimeOffset generated, CancellationToken ct)
    {
        var header = voucher.Header;
        var status = header.Status switch { 0 => "草稿（未过账）", 2 => "已红冲", _ => "已过账" };
        var source = header.SourceType switch
        {
            "Manual" => "手工凭证", "ManualReceipt" => "手工收款", "ManualPayment" => "手工付款",
            "Sale" => "销售", "Refund" => "退款", "Settlement" => "结算",
            "AccountCorrection" => "科目更正", _ => header.SourceType
        };
        var facts = new List<string>
        {
            $"凭证：{header.VoucherNumber ?? "手工草稿"}    日期：{header.VoucherDate}",
            $"来源：{source}    状态：{status}"
        };
        if (header.PostedOnUtc is { } posted)
            facts.Add(FormattableString.Invariant($"过账时间（UTC）：{posted:yyyy-MM-dd HH:mm:ss}"));
        if (header.PostedBy is { } actor)
            facts.Add($"过账人编号：{actor:D}");

        var report = new ReportDocument("记账凭证", header.VoucherDate, generated,
            ["摘要", "科目", "借方", "贷方"], voucher.Lines.Length,
            voucher.Lines.Select(line => new object?[]
            {
                line.Summary ?? "", $"{line.AccountCode} {line.AccountName}", line.Debit, line.Credit
            }), [new("借方合计", header.TotalDebit), new("贷方合计", header.TotalCredit)]);

        using var pdf = new PdfDocument();
        pdf.Info.Title = report.Title;
        pdf.Info.Creator = "eShop";
        using (var layout = new ReportLayout(pdf, report, shopName, facts.ToArray()))
        {
            layout.StartPage();
            var index = 0;
            foreach (var row in report.Rows)
            {
                ct.ThrowIfCancellationRequested();
                layout.WriteRow(row, index++);
            }
            layout.WriteTotals();
            layout.WriteVoucherNotes($"人民币大写：{VoucherAmountInWords(header.TotalDebit)}");
            layout.WriteVoucherNotes($"备注：{header.Memo ?? "—"}");
            layout.WriteVoucherNotes($"原单资料：{voucher.Documents?.Length ?? 0} 份");
            layout.FinishPages(ct);
        }
        ct.ThrowIfCancellationRequested();
        pdf.Save(destination, closeStream: false);
    }

    internal static string VoucherAmountInWords(decimal amount)
    {
        const string digits = "零壹贰叁肆伍陆柒捌玖";
        const string units = " 仟佰拾";
        const string fractions = "角分厘毫";
        string[] groups = ["", "万", "亿", "万亿"];
        var whole = (long)decimal.Truncate(amount);
        var fraction = (int)((amount - whole) * 10_000);
        var text = new StringBuilder();
        var groupDivisor = 1_000_000_000_000L;
        var pendingZero = false;

        for (var groupIndex = groups.Length - 1; groupIndex >= 0; groupIndex--, groupDivisor /= 10_000)
        {
            var group = (int)(whole / groupDivisor % 10_000);
            if (group == 0)
            {
                pendingZero = text.Length > 0;
                continue;
            }
            for (int place = 1000, index = 1; place > 0; place /= 10, index++)
            {
                var digit = group / place % 10;
                if (digit == 0)
                {
                    pendingZero = text.Length > 0;
                    continue;
                }
                if (pendingZero)
                    text.Append('零');
                pendingZero = false;
                text.Append(digits[digit]);
                if (place > 1)
                    text.Append(units[index]);
            }
            text.Append(groups[groupIndex]);
        }

        // Match the entry page for sub-yuan amounts stated in jiao and fen.
        var omitYuan = whole == 0 && fraction != 0 && fraction % 100 == 0;
        if (!omitYuan)
        {
            if (whole == 0)
                text.Append('零');
            text.Append('元');
        }
        if (fraction == 0)
            return text.Append('整').ToString();

        pendingZero = false;
        for (int place = 1000, index = 0; place > 0; place /= 10, index++)
        {
            var digit = fraction / place % 10;
            if (digit == 0)
            {
                pendingZero = !omitYuan || text.Length > 0;
                continue;
            }
            if (pendingZero)
                text.Append('零');
            pendingZero = false;
            text.Append(digits[digit]).Append(fractions[index]);
        }
        return text.ToString();
    }
}
