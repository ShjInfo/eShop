using System.Globalization;

namespace eShop.ClientApp.Services.PersonalLedger;

public sealed record LedgerChartPoint(string Label, decimal Income, decimal Expense);
public sealed record LedgerChartPage(string Currency, LedgerChartPoint[] Points, int TotalCount, int PageIndex, int PageSize, string Message = "")
{
    public int PageCount => (int)Math.Max(1, ((long)TotalCount + PageSize - 1) / PageSize);
}

public static class LedgerChartData
{
    public static LedgerChartPage Create(LedgerReport report, string currency, bool categories, int page = 0, int size = 12)
    {
        if (size is < 1 or > 60) throw new ArgumentOutOfRangeException(nameof(size));
        if (categories)
        {
            var rows = report.ByCategory.Where(x => x.Currency == currency).ToArray();
            page = Math.Clamp(page, 0, Math.Max(0, (rows.Length - 1) / size));
            return new(currency, rows.Skip(page * size).Take(size).Select(x => new LedgerChartPoint(x.Label, x.Income, x.Expense)).ToArray(), rows.Length, page, size);
        }
        DateTime Bucket(DateTime date) => report.Period switch
        {
            LedgerPeriod.Day => date.Date,
            LedgerPeriod.Week => date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
            _ => new(date.Year, date.Month, 1)
        };
        var first = Bucket(report.From); var last = Bucket(report.To);
        int count = report.Period switch
        {
            LedgerPeriod.Day => (last - first).Days + 1,
            LedgerPeriod.Week => (last - first).Days / 7 + 1,
            _ => (last.Year - first.Year) * 12 + last.Month - first.Month + 1
        };
        page = Math.Clamp(page, 0, Math.Max(0, (count - 1) / size));
        var lookup = report.ByTime.Where(x => x.Currency == currency).ToDictionary(x => x.Label, StringComparer.Ordinal);
        var points = new List<LedgerChartPoint>();
        for (int index = page * size; index < Math.Min(count, (page + 1) * size); index++)
        {
            var date = report.Period switch { LedgerPeriod.Day => first.AddDays(index), LedgerPeriod.Week => first.AddDays(index * 7), _ => first.AddMonths(index) };
            string label = report.Period switch
            {
                LedgerPeriod.Day => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                LedgerPeriod.Week => $"{ISOWeek.GetYear(date)}-W{ISOWeek.GetWeekOfYear(date):00}",
                _ => date.ToString("yyyy-MM", CultureInfo.InvariantCulture)
            };
            lookup.TryGetValue(label, out var row); points.Add(new(label, row?.Income ?? 0, row?.Expense ?? 0));
        }
        return new(currency, points.ToArray(), count, page, size);
    }

    public static LedgerChartPage Pie(LedgerReport report, string currency, bool income)
    {
        var rows = report.ByCategory.Where(x => x.Currency == currency).Select(x => (x.Label, Value: income ? x.Income : x.Expense)).ToArray();
        if (rows.Any(x => x.Value < 0)) return new(currency, [], 0, 0, 8, "含净退款等负值，不能用饼图表达；请切换柱状图或折线图。");
        var positive = rows.Where(x => x.Value > 0).OrderByDescending(x => x.Value).ToArray();
        if (positive.Length == 0) return new(currency, [], 0, 0, 8, "没有可显示的正金额分类。");
        var slices = positive.Take(positive.Length > 8 ? 7 : 8).ToList();
        if (positive.Length > 8) slices.Add(($"其余 {positive.Length - 7} 类合计", positive.Skip(7).Sum(x => x.Value)));
        return new(currency, slices.Select(x => new LedgerChartPoint(x.Label, income ? x.Value : 0, income ? 0 : x.Value)).ToArray(), positive.Length, 0, int.MaxValue);
    }
}
