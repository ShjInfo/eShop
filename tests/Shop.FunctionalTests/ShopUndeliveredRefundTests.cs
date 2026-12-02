using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    [DataRow("G01", 1)]
    [DataRow("G04", 10)]
    public Task PartialDeliveryRefundRestoresOnlyUndeliveredUnits(string scenario, int unitsPerPackage) => WithShopsAsync(async fixture =>
    {
        var executable = Environment.GetEnvironmentVariable("ESHOP_TEST_MOCKPAY_DLL");
        if (string.IsNullOrWhiteSpace(executable)) Assert.Inconclusive("Set ESHOP_TEST_MOCKPAY_DLL.");
        await using var host = await OpenHostedAsync(fixture, loopback: true);
        host.Services.GetRequiredService<IHostEnvironment>().EnvironmentName = Environments.Development;
        var settings = host.Services.GetRequiredService<IConfiguration>();
        var secret = Guid.NewGuid().ToString("N");
        settings["StockPayments:ShopSecret"] = secret;
        settings["RefundCallbacks:ShopSecret"] = secret;
        settings["RefundCallbacks:RequireEventEnvelope"] = "true";
        settings["LocalCommerce:OrderDisputesEnabled"] = "true";
        var gateway = FreeLoopbackUri();
        settings["Payments:Gateway:BaseUrl"] = gateway.AbsoluteUri;

        using var api = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
        using var pay = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = gateway };
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        var (productId, warehouseId) = await SeedRealTimeProductAsync(db, 10 * unitsPerPackage);
        var itemName = scenario == "G01" ? "家清纸品｜抽纸一提（6包）" : "办公耗材｜快递纸箱（件）";
        await db.ExecuteAsync("""
            UPDATE dbo.Product SET Name=@itemName,Price=30 WHERE Id=@productId;
            INSERT INTO dbo.ShopCoupon(Code,Name,IsPercentage,Discount,Enabled) VALUES('PAPER10','纸品验收折扣',true,10,true);
            """, new { productId, itemName });
        var bundleId = scenario == "G04" ? await db.ExecuteScalarAsync<long?>("""
            WITH created AS (INSERT INTO dbo.ShopBundle(Name,TotalPrice) VALUES('快递纸箱整箱（10件）',30) RETURNING Id)
            INSERT INTO dbo.ShopBundleLine(BundleId,ProductId,Quantity)
            SELECT Id,@productId,@unitsPerPackage FROM created RETURNING BundleId
            """, new { productId, unitsPerPackage }) : null;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        start.ArgumentList.Add(executable!);
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["MockPay__BaseUrl"] = gateway.AbsoluteUri;
        start.Environment["MockPay__CallbackOrigin"] = host.Urls.Single();
        start.Environment["MockPay__Secret"] = secret;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        try
        {
            await WaitAsync(async () =>
            {
                if (process.HasExited) throw new InvalidOperationException(await stderr);
                try { using var ping = await pay.GetAsync("/admin", Ct); return ping.IsSuccessStatusCode; }
                catch (HttpRequestException) { return false; }
            });

            const string root = "/api/hosted-shops/1";
            const string commerce = root + "/commerce";
            var buyer = Guid.NewGuid();
            var orderKey = Guid.NewGuid();
            var cart = await ReadAsync(HttpMethod.Put, commerce + "/cart", buyer,
                new { productId = bundleId.HasValue ? 0 : productId, bundleId, quantity = 2, expectedRevision = 0 });
            Assert.AreEqual(60m, cart.GetProperty("total").GetDecimal());
            cart = await ReadAsync(HttpMethod.Put, commerce + "/cart/coupon", buyer,
                new { code = "PAPER10", expectedRevision = cart.GetProperty("revision").GetInt64() });
            Assert.AreEqual(54m, cart.GetProperty("total").GetDecimal());
            var order = await ReadAsync(HttpMethod.Post, commerce + "/checkout", buyer, new
            {
                requestId = orderKey, revision = cart.GetProperty("revision").GetInt64(), expectedTotal = 54,
                expectedQuote = cart.GetProperty("quote").GetString(),
                shipping = new { recipient = "验收客户", phone = "10000000000", address = "隔离测试交付地址" }
            });
            var payUrl = order.GetProperty("payUrl").GetString()!;
            var page = await pay.GetStringAsync(payUrl, Ct);
            var token = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            Assert.IsFalse(string.IsNullOrWhiteSpace(token));
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token), ["outcome"] = "success", ["delay"] = "0", ["copies"] = "2"
            });
            using var payment = await pay.PostAsync(payUrl + "/confirm", form, Ct);
            Assert.AreEqual(HttpStatusCode.Redirect, payment.StatusCode);
            await WaitAsync(async () => await db.ExecuteScalarAsync<int>("SELECT PaymentStatus::int FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey", new { orderKey }) == 2);
            var stockAfterPayment = new StockBalance(8 * unitsPerPackage, 0, 8 * unitsPerPackage, 24 * unitsPerPackage);
            Assert.AreEqual(stockAfterPayment, await StockAsync(db, productId));

            var line = await db.QuerySingleAsync<PaperOrderLine>("""
                SELECT o.Id AS OrderId,i.Id AS LineId FROM dbo.ShopOrder o JOIN dbo.ShopOrderItem i ON i.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
                """, new { orderKey });
            var orders = $"{root}/api/shop/orders/{line.OrderId}";
            var deliveries = orders + "/deliveries";
            var onePack = new { warehouseId, lines = new[] { new { orderItemId = line.LineId, quantity = 1 } } };
            var delivery = await ReadAsync(HttpMethod.Post, deliveries, Owner, onePack, "deliver-one-pack");
            Assert.AreEqual(1, delivery.GetProperty("deliveryStatus").GetInt32());
            Assert.AreEqual(stockAfterPayment, await StockAsync(db, productId));

            var dispute = $"{commerce}/orders/{orderKey}/dispute";
            var review = $"{root}/api/order-dispute-review/{orderKey}";
            var opened = await ReadAsync(HttpMethod.Post, dispute, buyer,
                new { reason = scenario == "G01" ? "两提抽纸仅收到一提" : "两箱耗材仅收到一箱" });
            await ReadAsync(HttpMethod.Post, dispute + "/evidence", buyer, new { requestId = Guid.NewGuid(), statement = "到货清单只有一个销售包装" });
            await ReadAsync(HttpMethod.Post, $"{root}/api/order-disputes/{orderKey}/evidence", Owner,
                new { requestId = Guid.NewGuid(), statement = "仓库只交付了一个销售包装" });
            var refundLines = new[] { new { orderItemId = line.LineId, quantity = 1 } };
            await ExpectAsync(HttpMethod.Post, review + "/undelivered/quote", Viewer, HttpStatusCode.Forbidden, new { lines = refundLines });
            await ExpectAsync(HttpMethod.Post, review + "/undelivered/quote", Admin, HttpStatusCode.Conflict,
                new { lines = new[] { new { orderItemId = line.LineId, quantity = 2 } } });
            var quote = await ReadAsync(HttpMethod.Post, review + "/undelivered/quote", Admin, new { lines = refundLines });
            Assert.AreEqual(27m, quote.GetProperty("amount").GetDecimal());
            await ExpectAsync(HttpMethod.Post, review + "/undelivered", Admin, HttpStatusCode.Conflict,
                new { reason = "未交部分退款", expectedAmount = 30, lines = refundLines });
            await db.ExecuteAsync("UPDATE dbo.OnlineStockCommit SET QuantityRemaining=0,CostRemaining=0");
            await ExpectAsync(HttpMethod.Post, review + "/undelivered", Admin, HttpStatusCode.Conflict,
                new { reason = "未交部分退款", expectedAmount = 27, lines = refundLines });
            Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.UndeliveredRefund"));
            await db.ExecuteAsync("UPDATE dbo.OnlineStockCommit SET QuantityRemaining=@quantity,CostRemaining=@cost",
                new { quantity = unitsPerPackage, cost = unitsPerPackage * 3 });

            settings["Payments:Gateway:BaseUrl"] = FreeLoopbackUri().AbsoluteUri;
            var approval = new { reason = "未交部分退款", expectedAmount = 27, lines = refundLines };
            var pending = await ReadAsync(HttpMethod.Post, review + "/undelivered", Admin, approval);
            var refundKey = pending.GetProperty("refundKey").GetGuid();
            Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey", new { refundKey }));
            Assert.AreEqual(stockAfterPayment, await StockAsync(db, productId));
            await ExpectAsync(HttpMethod.Post, deliveries, Owner, HttpStatusCode.Conflict, onePack, "refunded-line-locked");
            await ExpectAsync(HttpMethod.Post, review + "/refund", Admin, HttpStatusCode.Conflict, new { refundKey });
            var held = await ReadAsync(HttpMethod.Get, orders, Owner);
            Assert.AreEqual(1m, held.GetProperty("items")[0].GetProperty("undeliveredRefundPendingQuantity").GetDecimal());

            settings["Payments:Gateway:BaseUrl"] = gateway.AbsoluteUri;
            await db.ExecuteAsync("UPDATE dbo.UndeliveredRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@refundKey", new { refundKey });
            var replay = await ReadAsync(HttpMethod.Post, review + "/undelivered", Admin, approval);
            Assert.AreEqual(refundKey, replay.GetProperty("refundKey").GetGuid());
            await WaitAsync(async () => await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey", new { refundKey }) == 1);
            var finished = await ReadAsync(HttpMethod.Post, review + "/refund", Admin, new { refundKey });
            Assert.AreEqual("closed", finished.GetProperty("state").GetString());
            var after = await ReadAsync(HttpMethod.Get, orders, Owner);
            var item = after.GetProperty("items")[0];
            Assert.AreEqual(1m, item.GetProperty("deliveredQuantity").GetDecimal());
            Assert.AreEqual(0m, item.GetProperty("returnedQuantity").GetDecimal());
            Assert.AreEqual(1m, item.GetProperty("undeliveredRefundedQuantity").GetDecimal());
            Assert.AreEqual(0m, item.GetProperty("availableToDeliver").GetDecimal());
            Assert.AreEqual(new StockBalance(9 * unitsPerPackage, 0, 9 * unitsPerPackage, 27 * unitsPerPackage), await StockAsync(db, productId));
            var posted = await db.QuerySingleAsync<PaperRefundLedger>("""
                SELECT r.Amount,r.ReceivableAmount,r.PrepaidAmount,o.PrepaidAmount AS PrepaidRemaining,
                    o.Deliverystatus::int AS DeliveryStatus,l.Quantity,l.Amount AS RestoredCost,l.Id AS InventoryLedgerId,r.FundTransactionId,
                    (SELECT count(*)::int FROM dbo.SalesReturn sr WHERE sr.ShopOrderId=o.Id) AS Returns
                FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
                JOIN dbo.InventoryLedger l ON l.SourceId=r.RefundKey WHERE r.RefundKey=@refundKey
                """, new { refundKey });
            Assert.AreEqual(27m, posted.Amount);
            Assert.AreEqual(0m, posted.ReceivableAmount);
            Assert.AreEqual(27m, posted.PrepaidAmount);
            Assert.AreEqual(0m, posted.PrepaidRemaining);
            Assert.AreEqual(2, posted.DeliveryStatus);
            Assert.AreEqual((decimal)unitsPerPackage, posted.Quantity);
            Assert.AreEqual(3m * unitsPerPackage, posted.RestoredCost);
            Assert.AreEqual(0, posted.Returns);
            await ExpectAsync(HttpMethod.Post, deliveries, Owner, HttpStatusCode.Conflict, onePack, "refunded-line-final");
            var completed = await ReadAsync(HttpMethod.Post, orders + "/complete", Owner, null, "complete-with-partial-refund");
            Assert.AreEqual(6, completed.GetProperty("orderStatus").GetInt32());
            TestContext.WriteLine($"PHYSICAL\t{scenario}\t{orderKey}\t{delivery.GetProperty("deliveryKey").GetGuid()}\t{opened.GetProperty("id").GetGuid()}\t{refundKey}\t54.00\t27.00\t{posted.InventoryLedgerId}\t{posted.FundTransactionId}\t{posted.Quantity}");

            async Task<JsonElement> ReadAsync(HttpMethod method, string path, Guid actor, object? value = null, string? key = null)
            {
                using var response = await SendAsync(api, method, path, actor, value, key);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
                return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            }

            async Task ExpectAsync(HttpMethod method, string path, Guid actor, HttpStatusCode expected, object value, string? key = null)
            {
                using var response = await SendAsync(api, method, path, actor, value, key);
                Assert.AreEqual(expected, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            }
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync(Ct);
            Console.WriteLine(await stdout);
            Console.WriteLine(await stderr);
        }

        async Task WaitAsync(Func<Task<bool>> expected)
        {
            var until = DateTime.UtcNow.AddSeconds(20);
            while (!await expected())
            {
                Assert.IsTrue(DateTime.UtcNow < until, "Timed out waiting for the payment or refund callback.");
                await Task.Delay(100, Ct);
            }
        }
    });

    private static Uri FreeLoopbackUri()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
    }

    private sealed record PaperOrderLine(long OrderId, long LineId);
    private sealed record PaperRefundLedger(decimal Amount, decimal ReceivableAmount, decimal PrepaidAmount, decimal PrepaidRemaining,
        int DeliveryStatus, decimal Quantity, decimal RestoredCost, long InventoryLedgerId, long FundTransactionId, int Returns);
}
