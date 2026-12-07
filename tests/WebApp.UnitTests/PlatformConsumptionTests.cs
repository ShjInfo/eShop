using System.Net;
using eShop.ConsumptionCalendar;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class PlatformConsumptionTests
{
    [TestMethod]
    public async Task PlatformCalendarUsesOwnReadOnlyFactsAndIndependentLedgerSync()
    {
        var november = new DateOnly(2026, 11, 30);
        var december = november.AddDays(1);
        var backend = new WorkspaceBackend
        {
            LedgerCalendar = new(new("version", null), [new(november, false, "CNY", 20m, "小账本已导入")])
        };
        backend.PlatformConsumption[("alice", new(2026, 11, 1))] = new(true, [
            new(november, false, "CNY", 20m, "隔离样店", "ALICE-PAID"),
            new(november, false, "USD", 8m, "隔离样店", "ALICE-USD")]);
        backend.PlatformConsumption[("alice", december)] = new(true, [
            new(december, true, "CNY", 7m, "隔离样店", "ALICE-PAID")], true);
        await using var host = await WorkspaceTestHost.StartAsync(sharedBackend: backend,
            settings: new Dictionary<string, string?> { ["PlatformConsumption:Enabled"] = "true" });
        using var browser = host.Browser();
        const string paidUrl = "/profile?calendar=platform&month=2026-11&day=2026-11-30";
        const string refundUrl = "/profile?calendar=platform&month=2026-12&day=2026-12-01";
        Assert.DoesNotContain("ALICE-PAID", await Read(paidUrl));
        Assert.IsFalse(backend.Calls.Any(call => call.Contains("/api/pos-orders/consumption-calendar", StringComparison.Ordinal)));
        using var signIn = await browser.GetAsync("/__test/signin/alice");
        var paid = await Read(paidUrl);
        Assert.Contains("CNY 20.00", paid);
        Assert.Contains("USD 8.00", paid);
        Assert.Contains("ALICE-PAID", paid);
        Assert.DoesNotContain("小账本已导入", paid);
        Assert.AreEqual(1, backend.Calls.Count(call => call.Contains("/api/pos-orders/consumption-calendar", StringComparison.Ordinal)));
        var refreshed = await Read(paidUrl);
        Assert.Contains("CNY 20.00", refreshed);
        Assert.DoesNotContain("CNY 40.00", refreshed);
        Assert.IsFalse(backend.Calls.Any(call => call.Contains("/account/consumption-calendar?month=", StringComparison.Ordinal)));

        var refund = await Read(refundUrl);
        Assert.Contains("CNY -7.00", refund);
        Assert.Contains("ALICE-PAID", refund);
        Assert.Contains("部分流水暂无法核实或读取", refund);
        Assert.Contains("返回概览", refund);
        var ledger = await Read("/profile?month=2026-11&day=2026-11-30");
        Assert.Contains("小账本已导入", ledger);
        Assert.DoesNotContain("ALICE-PAID", ledger);
        backend.LedgerCalendar = new(new(null, null), []);
        Assert.Contains("ALICE-PAID", await Read(paidUrl));

        using var switchAccount = await browser.GetAsync("/__test/signin/bob");
        Assert.DoesNotContain("ALICE-PAID", await Read(paidUrl));
        Assert.IsTrue(backend.Calls.Any(call => call.StartsWith("bob:/api/pos-orders/consumption-calendar?", StringComparison.Ordinal)));

        async Task<string> Read(string path)
        {
            using var response = await browser.GetAsync(path);
            response.EnsureSuccessStatusCode();
            Assert.IsTrue(response.Headers.CacheControl?.NoStore);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }
    }
}
