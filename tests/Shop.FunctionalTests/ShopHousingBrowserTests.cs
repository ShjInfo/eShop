using System.Net;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task HousingReferralBrowserChecksAuthorityCommissionAndRefund()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_WEB_DLL")))
            Assert.Inconclusive("Build Shop.RepairBrowserHost and configure the isolated browser fixture.");
        return VerifyTradeAsync("S11", 0, housingBrowser: true);
    }

    private sealed class HousingBrowserClock : TimeProvider
    {
        private long offset;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref offset));
        public void MovePastDeadline() => Interlocked.Exchange(ref offset, TimeSpan.FromDays(8).Ticks);
    }

    private async Task VerifyHousingFromBrowserAsync(HttpClient api, NpgsqlConnection db, Uri gateway,
        Dictionary<string, RepairBrowserActor> actors, HousingBrowserClock clock)
    {
        const string root = "/api/hosted-shops/1";
        var buyer = actors["customer"].Person;
        var counterparty = actors["landlord"].Person;
        var worker = actors["merchant"].Person;
        var quoteKeys = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var due = clock.GetUtcNow().AddDays(7);
        foreach (var quoteKey in quoteKeys)
        {
            using var created = await SendAsync(api, HttpMethod.Post, root + "/api/referral-quotes", Owner, new
            {
                quoteKey, category = "S11", buyer, counterparty, worker, subjectReference = $"HOME-{quoteKey:N}",
                scope = "城北两居住宅：核对受托房源，安排一次看房并保存客户验收。", baseFee = 100m,
                resultFee = 900m, baseDueAt = due, resultUntil = due.AddDays(7)
            });
            Assert.AreEqual(HttpStatusCode.OK, created.StatusCode, await created.Content.ReadAsStringAsync(Ct));
            var quotePath = $"{root}/commerce/referral-quotes/{quoteKey:D}";
            using var unauthorizedCheckout = await SendAsync(api, HttpMethod.Post, quotePath + "/approve", buyer,
                new { expectedBaseFee = 100m, expectedResultFee = 900m });
            Assert.AreEqual(HttpStatusCode.Conflict, unauthorizedCheckout.StatusCode);
            using var impersonatedLandlord = await SendAsync(api, HttpMethod.Post, quotePath + "/authorization", buyer);
            Assert.AreEqual(HttpStatusCode.NotFound, impersonatedLandlord.StatusCode);
        }

        var clockProof = Guid.NewGuid().ToString("N");
        var advanced = false;
        var artifacts = await RunCommerceBrowserAsync(api, actors, "housing-referral-live.cjs", new()
        {
            ["HOUSING_INTENT_QUOTE"] = quoteKeys[0].ToString("D"),
            ["HOUSING_FORMAL_QUOTE"] = quoteKeys[1].ToString("D"),
            ["HOUSING_REFUND_QUOTE"] = quoteKeys[2].ToString("D"),
            ["HOUSING_CLOCK_PROOF"] = clockProof
        }, path =>
        {
            if (advanced || !File.Exists(Path.Combine(path, clockProof + ".request"))) return;
            clock.MovePastDeadline();
            advanced = true;
            File.WriteAllText(Path.Combine(path, clockProof + ".ready"), clock.GetUtcNow().ToString("O"));
        });
        Assert.IsTrue(advanced, "The deadline scenario must advance the isolated clock.");
        using var browser = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(artifacts, "housing-orders.json"), Ct));
        var runs = browser.RootElement;
        var intentKey = runs.GetProperty("intent").GetProperty("baseOrder").GetGuid();
        var formal = runs.GetProperty("formal");
        var refund = runs.GetProperty("unfulfilled");
        var intentEvidence = runs.GetProperty("intent").GetProperty("evidenceKey").GetGuid();
        using var refused = await SendAsync(api, HttpMethod.Post, $"{root}/commerce/referral-orders/{intentKey:D}/result-checkout", buyer,
            new { requestId = Guid.NewGuid(), evidenceKey = intentEvidence, expectedAmount = 900m });
        Assert.AreEqual(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ReferralResultClaim"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ReferralPayment WHERE Kind='Result'"));
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ReferralQuote WHERE AuthorizedAt IS NOT NULL AND ApprovedAt IS NOT NULL"));
        var receipts = new
        {
            intent = await PaymentAsync(intentKey, 100m, 0m),
            formalBase = await PaymentAsync(formal.GetProperty("baseOrder").GetGuid(), 100m, 0m),
            formalCommission = await PaymentAsync(formal.GetProperty("resultOrder").GetGuid(), 900m, 0m),
            unfulfilled = await PaymentAsync(refund.GetProperty("baseOrder").GetGuid(), 100m, 100m)
        };
        Assert.AreEqual(receipts.unfulfilled.RefundKey, refund.GetProperty("refundKey").GetGuid());
        Assert.IsNotNull(receipts.unfulfilled.FundTransactionId);
        var ids = quoteKeys.Concat(new[] { intentKey, receipts.formalBase.OrderKey, receipts.formalCommission.OrderKey,
            receipts.unfulfilled.OrderKey, receipts.unfulfilled.RefundKey!.Value }).ToArray();
        var audit = (await db.QueryAsync<HousingBrowserAudit>("""
            SELECT Id,EntityId,Action,OperatorId,OccurredOnUtc FROM dbo.DocumentAudit WHERE EntityId=ANY(@ids) ORDER BY Id
            """, new { ids })).ToArray();
        foreach (var quoteKey in quoteKeys)
        {
            var grant = audit.Single(entry => entry.EntityId == quoteKey && entry.Action == "AuthorizeIntroduction");
            Assert.AreEqual<Guid?>(counterparty, grant.OperatorId);
        }
        var evidence = new { browser = runs, receipts, audit };
        var json = JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(artifacts, "housing-receipts.json"), json, Ct);
        TestContext.WriteLine(json);

        async Task<ServiceTestPayment> PaymentAsync(Guid key, decimal paid, decimal returned)
        {
            var row = await db.QuerySingleAsync<ServiceTestPayment>("""
                SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                    coalesce(a.Amount,0) AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
                FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                LEFT JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
                WHERE o.ShopOrderKey=@key
                """, new { key });
            Assert.AreEqual(paid, row.Paid);
            Assert.AreEqual(paid - returned, row.Earned);
            Assert.AreEqual(0m, row.Residual);
            Assert.AreEqual(returned, row.Amount ?? 0);
            await VerifyGatewayRefundAsync(gateway, row.PaymentKey, key, returned);
            return row;
        }
    }

    private sealed record HousingBrowserAudit(long Id, Guid EntityId, string Action, Guid? OperatorId, DateTime OccurredOnUtc);
}
