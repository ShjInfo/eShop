using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task MockPayDeliversToHostedStockAndRefundEndpoints() => WithShopsAsync(async fixture =>
    {
        var executable = Environment.GetEnvironmentVariable("ESHOP_TEST_MOCKPAY_DLL");
        if (string.IsNullOrWhiteSpace(executable))
            Assert.Inconclusive("Set ESHOP_TEST_MOCKPAY_DLL to the development gateway build.");
        await using var host = await OpenHostedAsync(fixture);
        using var shop = host.GetTestClient();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        var (product, _) = await SeedRealTimeProductAsync(db, 20);
        var shopKey = await db.ExecuteScalarAsync<Guid>("SELECT ShopInstanceKey FROM dbo.ShopInstance");
        var secret = Guid.NewGuid().ToString("N");
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        configuration["StockPayments:ShopSecret"] = secret;
        configuration["RefundCallbacks:ShopSecret"] = secret;
        var attempts = new System.Collections.Concurrent.ConcurrentQueue<(string EventId, string Nonce, int Status, bool Signed)>();
        const string prefix = "/api/hosted-shops/1";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var bridge = builder.Build();
        bridge.MapPost(prefix + "/api/shop/{kind}/callback", async (HttpContext context) =>
        {
            using var data = new MemoryStream();
            await context.Request.Body.CopyToAsync(data, context.RequestAborted);
            var bytes = data.ToArray();
            var timestamp = context.Request.Headers["X-MockPay-Timestamp"].ToString();
            var nonce = context.Request.Headers["X-MockPay-Nonce"].ToString();
            var eventId = context.Request.Headers["X-MockPay-Event-Id"].ToString();
            byte[] envelope = [.. Encoding.UTF8.GetBytes(timestamp + nonce), .. bytes];
            var signed = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), envelope);
            var hasValidEnvelope = Guid.TryParse(eventId, out _) && nonce.Length == 32 &&
                Convert.ToHexString(signed) == context.Request.Headers["X-MockPay-Signature"].ToString();
            using var forwarded = new HttpRequestMessage(HttpMethod.Post, context.Request.Path.Value)
            { Content = new ByteArrayContent(bytes) };
            foreach (var header in context.Request.Headers.Where(h => h.Key.StartsWith("X-", StringComparison.OrdinalIgnoreCase)))
                forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            using var response = await shop.SendAsync(forwarded, context.RequestAborted);
            attempts.Enqueue((eventId, nonce, (int)response.StatusCode, hasValidEnvelope));
            context.Response.StatusCode = (int)response.StatusCode;
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        });
        await bridge.StartAsync(Ct);

        // Use a temporary OS-assigned loopback port for the gateway process.
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(executable!);
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["MockPay__BaseUrl"] = $"http://127.0.0.1:{port}";
        start.Environment["MockPay__CallbackOrigin"] = bridge.Urls.Single();
        start.Environment["MockPay__Secret"] = secret;
        start.Environment["MockPay__RetryCount"] = "1";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        using var gateway = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { BaseAddress = new Uri(start.Environment["MockPay__BaseUrl"]!) };
        var customer = Guid.NewGuid();
        try
        {
            await Wait(async () =>
            {
                Assert.IsFalse(process.HasExited, process.HasExited ? await stderr : "");
                try { using var response = await gateway.GetAsync("/admin", Ct); return response.IsSuccessStatusCode; }
                catch (HttpRequestException) { return false; }
            });

            var order = await Checkout();
            var payment = await Pay(order);
            await Action($"/pay/{payment}/confirm", new() { ["outcome"] = "success", ["copies"] = "2" });
            await Wait(async () => await Get(payment, "platformStatus") == "Applied" && attempts.Count >= 2);
            var duplicates = attempts.ToArray();
            Assert.HasCount(2, duplicates);
            Assert.IsTrue(duplicates.All(a => a.Status == 200 && a.Signed && a.EventId == duplicates[0].EventId));
            Assert.AreNotEqual(duplicates[0].Nonce, duplicates[1].Nonce);
            Assert.AreEqual(new StockBalance(19, 0, 19, 57), await StockAsync(db, product));

            await Action($"/admin/events/{duplicates[0].EventId}/replay", new() { ["stale"] = "on" });
            await Wait(() => Task.FromResult(attempts.Count(a => a.Status == 401) == 2));
            Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.OnlineStockPayment"));

            var partial = Guid.NewGuid();
            await Refund(payment, partial, 4);
            await Wait(async () => await db.ExecuteScalarAsync<decimal>("SELECT sum(RefundedAmount) FROM dbo.ShopOrder") == 4);
            await Refund(payment, partial, 4);
            Assert.AreEqual(19m, (await StockAsync(db, product)).OnHand);
            await Refund(payment, Guid.NewGuid(), 6);
            await Wait(async () => (await StockAsync(db, product)).OnHand == 20);
            Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("SELECT sum(RefundedAmount) FROM dbo.ShopOrder"));

            foreach (var (choice, expected) in new[] { ("fail", "failed"), ("cancel", "canceled"), ("timeout", "expired") })
            {
                var unpaid = await Checkout();
                var id = await Pay(unpaid);
                await Action($"/pay/{id}/confirm", new() { ["outcome"] = choice });
                Assert.AreEqual(expected, await Get(id, "status"));
                Assert.AreEqual(1m, (await StockAsync(db, product)).Reserved);
                if (choice != "timeout")
                    await StockRequest(HttpMethod.Post, prefix + $"/commerce/orders/{unpaid.RequestId}/cancel");
                else
                    await Expire(unpaid);
                Assert.AreEqual(0m, (await StockAsync(db, product)).Reserved);
                if (choice == "timeout")
                {
                    await Action($"/pay/{id}/confirm", new() { ["outcome"] = "success" });
                    await Wait(async () => await Get(id, "platformStatus") == "RefundRequired");
                    Assert.AreEqual(20m, (await StockAsync(db, product)).OnHand);
                }
            }

            foreach (var (fault, status) in new[] { ("signature", 401), ("amount", 409), ("currency", 409), ("order", 404) })
            {
                var bad = await Checkout();
                var id = await Pay(bad);
                var prior = attempts.Count(a => a.Status == status);
                await Action($"/pay/{id}/confirm", new() { ["outcome"] = "success", ["fault"] = fault });
                await Wait(() => Task.FromResult(attempts.Count(a => a.Status == status) == prior + 2));
                Assert.AreEqual(1m, (await StockAsync(db, product)).Reserved);
                await StockRequest(HttpMethod.Post, prefix + $"/commerce/orders/{bad.RequestId}/cancel");
            }

            var delayed = await Pay(await Checkout());
            await Action($"/pay/{delayed}/confirm", new() { ["outcome"] = "success", ["delay"] = "8" });
            var fast = await Pay(await Checkout());
            await Action($"/pay/{fast}/confirm", new() { ["outcome"] = "success" });
            await Wait(async () => await Get(fast, "platformStatus") == "Applied");
            Assert.IsNull(await Get(delayed, "platformStatus"));
            await Wait(async () => await Get(delayed, "platformStatus") == "Applied");
            Assert.AreEqual(18m, (await StockAsync(db, product)).OnHand);
            Assert.Contains("RefundRequired", await gateway.GetStringAsync("/admin", Ct));
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync(Ct);
            Console.WriteLine(await stdout);
            Console.WriteLine(await stderr);
            foreach (var attempt in attempts) Console.WriteLine($"Callback {attempt.EventId}: HTTP {attempt.Status}");
        }

        async Task<StockCheckout> Checkout()
        {
            var path = prefix + "/commerce/cart";
            var cart = (await StockRequest(HttpMethod.Get, path)).Deserialize<StockCart>(eShop.Shop.API.ShopRefundSignature.Json)!;
            var changed = (await StockRequest(HttpMethod.Put, path,
                new { productId = (int)product, quantity = 1, expectedRevision = cart.Revision }))
                .Deserialize<StockCart>(eShop.Shop.API.ShopRefundSignature.Json)!;
            return (await StockRequest(HttpMethod.Post, prefix + "/commerce/checkout",
                new { requestId = Guid.NewGuid(), revision = changed.Revision, expectedTotal = 10,
                    shipping = new { recipient = "F12a fixture", phone = "13000000000", address = "fixture" } }))
                .Deserialize<StockCheckout>(eShop.Shop.API.ShopRefundSignature.Json)!;
        }

        async Task<JsonElement> StockRequest(HttpMethod method, string path, object? input = null)
        {
            using var response = await SendAsync(shop, method, path, customer, input);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }

        async Task<Guid> Pay(StockCheckout order)
        {
            using var response = await gateway.PostAsJsonAsync("/api/payments",
                new { shopId = 1, shopKey, orderKey = order.RequestId, amount = order.Total, currencyCode = order.CurrencyCode }, Ct);
            Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            var data = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            var id = data.GetProperty("paymentId").GetGuid();
            Assert.AreEqual(new Uri(gateway.BaseAddress!, $"/pay/{id}").AbsoluteUri, data.GetProperty("payUrl").GetString());
            return id;
        }

        async Task<string?> Get(Guid id, string field)
        {
            var data = await gateway.GetFromJsonAsync<JsonElement>($"/api/payments/{id}", Ct);
            return data.GetProperty(field).GetString();
        }

        async Task Refund(Guid id, Guid refundId, decimal amount)
        {
            using var response = await gateway.PostAsJsonAsync($"/api/payments/{id}/refunds", new { refundId, amount }, Ct);
            Assert.IsTrue(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        async Task Action(string path, Dictionary<string, string> values)
        {
            var index = path.LastIndexOf('/');
            var formPage = path.StartsWith("/admin", StringComparison.Ordinal) ? "/admin" : path[..index];
            var page = await gateway.GetStringAsync(formPage, Ct);
            var token = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            Assert.IsFalse(string.IsNullOrEmpty(token));
            values.TryAdd("delay", "0");
            values.TryAdd("copies", "1");
            values.Add("__RequestVerificationToken", WebUtility.HtmlDecode(token));
            using var response = await gateway.PostAsync(path, new FormUrlEncodedContent(values), Ct);
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        async Task Expire(StockCheckout order)
        {
            await db.ExecuteAsync("UPDATE dbo.ShopOrder SET StockPaymentDeadline=now()-interval '1 second' WHERE ShopOrderKey=@RequestId", order);
            await eShop.Shop.API.ShopOnlineStock.ExpireOrdersAsync(db, 10, Ct);
        }

        async Task Wait(Func<Task<bool>> predicate)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!await predicate())
            {
                Assert.IsTrue(DateTime.UtcNow < deadline, "Timed out waiting for mock payment event.");
                await Task.Delay(100, Ct);
            }
        }
    });
}
