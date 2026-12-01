using System.Globalization;
using System.Text;
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Shops;

internal sealed record ShopVoucherListFilter(string Keyword, string AccountCode, decimal? MinAmount, decimal? MaxAmount)
{
    internal static ShopVoucherListFilter Parse(string keyword, string accountCode, string minimum, string maximum)
    {
        var min = Amount(minimum);
        var max = Amount(maximum);
        if (min > max)
            throw new FormatException("金额下限不能大于上限。");
        return new(keyword, accountCode, min, max);
    }

    internal string QuerySuffix =>
        Parameter("keyword", Keyword?.Trim()) + Parameter("accountCode", AccountCode?.Trim()) +
        Parameter("minAmount", MinAmount?.ToString("0.####", CultureInfo.InvariantCulture)) +
        Parameter("maxAmount", MaxAmount?.ToString("0.####", CultureInfo.InvariantCulture));

    private static string Parameter(string name, string value) =>
        string.IsNullOrEmpty(value) ? "" : $"&{name}={Uri.EscapeDataString(value)}";

    private static decimal? Amount(string value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value))
            return null;
        var point = value.IndexOf('.');
        if ((point < 0 || value.Length - point <= 5) &&
            decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var amount) && amount is >= 0 and <= 100_000_000_000_000m)
            return amount;
        throw new FormatException("金额应为非负数，最多四位小数，且不超过 100,000,000,000,000。");
    }
}

internal static class ShopVoucherSelectionCsv
{
    internal static MemoryStream Create(IEnumerable<ShopVoucherHeader> items, Func<string, string> source, Func<int, string> status)
    {
        var stream = new MemoryStream();
        using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true))
        {
            writer.NewLine = "\r\n";
            writer.WriteLine("凭证号,日期,来源,摘要,借方合计,贷方合计,状态,过账时间 (UTC),凭证标识");
            foreach (var row in items)
                writer.WriteLine(string.Join(",", new[]
                {
                    row.VoucherNumber ?? "手工草稿", row.VoucherDate, source(row.SourceType), row.Memo,
                    row.TotalDebit.ToString("0.0000", CultureInfo.InvariantCulture),
                    row.TotalCredit.ToString("0.0000", CultureInfo.InvariantCulture), status(row.Status),
                    row.PostedOnUtc?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), row.VoucherKey.ToString("D")
                }.Select(Escape)));
        }
        stream.Position = 0;
        return stream;
    }

    private static string Escape(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";
        var start = value.AsSpan().TrimStart();
        if ((!start.IsEmpty && start[0] is '=' or '+' or '-' or '@') || value[0] is '\t' or '\r' or '\n')
            value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
