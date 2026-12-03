using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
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
    [DataRow("D01", "template", "家庭记账表", "ledger.csv", 12.50)]
    [DataRow("D02", "learning", "烘焙讲义", "course.txt", 23.00)]
    [DataRow("D03", "design", "设计素材", "icons.zip", 35.50)]
    [DataRow("D04", "software", "文件转换工具", "convert.zip", 49.90)]
    public Task DownloadCategoryCheckoutAndApprovedRefundRevokeThePurchasedVersion(string scenario, string category,
        string name, string fileName, double price) => WithShopsAsync(async fixture =>
    {
        var random = CommerceRandom(scenario);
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
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var gateway = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
        listener.Stop();
        settings["Payments:Gateway:BaseUrl"] = gateway.AbsoluteUri;

        using var api = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
        using var pay = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = gateway };
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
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
            const string publish = root + "/api/downloads";
            var buyer = Guid.NewGuid();
            var amount = (decimal)price + RandomPrice(random, 1, 929);
            var body = BuildFile($"first-{random.Next(1000, 10000)}");
            var input = new
            {
                replacesVersion = (Guid?)null, category, name, unitPrice = amount, fileName, body,
                licenseTerms = "本账号个人使用，禁止转授权", platformName = category == "software" ? "Windows" : null,
                downloadDays = random.Next(3,31), downloadLimit = random.Next(2,6)
            };
            await ExpectAsync(HttpMethod.Post, publish, Owner, HttpStatusCode.NotFound, input);
            settings["LocalCommerce:DownloadsEnabled"] = "true";
            await ExpectAsync(HttpMethod.Post, publish, buyer, HttpStatusCode.Forbidden, input);
            await ExpectAsync(HttpMethod.Post, publish, Owner, HttpStatusCode.BadRequest, new
            {
                input.category, input.name, input.unitPrice, fileName = "../" + fileName, input.body,
                input.licenseTerms, input.platformName, input.downloadDays, input.downloadLimit
            });
            var offer = await ReadAsync(HttpMethod.Post, publish, Owner, input);
            var offerId = offer.GetProperty("offerId").GetGuid();
            var versionId = offer.GetProperty("versionId").GetGuid();
            var digest = Convert.ToHexStringLower(SHA256.HashData(body));
            Assert.AreEqual(digest, offer.GetProperty("fileDigest").GetString());
            var storefront = $"{root}/commerce/downloads/{offerId}";
            var orderKey = Guid.NewGuid();
            var orderPath = $"{root}/commerce/download-orders/{orderKey}";
            var disputePath = $"{root}/commerce/orders/{orderKey}/dispute";
            var review = $"{root}/api/order-dispute-review/{orderKey}";
            var request = new { requestId = orderKey, versionId, expectedTotal = amount, currencyCode = "CNY" };
            await ExpectAsync(HttpMethod.Post, storefront + "/checkout", buyer, HttpStatusCode.Conflict,
                new { request.requestId, request.versionId, expectedTotal = amount - 1, request.currencyCode });
            var order = await ReadAsync(HttpMethod.Post, storefront + "/checkout", buyer, request);
            Assert.AreEqual(amount, order.GetProperty("total").GetDecimal());
            Assert.IsTrue(order.GetProperty("isDownload").GetBoolean());
            Assert.IsFalse(order.GetProperty("statusText").GetString()!.Contains("库存", StringComparison.Ordinal));
            Assert.AreEqual(1, order.GetProperty("items")[0].GetProperty("quantity").GetInt32());
            var replay = await ReadAsync(HttpMethod.Post, storefront + "/checkout", buyer, request);
            Assert.AreEqual(orderKey, replay.GetProperty("requestId").GetGuid());
            await ExpectAsync(HttpMethod.Post, orderPath + "/file", buyer, HttpStatusCode.Conflict);
            await ExpectAsync(HttpMethod.Post, orderPath + "/file", Viewer, HttpStatusCode.NotFound);

            var payUrl = order.GetProperty("payUrl").GetString()!;
            var page = await pay.GetStringAsync(payUrl, Ct);
            var token = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            Assert.IsFalse(string.IsNullOrWhiteSpace(token));
            var copies = random.Next(1,3);
            TestContext.WriteLine($"COMMERCE_CALLBACK\t{scenario}\t{orderKey}\t{copies}");
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token), ["outcome"] = "success", ["delay"] = "0",
                ["copies"] = copies.ToString(System.Globalization.CultureInfo.InvariantCulture)
            });
            using var payResult = await pay.PostAsync(payUrl + "/confirm", form, Ct);
            Assert.AreEqual(HttpStatusCode.Redirect, payResult.StatusCode, await payResult.Content.ReadAsStringAsync(Ct));
            await WaitAsync(async () => await db.ExecuteScalarAsync<int>("SELECT PaymentStatus::int FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey", new { orderKey }) == 2);

            var newer = await ReadAsync(HttpMethod.Post, publish, Owner, new
            {
                replacesVersion = versionId, input.category, input.name, unitPrice = amount + 1, input.fileName,
                body = BuildFile("second"), licenseTerms = "新版许可独立核对", input.platformName, input.downloadDays, input.downloadLimit
            });
            Assert.AreEqual(offerId, newer.GetProperty("offerId").GetGuid());
            Assert.AreNotEqual(versionId, newer.GetProperty("versionId").GetGuid());
            await ExpectAsync(HttpMethod.Post, storefront + "/checkout", buyer, HttpStatusCode.Conflict,
                new { requestId = Guid.NewGuid(), request.versionId, request.expectedTotal, request.currencyCode });
            var terms = await ReadAsync(HttpMethod.Get, orderPath, buyer);
            Assert.AreEqual(versionId, terms.GetProperty("versionId").GetGuid());
            Assert.AreEqual(digest, terms.GetProperty("fileDigest").GetString());
            Assert.AreEqual(input.licenseTerms, terms.GetProperty("licenseTerms").GetString());
            Assert.AreEqual(input.platformName, terms.GetProperty("platformName").GetString());
            var physical = await db.QuerySingleAsync<PhysicalOrderKeys>("""
                SELECT o.Id AS OrderId,i.Id AS LineId,(SELECT Id FROM dbo.Warehouse WHERE IsDefault AND IsActive) AS WarehouseId
                FROM dbo.ShopOrder o JOIN dbo.ShopOrderItem i ON i.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
                """, new { orderKey });
            using var ship = await SendAsync(api, HttpMethod.Post, $"{root}/api/shop/orders/{physical.OrderId}/deliveries", Owner,
                new { physical.WarehouseId, lines = new[] { new { orderItemId = physical.LineId, quantity = 1 } } }, "download-shipping-rejected");
            Assert.AreEqual(HttpStatusCode.Conflict, ship.StatusCode, await ship.Content.ReadAsStringAsync(Ct));
            using var download = await SendAsync(api, HttpMethod.Post, orderPath + "/file", buyer);
            Assert.AreEqual(HttpStatusCode.OK, download.StatusCode);
            CollectionAssert.AreEqual(body, await download.Content.ReadAsByteArrayAsync(Ct));
            var accessId = Guid.Parse(download.Headers.GetValues("X-Download-Access-Id").Single());

            var reason = category switch
            {
                "template" => "表格无法用于约定的记账用途",
                "learning" => "讲义缺少约定练习页",
                "design" => "对成交版本的素材许可范围有异议",
                _ => "申诉 Windows 版工具未正常运行"
            };
            var dispute = await ReadAsync(HttpMethod.Post, disputePath, buyer, new { reason });
            Assert.AreEqual(reason, dispute.GetProperty("reason").GetString());
            await ReadAsync(HttpMethod.Post, disputePath + "/evidence", buyer,
                new { requestId = Guid.NewGuid(), statement = $"请按保存的成交版本核对。{reason}" });
            await ReadAsync(HttpMethod.Post, $"{root}/api/order-disputes/{orderKey}/evidence", Owner,
                new { requestId = Guid.NewGuid(), statement = "确认同意取消授权并退款" });
            await ExpectAsync(HttpMethod.Post, orderPath + "/file", buyer, HttpStatusCode.Conflict);
            var refundPath = $"{root}/api/download-refunds/{orderKey}";
            await ExpectAsync(HttpMethod.Post, refundPath, Admin, HttpStatusCode.Conflict);
            await ExpectAsync(HttpMethod.Post, review + "/decision", Admin, HttpStatusCode.Conflict,
                new { reason = "金额错误", refundAmount = amount - 1 });
            var decision = await ReadAsync(HttpMethod.Post, review + "/decision", Admin, new { reason = "批准原路退回", refundAmount = amount });
            Assert.AreEqual("awaiting-refund", decision.GetProperty("state").GetString());
            var refund = await ReadAsync(HttpMethod.Post, refundPath, Admin);
            var refundKey = refund.GetProperty("refundKey").GetGuid();
            await WaitAsync(async () => await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey", new { refundKey }) == 1);
            var refundReplay = await ReadAsync(HttpMethod.Post, refundPath, Admin);
            Assert.AreEqual(refundKey, refundReplay.GetProperty("refundKey").GetGuid());
            var finished = await ReadAsync(HttpMethod.Post, review + "/refund", Admin, new { refundKey });
            Assert.AreEqual("closed", finished.GetProperty("state").GetString());
            Assert.AreEqual(2, finished.GetProperty("evidence").GetArrayLength());
            await ExpectAsync(HttpMethod.Post, orderPath + "/file", buyer, HttpStatusCode.Conflict);

            var records = await db.QuerySingleAsync<DownloadScenarioLedger>("""
                SELECT o.ConfirmedPaidAmount AS Paid,o.RefundedAmount AS Refunded,i.Quantity,d.DownloadCount,
                    (SELECT count(*)::int FROM dbo.InventoryReservation r WHERE r.ShopOrderId=o.Id) AS StockHolds,
                    (SELECT count(*)::int FROM dbo.ShopRefund r WHERE r.ShopOrderId=o.Id) AS RefundRecords
                FROM dbo.ShopOrder o JOIN dbo.DownloadOrder d ON d.OrderId=o.Id JOIN dbo.ShopOrderItem i ON i.ShopOrderId=o.Id
                WHERE o.ShopOrderKey=@orderKey
                """, new { orderKey });
            Assert.AreEqual(new DownloadScenarioLedger(amount, amount, 1, 1, 0, 1), records);
            TestContext.WriteLine($"COMMERCE_INPUT\t{scenario}\t{input.downloadDays}\t{input.downloadLimit}\t{amount:F2}\t{digest}");
            TestContext.WriteLine($"DOWNLOAD\t{scenario}\t{orderKey}\t{versionId}\t{accessId}\t{dispute.GetProperty("id").GetGuid()}\t{refundKey}\t{amount:F2}\t{records.Refunded:F2}\tclosed");

            byte[] BuildFile(string version)
            {
                if (category == "template") return Encoding.UTF8.GetBytes($"Item,Amount,Version\nPaper,12.50,{version}\n");
                if (category == "learning") return Encoding.UTF8.GetBytes($"烘焙讲义 {version}\n课前称量材料，课后记录成品。\n");
                using var stream = new MemoryStream();
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                using (var writer = new StreamWriter(archive.CreateEntry(category == "software" ? "Convert-Record.ps1" : "icon.svg").Open()))
                    writer.Write(category == "software"
                        ? $"# version {version}\nparam([string]$Path)\nImport-Csv -LiteralPath $Path | ConvertTo-Json\n"
                        : $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\"><title>{version}</title><circle cx=\"8\" cy=\"8\" r=\"6\"/></svg>");
                return stream.ToArray();
            }

            async Task<JsonElement> ReadAsync(HttpMethod method, string path, Guid actor, object? value = null)
            {
                using var response = await SendAsync(api, method, path, actor, value);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
                return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            }

            async Task ExpectAsync(HttpMethod method, string path, Guid actor, HttpStatusCode status, object? value = null)
            {
                using var response = await SendAsync(api, method, path, actor, value);
                Assert.AreEqual(status, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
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
                Assert.IsTrue(DateTime.UtcNow < until, "Timed out waiting for a channel callback.");
                await Task.Delay(100, Ct);
            }
        }
    });

    private sealed record DownloadScenarioLedger(decimal Paid, decimal Refunded, decimal Quantity, int DownloadCount,
        int StockHolds, int RefundRecords);
    private sealed record PhysicalOrderKeys(long OrderId, long LineId, long WarehouseId);
}
