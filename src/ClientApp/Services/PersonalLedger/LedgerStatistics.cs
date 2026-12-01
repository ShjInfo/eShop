using System.Globalization;

namespace eShop.ClientApp.Services.PersonalLedger;

public enum LedgerPeriod { Day, Week, Month }
public sealed record LedgerStatistic(string Label, string Currency, int Count, decimal Income, decimal Expense, decimal Neutral)
{
    public decimal Net => Income - Expense;
    public decimal Refund { get; init; }
}
public sealed record LedgerReport(DateTime From, DateTime To, LedgerPeriod Period, LedgerEntry[] Entries,
    LedgerStatistic[] Totals, LedgerStatistic[] ByTime, LedgerStatistic[] ByCategory);

public static class LedgerStatistics
{
    public static LedgerReport Create(IEnumerable<LedgerEntry> entries, DateTime from, DateTime to, LedgerPeriod period)
    {
        if (from.Date > to.Date) throw new FormatException("开始日期不能晚于结束日期。");
        var all = entries.ToArray(); LedgerRefunds.Validate(all);
        var originals = all.ToDictionary(x => x.Id);
        var selected = all.Select(x => x.Direction == "退款" ? x with { Category = originals[x.RefundOf].Category } : x)
            .Where(x => x.OccurredAt.Date >= from.Date && x.OccurredAt.Date <= to.Date)
            .OrderByDescending(x => x.OccurredAt).ToArray();
        DateTime Bucket(LedgerEntry entry) => period switch
        {
            LedgerPeriod.Day => entry.OccurredAt.Date,
            LedgerPeriod.Week => entry.OccurredAt.Date.AddDays(-(((int)entry.OccurredAt.DayOfWeek + 6) % 7)),
            _ => new DateTime(entry.OccurredAt.Year, entry.OccurredAt.Month, 1)
        };
        string Label(DateTime date) => period switch
        {
            LedgerPeriod.Day => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            LedgerPeriod.Week => $"{ISOWeek.GetYear(date)}-W{ISOWeek.GetWeekOfYear(date):00}",
            _ => date.ToString("yyyy-MM", CultureInfo.InvariantCulture)
        };
        static LedgerStatistic Row(string label, string currency, IEnumerable<LedgerEntry> items)
        {
            var records = items.ToArray();
            return new(label, currency, records.Length, records.Where(x => x.Direction == "收入").Sum(x => x.Amount),
                records.Where(x => x.Direction == "支出").Sum(x => x.Amount) - records.Where(x => x.Direction == "退款").Sum(x => x.Amount), records.Where(x => x.Direction == "不计收支").Sum(x => x.Amount))
                { Refund = records.Where(x => x.Direction == "退款").Sum(x => x.Amount) };
        }
        var byTime = selected.GroupBy(x => (Date: Bucket(x), x.Currency)).OrderBy(x => x.Key.Date).ThenBy(x => x.Key.Currency, StringComparer.Ordinal)
            .Select(x => Row(Label(x.Key.Date), x.Key.Currency, x)).ToArray();
        var categories = selected.GroupBy(x => (x.Category, x.Currency)).OrderBy(x => x.Key.Currency, StringComparer.Ordinal)
            .ThenByDescending(x => x.Where(y => y.Direction == "支出").Sum(y => y.Amount)).ThenBy(x => x.Key.Category, StringComparer.Ordinal)
            .Select(x => Row(x.Key.Category, x.Key.Currency, x)).ToArray();
        var totals = selected.GroupBy(x => x.Currency).OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => Row("合计", x.Key, x)).ToArray();
        return new(from.Date, to.Date, period, selected, totals, byTime, categories);
    }
}
