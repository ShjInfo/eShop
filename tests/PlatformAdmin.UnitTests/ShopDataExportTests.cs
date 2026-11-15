using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualBasic.FileIO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public Task ShopDataExportIsIsolatedAuditedAndSingleUse() => WithCommerceAsync(async (_, shop, shopId, config) =>
    {
        await WithCommerceAsync(async (_, otherShop, otherShopId, _) =>
        {
            const string seed = """
                WITH c AS (
                    INSERT INTO dbo.Customer(GlobalPersonId) VALUES(gen_random_uuid()) RETURNING id,globalpersonid
                ), orders AS (
                    INSERT INTO dbo.ShopOrder(CustomerId,GlobalPersonId,OrderNumber,PlatformOrderGroupKey,
                      PlatformShopOrderKey,CurrencyCode,Subtotal,DiscountAmount,PayableAmount,ConfirmedPaidAmount,CreatedOnUtc,
                      ShippingAddressJson)
                    SELECT c.id,c.globalpersonid,@prefix || n,gen_random_uuid(),gen_random_uuid(),'CNY',25,2,23,23,
                      TIMESTAMPTZ '2026-11-03 01:02:03+00',
                      jsonb_build_object('Recipient',@recipient,'Phone','13900000000','Address','测试街 1','Password','never-export-this')::text
                    FROM c CROSS JOIN generate_series(1,@count) AS n RETURNING id
                )
                INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal)
                SELECT id,gen_random_uuid(),'测试商品',25,1,25 FROM orders
                """;
            await shop.ExecuteAsync(seed, new { prefix = "D4-", recipient = "本店测试顾客", count = 10_000 });
            await otherShop.ExecuteAsync(seed, new { prefix = "OTHER-", recipient = "外店数据", count = 1 });
            var owner = (await Repository.GetShopOwnershipAsync(shopId, CancellationToken.None)).OwnerPersonGuid!.Value;
            var otherOwner = (await Repository.GetShopOwnershipAsync(otherShopId, CancellationToken.None)).OwnerPersonGuid!.Value;
            var root = Path.Combine(Path.GetTempPath(), "eshop-d4-" + Guid.NewGuid().ToString("N"));
            var settings = config.AsEnumerable().Concat(new Dictionary<string, string?>
            {
                ["ShopProvisioning:StorageRoot"] = root,
                ["DataExports:TokenKey"] = Guid.NewGuid().ToString("N")
            });
            await using var gate = new NpgsqlConnection(ConnectionString);
            await gate.OpenAsync();
            await gate.ExecuteAsync("SELECT pg_advisory_lock(751042)");
            await using var app = await TestAppAsync(selfHostingSettings: settings, dataExports: true);
            using var client = ExportClient(app.GetTestClient(), owner);
            using var foreign = ExportClient(app.GetTestClient(), otherOwner);
            using var admin = ExportClient(app.GetTestClient(), owner, "shop-platform-admin");
            using var guest = ExportClient(app.GetTestClient(), owner, "guest");
            using var anonymous = app.GetTestClient();
            var path = $"/api/shops/{shopId}/exports";
            var request = new { type = "orders", format = "csv", from = "2026-11-01", to = "2026-11-30" };

            Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await guest.GetAsync(path)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await admin.GetAsync(path)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await foreign.PostAsJsonAsync(path, request)).StatusCode);

            var stopwatch = Stopwatch.StartNew();
            var submissions = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => client.PostAsJsonAsync(path, request)));
            Assert.HasCount(1, submissions.Where(result => result.StatusCode == HttpStatusCode.Accepted).ToArray());
            Assert.HasCount(4, submissions.Where(result => result.StatusCode == HttpStatusCode.Conflict).ToArray());
            var id = (await ReadExportJson(submissions.Single(result => result.IsSuccessStatusCode))).GetProperty("taskId").GetGuid();
            var orderTask = path + "/" + id;
            Assert.AreEqual("queued", (await ReadExportJson(await client.GetAsync(orderTask))).GetProperty("status").GetString());
            Assert.IsFalse(Directory.Exists(root)); // No file was made during the POST.
            TestContext.WriteLine($"POST x5: one 202, four 409, queued in {stopwatch.ElapsedMilliseconds} ms.");

            await using (var lockOrder = await shop.BeginTransactionAsync())
            {
                await shop.ExecuteAsync("LOCK TABLE dbo.ShopOrder IN ACCESS EXCLUSIVE MODE", transaction: lockOrder);
                await gate.ExecuteAsync("SELECT pg_advisory_unlock(751042)");
                await WaitForExport(client, orderTask, "running");
                await lockOrder.CommitAsync();
            }
            var result = await WaitForExport(client, orderTask, "succeeded");
            Assert.AreEqual(10_000, result.GetProperty("rowCount").GetInt32());
            var ttl = result.GetProperty("expiresAt").GetDateTimeOffset() - DateTimeOffset.UtcNow;
            Assert.IsTrue(ttl >= TimeSpan.FromMinutes(1439) && ttl <= TimeSpan.FromHours(24));
            var download = result.GetProperty("downloadUrl").GetString()!;
            Assert.AreEqual(64, download.Split('/').Last().Length);
            var csvPath = Path.Combine(root, shopId.ToString(), "private-exports", id.ToString("N") + ".csv");
            Assert.HasCount(1, Directory.GetFiles(Path.GetDirectoryName(csvPath)!));
            Assert.AreEqual(32, await gate.ExecuteScalarAsync<int>(
                "SELECT octet_length(token_hash) FROM dbo.shop_data_export WHERE id=@id", new { id }));
            Assert.AreEqual(HttpStatusCode.Forbidden, (await foreign.GetAsync(orderTask)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await foreign.GetAsync(download)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await admin.GetAsync(download)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(download)).StatusCode);

            var concurrentDownloads = await Task.WhenAll(client.GetAsync(download), client.GetAsync(download));
            Assert.HasCount(1, concurrentDownloads.Where(x => x.StatusCode == HttpStatusCode.OK).ToArray());
            Assert.HasCount(1, concurrentDownloads.Where(x => x.StatusCode == HttpStatusCode.Gone).ToArray());
            var bytes = await concurrentDownloads.Single(x => x.IsSuccessStatusCode).Content.ReadAsByteArrayAsync();
            var orders = ParseExportCsv(bytes);
            Assert.HasCount(10_001, orders);
            Assert.IsTrue(orders.Skip(1).All(row => row[0].StartsWith("D4-", StringComparison.Ordinal)));
            Assert.AreEqual("测试商品", orders[1][6].Trim('[', ']', '"'));
            Assert.IsFalse(Encoding.UTF8.GetString(bytes).Contains("never-export-this", StringComparison.Ordinal));
            var expectedAmount = await shop.ExecuteScalarAsync<decimal>("SELECT sum(PayableAmount) FROM dbo.ShopOrder");
            Assert.AreEqual(expectedAmount, orders.Skip(1).Sum(row => decimal.Parse(row[9], CultureInfo.InvariantCulture)));
            Assert.AreEqual(expectedAmount, orders.Skip(1).Sum(row => decimal.Parse(row[11], CultureInfo.InvariantCulture)));
            TestContext.WriteLine($"Orders {orders.Count - 1}, payable/paid={expectedAmount}, UTF-8 BOM, cross-shop/admin 403, anonymous 401, one-time GET 200/410.");
            TestContext.WriteLine($"Sample fixture: {orders[1][0]}, {orders[1][1]}, {orders[1][6]}, payable {orders[1][9]}, discount {orders[1][10]}, paid {orders[1][11]}.");
            TestContext.WriteLine($"Download lifetime at first poll: {ttl.TotalMinutes:F2} minutes.");

            var customerId = await EnqueueExport(client, path, "customers");
            var customerResult = await WaitForExport(client, path + "/" + customerId, "succeeded");
            Assert.AreEqual(await shop.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.Customer"),
                customerResult.GetProperty("rowCount").GetInt32());
            var customerLink = customerResult.GetProperty("downloadUrl").GetString()!;
            var customers = ParseExportCsv(await client.GetByteArrayAsync(customerLink));
            Assert.HasCount(2, customers);
            Assert.AreEqual("本店测试顾客", customers[1][1]);
            Assert.AreEqual("13900000000", customers[1][2]);
            Assert.AreEqual("10000", customers[1][5]);
            TestContext.WriteLine($"Customers {customers.Count - 1}, joined order count {customers[1][5]}, total {customers[1][6]}.");

            var expiringId = await EnqueueExport(client, path, "orders");
            var expiring = await WaitForExport(client, path + "/" + expiringId, "succeeded");
            var expiryLink = expiring.GetProperty("downloadUrl").GetString()!;
            Assert.AreEqual(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync(path, request)).StatusCode);
            await gate.ExecuteAsync("""
                UPDATE dbo.shop_data_export SET expires_at=now()-interval '1 second' WHERE id=ANY(@ids)
                """, new { ids = new[] { id, customerId, expiringId } });
            Assert.AreEqual(HttpStatusCode.Gone, (await client.GetAsync(expiryLink)).StatusCode);
            await WaitForExport(client, orderTask, "expired");
            // Detail can report effective expiry before the sweep, so also wait until the audit transaction commits.
            var audit = Array.Empty<string>();
            for (var attempt = 0; attempt < 40 && audit.Length < 3; attempt++)
            {
                audit = (await gate.QueryAsync<string>(
                    "SELECT event FROM dbo.shop_data_export_audit WHERE task_id=@id ORDER BY id", new { id })).ToArray();
                if (audit.Length != 3) await Task.Delay(250);
            }
            CollectionAssert.AreEqual(new[] { "export-created", "export-downloaded", "export-expired" }, audit);
            Assert.IsFalse(File.Exists(csvPath));
            Assert.IsFalse(File.Exists(Path.Combine(Path.GetDirectoryName(csvPath)!, expiringId.ToString("N") + ".csv")));
            TestContext.WriteLine("Shanghai daily cap 429, expired unused token 410, file removed, three audit events.");
        });
    });

    private static HttpClient ExportClient(HttpClient client, Guid actor, string role = "shop-owner")
    {
        client.DefaultRequestHeaders.Add("X-Test-User", role);
        client.DefaultRequestHeaders.Add("X-Test-Person", actor.ToString());
        client.DefaultRequestHeaders.Authorization = new("Bearer", "customer-token");
        return client;
    }

    private static async Task<JsonElement> ReadExportJson(HttpResponseMessage response)
    {
        using (response)
        {
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.Clone();
        }
    }

    private static async Task<Guid> EnqueueExport(HttpClient client, string path, string type) =>
        (await ReadExportJson(await client.PostAsJsonAsync(path, new { type, format = "csv" }))).GetProperty("taskId").GetGuid();

    private static async Task<JsonElement> WaitForExport(HttpClient client, string path, string expected)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var task = await ReadExportJson(await client.GetAsync(path));
            var state = task.GetProperty("status").GetString();
            if (state == expected) return task;
            if (state == "failed") Assert.Fail(task.GetProperty("error").GetString());
            await Task.Delay(150);
        }
        Assert.Fail("Export did not reach " + expected);
        return default;
    }

    private static List<string[]> ParseExportCsv(byte[] bytes)
    {
        CollectionAssert.AreEqual(new byte[] { 0xef, 0xbb, 0xbf }, bytes[..3]);
        using var stream = new MemoryStream(bytes);
        using var reader = new TextFieldParser(stream, Encoding.UTF8);
        reader.SetDelimiters(",");
        var rows = new List<string[]>();
        while (!reader.EndOfData) rows.Add(reader.ReadFields()!);
        return rows;
    }
}
