using eShop.ClientApp.Services.PersonalLedger;
using eShop.Platform.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class PersonalLedgerRecognitionTests
{
    [TestMethod]
    public void PaginationKeepsOrderAndRestartsOnFilter()
    {
        var pages = new LedgerPagination<int>(30); pages.Reset(Enumerable.Range(0, 95));
        var all = new List<int>(); while (pages.HasMore) all.AddRange(pages.Next());
        CollectionAssert.AreEqual(Enumerable.Range(0, 95).ToArray(), all.ToArray());
        Assert.HasCount(0, pages.Next()); pages.Reset([99]); CollectionAssert.AreEqual(new[] { 99 }, pages.Next());
        Assert.AreEqual(1, pages.LoadedCount);
    }
    [TestMethod]
    public void ChartsFillGapsKeepCurrenciesSeparateAndPageLargeRanges()
    {
        var date = new DateTime(2026, 11, 1);
        var report = LedgerStatistics.Create([new() { Amount = 10, OccurredAt = date }, new() { Amount = 40, Currency = "USD", OccurredAt = date }], date, date.AddDays(29), LedgerPeriod.Day);
        var chart = LedgerChartData.Create(report, "CNY", false);
        Assert.AreEqual(10m, chart.Points[0].Expense); Assert.AreEqual(0m, chart.Points[1].Expense);
        Assert.AreEqual(3, chart.PageCount); Assert.HasCount(6, LedgerChartData.Create(report, "CNY", false, 99).Points);
        var huge = report with { From = new DateTime(2, 1, 1), To = DateTime.MaxValue.Date };
        Assert.HasCount(12, LedgerChartData.Create(huge, "CNY", false, 1).Points);
    }
    [TestMethod]
    public void PiePreservesSmallCategoryTotalsAndRefusesNegativeValues()
    {
        var date = new DateTime(2026, 11, 1);
        var report = LedgerStatistics.Create(Enumerable.Range(1, 12).Select(i => new LedgerEntry { Amount = i, Category = "类别" + i, OccurredAt = date }), date, date, LedgerPeriod.Day);
        var pie = LedgerChartData.Pie(report, "CNY", false); Assert.HasCount(8, pie.Points); Assert.AreEqual(78m, pie.Points.Sum(x => x.Expense));
        var negative = report with { ByCategory = [new("退款", "CNY", 1, 0, -10, 0)] };
        Assert.HasCount(0, LedgerChartData.Pie(negative, "CNY", false).Points);
    }
    [TestMethod]
    public void MappingParsesLocallyRejectsBalancesAndKeepsReferenceIdentity()
    {
        string[][] rows = [["交易日期", "交易金额", "交易单号", "余额"], ["2026-11-24", "12.30", "ABC123", "9999"], ["invalid", "20", "BAD", "9"]];
        var rule = new LedgerRecognitionRule("columns", new() { ["date"] = 0, ["amount"] = 1, ["reference"] = 2 });
        var result = LedgerMappedImporter.Parse(rows, 0, "微信", rule);
        Assert.HasCount(1, result.Entries); Assert.HasCount(1, result.Errors); Assert.AreEqual(12.30m, result.Entries[0].Amount);
        Assert.AreEqual(LedgerEntry.Key("微信", "ABC123"), result.Entries[0].Id);
        Assert.ThrowsExactly<FormatException>(() => LedgerMappedImporter.Parse(rows, 0, "银行", rule with { Columns = new() { ["date"] = 0, ["amount"] = 3 } }));
    }
    [TestMethod]
    public void AiSmsLocatorUsesOriginalFingerprintAndRejectsAmbiguity()
    {
        const string text = "【测试银行】尾号1234卡于2026-11-24消费人民币12.30元，余额900元。";
        var rule = new LedgerRecognitionRule("sms", [], "消费人民币", "元");
        var now = new DateTime(2026, 11, 24);
        Assert.AreEqual(LedgerSmsParser.Parse(text, now).Entry.Id, LedgerSmsParser.Parse(text, now, rule).Entry.Id);
        Assert.AreEqual(12.3m, LedgerSmsParser.Parse(text, now, rule).Entry.Amount);
        Assert.ThrowsExactly<FormatException>(() => LedgerSmsParser.Parse(text + "消费人民币20元。", now, rule));
        Assert.ThrowsExactly<FormatException>(() => LedgerSmsParser.Parse("本月累计消费人民币20元。", now, rule));
        Assert.AreEqual(LedgerSmsParser.Parse("消费人民币12元。", now).Entry.Id, LedgerSmsParser.Parse("消费人民币12元。", now.AddDays(1), rule).Entry.Id);
        Assert.IsFalse(LedgerRecognitionValidation.Redact(text).Contains("1234"));
        Assert.IsFalse(LedgerRecognitionValidation.Redact("尾号****1234卡").Contains("1234"));
        Assert.ThrowsExactly<FormatException>(() => LedgerRecognitionValidation.Redact("验证码123456"));
        Assert.IsFalse(LedgerRecognitionValidation.CanContribute(new("columns", new() { ["date"] = 0, ["amount"] = 1 }), ["客户张某", "金额"]));
    }
}
