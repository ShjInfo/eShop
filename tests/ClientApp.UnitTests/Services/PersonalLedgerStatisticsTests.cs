using System.IO.Compression;
using System.Xml.Linq;
using eShop.ClientApp.Services.PersonalLedger;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class PersonalLedgerStatisticsTests
{
    [TestMethod]
    public void WeekCrossesCalendarYearAndCategoriesDoNotMixCurrenciesOrTransfers()
    {
        var entries = new[]
        {
            new LedgerEntry { Amount = 10, OccurredAt = new(2025, 12, 29), Category = "餐饮" },
            new LedgerEntry { Amount = 20, OccurredAt = new(2026, 1, 4, 23, 59, 59), Category = "餐饮" },
            new LedgerEntry { Amount = 100, OccurredAt = new(2026, 1, 5), Direction = "收入", Category = "工资" },
            new LedgerEntry { Amount = 50, OccurredAt = new(2026, 1, 5), Direction = "不计收支", Category = "转账" },
            new LedgerEntry { Amount = 5, OccurredAt = new(2026, 1, 5), Currency = "USD", Category = "餐饮" }
        };
        var report = LedgerStatistics.Create(entries, new(2025, 12, 29), new(2026, 1, 5), LedgerPeriod.Week);
        Assert.AreEqual(30m, report.ByTime.Single(x => x.Label == "2026-W01").Expense);
        Assert.AreEqual(70m, report.Totals.Single(x => x.Currency == "CNY").Net);
        Assert.AreEqual(50m, report.Totals.Single(x => x.Currency == "CNY").Neutral);
        Assert.AreEqual(-5m, report.Totals.Single(x => x.Currency == "USD").Net);
        var day = LedgerStatistics.Create(entries, new(2026, 1, 4), new(2026, 1, 4), LedgerPeriod.Day);
        Assert.HasCount(1, day.Entries); Assert.AreEqual(20m, day.Totals.Single().Expense);
        var month = LedgerStatistics.Create(entries, new(2025, 12, 1), new(2026, 1, 31), LedgerPeriod.Month);
        Assert.HasCount(3, month.ByTime);
        Assert.ThrowsExactly<FormatException>(() => LedgerStatistics.Create(entries, new(2026, 2, 1), new(2026, 1, 1), LedgerPeriod.Day));
    }

    [TestMethod]
    public void ExcelAndPdfExportsContainStatisticsAndSafeLiteralCells()
    {
        var entries = Enumerable.Range(0, 150).Select(i => new LedgerEntry
        {
            OccurredAt = new DateTime(2026, 1, 1).AddDays(i), Amount = 10.25m + i,
            Direction = i % 7 == 0 ? "收入" : i % 11 == 0 ? "不计收支" : "支出",
            Currency = i % 5 == 0 ? "USD" : "CNY", Category = i % 3 == 0 ? "餐饮" : i % 3 == 1 ? "交通" : "家庭日常用品和长名称分类测试",
            Counterparty = i == 0 ? "=HYPERLINK(\"https://example.test\")" : "社区商店", Note = "凭据保存在本机，报表只含流水文字。"
        }).ToArray();
        entries = entries.Append(new LedgerEntry { Amount = 5, Direction = "退款", RefundOf = entries[1].Id,
            Category = entries[1].Category, OccurredAt = new(2026, 5, 30), Counterparty = "社区商店", Note = "实际到账部分退款" }).ToArray();
        var report = LedgerStatistics.Create(entries, new(2026, 1, 1), new(2026, 6, 1), LedgerPeriod.Day);
        Assert.AreEqual(5m, report.Totals.Sum(x => x.Refund));
        var root = Path.Combine(AppContext.BaseDirectory, "ledger-report-qa"); Directory.CreateDirectory(root);
        var xlsx = Path.Combine(root, "sample-ledger.xlsx"); var pdf = Path.Combine(root, "sample-ledger.pdf");
        using (var output = File.Create(xlsx)) LedgerReportExporter.Excel(output, report);
        using (var output = File.Create(pdf)) LedgerReportExporter.Pdf(output, report);
        using var zip = ZipFile.OpenRead(xlsx);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        Assert.HasCount(3, zip.Entries.Where(x => x.FullName.StartsWith("xl/worksheets/sheet")).ToArray());
        using var input = zip.GetEntry("xl/worksheets/sheet3.xml").Open(); var sheet = XDocument.Load(input);
        Assert.IsFalse(sheet.Descendants(ns + "f").Any());
        Assert.IsTrue(sheet.Descendants(ns + "t").Any(x => x.Value.StartsWith("=HYPERLINK")));
        Assert.HasCount(154, sheet.Descendants(ns + "row").ToArray());
        Assert.IsTrue(File.ReadAllBytes(pdf).AsSpan(0, 5).SequenceEqual("%PDF-"u8));
    }
}
