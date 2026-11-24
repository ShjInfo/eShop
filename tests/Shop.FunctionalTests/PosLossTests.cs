using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task LossPreventionRulesEnforceBoundApprovalsAndRetainDeniedEvents() => WithShopsAsync(async fixture =>
    {
        await using var server = await OpenHostedAsync(fixture);
        using var client = server.GetTestClient();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var (product, warehouse) = await SeedRealTimeProductAsync(db, 8);
        const string pos = "/api/hosted-shops/1/api/shop/pos";
        var terminal = await Ok<PosTerminal>(HttpMethod.Post, "/terminals", new PosTerminalInput(Guid.NewGuid(), "F9", warehouse), "terminal");
        var shift = await Ok<PosShift>(HttpMethod.Post, "/shifts", new PosOpenShift(Guid.NewGuid(), terminal.Id, 0), "shift");

        var defaults = await Ok<PosLossRules>(HttpMethod.Get, "/loss/rules");
        Assert.AreEqual(new PosLossLimit(3, "Warn"), defaults.DuplicateScan);
        var scan = new PosLossScan(Guid.NewGuid(), product, 1.5m);
        await Ok<PosLossScan>(HttpMethod.Post, "/loss/scans", scan, "scan");
        await Ok<PosLossScan>(HttpMethod.Post, "/loss/scans", scan, "scan");
        var filtered = await Ok<PosLossLogRow[]>(HttpMethod.Get, $"/loss/log?type=DuplicateScan&cashier={Owner:D}");
        Assert.HasCount(1, filtered);
        Assert.AreEqual("Logged", filtered.Single().Status);
        Assert.IsEmpty(await Ok<PosLossLogRow[]>(HttpMethod.Get, "/loss/log?from=2099-01-01T00:00:00Z"));

        var rules = new PosLossRules(defaults.DuplicateScan, new(20, "Block"), new(5, "Approve"), new(1, "Approve"), new(1, "Approve"));
        Assert.IsTrue(defaults.DuplicateScan!.AllowsOffline);
        Assert.IsFalse(rules.Discount!.AllowsOffline);
        Assert.IsFalse(rules.RefundAmount!.AllowsOffline);
        await Ok<PosLossRules>(HttpMethod.Put, "/loss/rules", rules with { DuplicateScan = new(3, "Approve") });
        var offlineScan = scan with { ScanId = Guid.NewGuid(), Offline = true };
        await Ok<PosLossScan>(HttpMethod.Post, "/loss/scans", offlineScan, "offline-scan");
        Assert.IsEmpty(await Ok<PosLossLogRow[]>(HttpMethod.Get, "/loss/approvals"));
        Assert.AreEqual("Logged", (await Ok<PosLossLogRow[]>(HttpMethod.Get, "/loss/log?type=DuplicateScan"))
            .Single(row => row.Detail.Contains("离线上报", StringComparison.Ordinal)).Status);
        await Ok<PosLossRules>(HttpMethod.Put, "/loss/rules", rules);
        var reduced = new PosSaleInput(Guid.NewGuid(), shift.Id, [new(product, 1, 5)], new("Manual", "Cash", 10));
        await Problem(HttpMethod.Post, "/sales", reduced, reduced.SaleKey.ToString("N"), "pos_loss_blocked");
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosPayment"));
        Assert.HasCount(1, await Ok<PosLossLogRow[]>(HttpMethod.Get, "/loss/log?type=Discount"));
        await Ok<PosLossRules>(HttpMethod.Put, "/loss/rules", rules with { Discount = new(20, "Warn") });
        var warned = await Ok<PosReceipt>(HttpMethod.Post, "/sales", reduced, reduced.SaleKey.ToString("N"));
        Assert.Contains("折扣超过阈值", warned.LossWarnings!);
        await Ok<PosLossRules>(HttpMethod.Put, "/loss/rules", rules);

        var sale = new PosSaleInput(Guid.NewGuid(), shift.Id, [new(product, 3)], new("Manual", "Cash", 30));
        var receipt = await Ok<PosReceipt>(HttpMethod.Post, "/sales", sale, sale.SaleKey.ToString("N"));
        var refund = new PosRefundInput(shift.Id, [new(receipt.Lines.Single().DeliveryItemId, 1)], "验收");
        var returns = $"/sales/{receipt.OrderId}/returns";
        await Problem(HttpMethod.Post, returns, refund, "refund-reject", "pos_loss_approval_required");
        var rejected = (await Ok<PosLossLogRow[]>(HttpMethod.Get, "/loss/approvals")).Single();
        using var forbidden = await SendAsync(client, HttpMethod.Post, pos + $"/loss/approvals/{rejected.Id:D}", Viewer,
            new PosLossDecision(true, "越权"));
        Assert.AreEqual(HttpStatusCode.Forbidden, forbidden.StatusCode);
        await Ok<PosLossDecision>(HttpMethod.Post, $"/loss/approvals/{rejected.Id:D}", new PosLossDecision(false, "单据需复核"));
        await Problem(HttpMethod.Post, returns, refund, "refund-reject", "pos_loss_rejected");
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosRefund"));

        await Problem(HttpMethod.Post, returns, refund, "refund-approve", "pos_loss_approval_required");
        var approved = (await Ok<PosLossLogRow[]>(HttpMethod.Get, "/loss/approvals")).Single();
        await Ok<PosLossDecision>(HttpMethod.Post, $"/loss/approvals/{approved.Id:D}", new PosLossDecision(true, "已核验退货"));
        var result = await Ok<PosRefundResult>(HttpMethod.Post, returns, refund, "refund-approve");
        Assert.AreEqual(10m, result.Amount);
        Assert.AreEqual(result.Amount, (await Ok<PosRefundResult>(HttpMethod.Post, returns, refund, "refund-approve")).Amount);

        await Ok<PosLossRules>(HttpMethod.Put, "/loss/rules", rules with { RefundAmount = null });
        await Problem(HttpMethod.Post, returns, refund, "refund-count", "pos_loss_approval_required");
        Assert.AreEqual("RefundCount", (await Ok<PosLossLogRow[]>(HttpMethod.Get, "/loss/approvals")).Single().Type);

        var reviewed=await Ok<PosShiftSummary>(HttpMethod.Get,$"/shifts/{shift.Id}/summary");
        var close = new PosCloseShift(0, 0, "钱箱差异验收", 0,reviewed.Revision);
        var closePath = $"/shifts/{shift.Id}/close";
        await Problem(HttpMethod.Post, closePath, close, "close", "pos_loss_approval_required");
        var pending = (await Ok<PosLossLogRow[]>(HttpMethod.Get, "/loss/approvals")).Single(row => row.Type == "CloseDifference");
        await db.ExecuteAsync("UPDATE dbo.PosLossEvent SET ExpiresOnUtc=now()-interval '1 second' WHERE Id=@Id", pending);
        using var expired = await SendAsync(client, HttpMethod.Post, pos + $"/loss/approvals/{pending.Id:D}", Owner,
            new PosLossDecision(true, "已过期"));
        Assert.AreEqual(HttpStatusCode.Conflict, expired.StatusCode);
        await Problem(HttpMethod.Post, closePath, close, "close", "pos_loss_approval_required");
        var renewed = (await Ok<PosLossLogRow[]>(HttpMethod.Get, "/loss/approvals")).Single(row => row.Type == "CloseDifference");
        Assert.AreNotEqual(pending.Id, renewed.Id);
        await Ok<PosLossDecision>(HttpMethod.Post, $"/loss/approvals/{renewed.Id:D}", new PosLossDecision(true, "已清点现金"));
        Assert.IsNotNull((await Ok<PosShift>(HttpMethod.Post, closePath, close, "close")).ClosedOnUtc);
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosLossEvent WHERE Status='Used'"));
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='PosLossEvent'"));

        async Task<T> Ok<T>(HttpMethod method, string path, object? input = null, string? key = null)
        {
            using var response = await SendAsync(client, method, pos + path, Owner, input, key);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }

        async Task Problem(HttpMethod method, string path, object input, string key, string expected)
        {
            using var response = await SendAsync(client, method, pos + path, Owner, input, key);
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode, body);
            Assert.Contains(expected, body);
        }
    });
}
