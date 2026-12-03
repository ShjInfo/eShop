using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task ApplianceRepairBrowserConnectsCatalogToSettlement()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_WEB_DLL")))
            Assert.Inconclusive("Build Shop.RepairBrowserHost and set ESHOP_TEST_REPAIR_WEB_DLL for the isolated browser run.");
        return VerifyTradeAsync("S04", 0, repairBrowser: true);
    }

    private sealed record RepairBrowserActor(Guid Person, string Token);

    private Dictionary<string, RepairBrowserActor> NewRepairBrowserActors() => new()
    {
        ["customer"] = new(Guid.NewGuid(), Guid.NewGuid().ToString("N")),
        ["merchant"] = new(Owner, Guid.NewGuid().ToString("N")),
        ["reviewer"] = new(Admin, Guid.NewGuid().ToString("N")),
        ["other"] = new(Guid.NewGuid(), Guid.NewGuid().ToString("N"))
    };

    private async Task VerifyRepairFromBrowserAsync(HttpClient api, NpgsqlConnection db, Uri gateway,
        Dictionary<string, RepairBrowserActor> actors)
    {
        const string root = "/api/hosted-shops/1";
        var normalQuote = Guid.NewGuid();
        var disputeQuote = Guid.NewGuid();
        foreach (var quoteId in new[] { normalQuote, disputeQuote })
        {
            using var response = await SendAsync(api, HttpMethod.Post, root + "/api/repair/quotes", Owner, new
            {
                quoteId, buyer = actors["customer"].Person, address = "城北片区隔离测试地址",
                workScope = "壁挂式空调排水异常上门检修、通电试机", visitFee = 60m, laborRate = 2m,
                laborMinutes = 30, partName = "同规格排水软管（示例）", partPrice = 80m, partCount = 1
            });
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        var artifacts = await RunCommerceBrowserAsync(api, actors, "appliance-repair-live.cjs", new Dictionary<string, string>
        {
            ["REPAIR_FIXTURE_NORMAL_QUOTE"] = normalQuote.ToString("D"),
            ["REPAIR_FIXTURE_DISPUTE_QUOTE"] = disputeQuote.ToString("D")
        });
        using var journeys = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(artifacts, "browser-orders.json"), Ct));
        var normal = await CheckAsync(journeys.RootElement.GetProperty("normal"), 80m, 0m, 0m);
        var disputed = await CheckAsync(journeys.RootElement.GetProperty("disputed"), 160m, 20m, 80m);
        var caseState = await db.QuerySingleAsync<Guid>("""
            SELECT d.Id FROM dbo.HostedOrderDispute d JOIN dbo.ShopOrder o ON o.Id=d.OrderId
            WHERE o.ShopOrderKey=@key AND d.RefundKey IS NOT NULL
            """, new { key = disputed[0].OrderKey });
        var audit = new { normalQuote, disputeQuote, caseState, normal, disputed };
        var json = JsonSerializer.Serialize(audit, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(artifacts, "payment-receipts.json"), json, Ct);
        TestContext.WriteLine(json);

        async Task<ServiceTestPayment[]> CheckAsync(JsonElement journey, decimal extraPaid, decimal mainRefund, decimal extraRefund)
        {
            var mainKey = journey.GetProperty("main").GetGuid();
            var extraKey = journey.GetProperty("extra").GetGuid();
            var rows = (await db.QueryAsync<ServiceTestPayment>("""
                SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                    a.Amount AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
                FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
                LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
                WHERE o.ShopOrderKey IN (@mainKey,@extraKey) AND o.DeliveryStatus=2
                """, new { mainKey, extraKey })).ToDictionary(x => x.OrderKey);
            Assert.HasCount(2, rows);
            var main = rows[mainKey];
            var extra = rows[extraKey];
            await CheckPaymentAsync(main, 200m, mainRefund);
            await CheckPaymentAsync(extra, extraPaid, extraRefund);
            return [main, extra];
        }

        async Task CheckPaymentAsync(ServiceTestPayment payment, decimal paid, decimal refund)
        {
            Assert.AreEqual(paid, payment.Paid);
            Assert.AreEqual(paid - refund, payment.Earned);
            Assert.AreEqual(0m, payment.Residual);
            Assert.AreEqual(refund, payment.Amount ?? 0);
            if (refund > 0)
            {
                Assert.IsNotNull(payment.RefundKey);
                Assert.IsNotNull(payment.FundTransactionId);
            }
            await VerifyGatewayRefundAsync(gateway, payment.PaymentKey, payment.OrderKey, refund);
        }
    }

    private async Task<string> RunCommerceBrowserAsync(HttpClient api, Dictionary<string, RepairBrowserActor> actors,
        string script, Dictionary<string, string> inputs, Action<string>? poll = null, bool listingWorkspace = false)
    {
        var web = FreeLoopbackUri();
        var bootstrap = Guid.NewGuid().ToString("N");
        var artifacts = Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS")
            ?? throw new InvalidOperationException("Set ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS for the acceptance evidence.");
        var repo = Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_REPO")
            ?? throw new InvalidOperationException("Set ESHOP_TEST_REPAIR_REPO to the source checkout being verified.");
        Directory.CreateDirectory(artifacts);
        var webStart = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = repo };
        webStart.ArgumentList.Add(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_WEB_DLL")!);
        webStart.Environment["REPAIR_FIXTURE_API"] = api.BaseAddress!.AbsoluteUri;
        webStart.Environment["REPAIR_FIXTURE_WEB"] = web.AbsoluteUri;
        webStart.Environment["REPAIR_FIXTURE_BOOTSTRAP"] = bootstrap;
        if (listingWorkspace) webStart.Environment["LISTING_FIXTURE_WORKSPACE"] = "1";
        foreach (var actor in actors) webStart.Environment["REPAIR_FIXTURE_TOKEN_" + actor.Key] = actor.Value.Token;
        using var webProcess = Process.Start(webStart)!;
        try
        {
            using var client = new HttpClient { BaseAddress = web };
            var stop = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                Assert.IsFalse(webProcess.HasExited, "The isolated WebApp exited.");
                try
                {
                    using var ready = await client.GetAsync("/fixture/ready", Ct);
                    if (ready.IsSuccessStatusCode) break;
                }
                catch (HttpRequestException) { }
                Assert.IsTrue(DateTime.UtcNow < stop, "The isolated WebApp did not start.");
                await Task.Delay(150, Ct);
            }

            var nodeStart = new ProcessStartInfo(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_NODE") ?? "node")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = repo
            };
            nodeStart.ArgumentList.Add(Path.Combine(repo, "tests", "WebApp.UnitTests", script));
            nodeStart.Environment["REPAIR_FIXTURE_WEB"] = web.AbsoluteUri;
            nodeStart.Environment["REPAIR_FIXTURE_BOOTSTRAP"] = bootstrap;
            foreach (var (name, value) in inputs) nodeStart.Environment[name] = value;
            using var browser = Process.Start(nodeStart)!;
            try
            {
                var output = browser.StandardOutput.ReadToEndAsync(Ct);
                var errors = browser.StandardError.ReadToEndAsync(Ct);
                var exit = browser.WaitForExitAsync(Ct);
                while (poll is not null && !exit.IsCompleted)
                {
                    poll(artifacts);
                    await Task.WhenAny(exit, Task.Delay(100, Ct));
                }
                await exit;
                TestContext.WriteLine(await output);
                Assert.AreEqual(0, browser.ExitCode, await errors);
            }
            finally
            {
                if (!browser.HasExited) browser.Kill(entireProcessTree: true);
            }

            return artifacts;
        }
        finally
        {
            if (!webProcess.HasExited) webProcess.Kill(entireProcessTree: true);
            await webProcess.WaitForExitAsync(CancellationToken.None);
        }

    }
}
