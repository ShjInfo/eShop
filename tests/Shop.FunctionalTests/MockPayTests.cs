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
using Microsoft.Extensions.Hosting;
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
        host.Services.GetRequiredService<IHostEnvironment>().EnvironmentName = Environments.Development;
        using var shop = host.GetTestClient();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        var (product, _) = await SeedRealTimeProductAsync(db, 20);
        var secret = Guid.NewGuid().ToString("N");
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        configuration["StockPayments:ShopSecret"] = secret;
        configuration["RefundCallbacks:ShopSecret"] = secret;
        configuration["RefundCallbacks:RequireEventEnvelope"] = "true";
        var attempts = new System.Collections.Concurrent.ConcurrentQueue<(string EventId, string Nonce, int Status, bool Signed)>();
        var raw = new System.Collections.Concurrent.ConcurrentQueue<(string Path, byte[] Body, Dictionary<string,string[]> Headers)>();
        var retryOrder = Guid.NewGuid();
        var transientFailures = 0;
        var retryTimes = new System.Collections.Concurrent.ConcurrentQueue<DateTimeOffset>();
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
            using var payload = JsonDocument.Parse(bytes);
            if (payload.RootElement.TryGetProperty("orderKey", out var orderKey) && orderKey.GetGuid() == retryOrder)
            {
                retryTimes.Enqueue(DateTimeOffset.UtcNow);
                if (Interlocked.Increment(ref transientFailures) <= 3)
                {
                    context.Response.StatusCode = 503;
                    return;
                }
            }
            using var forwarded = new HttpRequestMessage(HttpMethod.Post, context.Request.Path.Value)
            { Content = new ByteArrayContent(bytes) };
            var headers = context.Request.Headers.Where(h => h.Key.StartsWith("X-", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(header=>header.Key,header=>header.Value.Select(value=>value!).ToArray(),StringComparer.OrdinalIgnoreCase);
            raw.Enqueue((context.Request.Path.Value!, bytes, headers));
            foreach (var header in headers) forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value);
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
        start.Environment["MockPay__RetryCount"] = "3";
        configuration["Payments:Gateway:BaseUrl"] = start.Environment["MockPay__BaseUrl"];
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
            var payment = Pay(order);
            var resumed = (await StockRequest(HttpMethod.Post, prefix + $"/commerce/payment/{order.RequestId}"))
                .Deserialize<GatewayCheckout>(eShop.Shop.API.ShopRefundSignature.Json)!;
            Assert.AreEqual(order.PayUrl, resumed.PayUrl);
            using (var foreign = await SendAsync(shop, HttpMethod.Post, prefix + $"/commerce/payment/{order.RequestId}", Guid.NewGuid()))
                Assert.AreEqual(HttpStatusCode.NotFound, foreign.StatusCode);
            await Action($"/pay/{payment}/confirm", new() { ["outcome"] = "success", ["copies"] = "2" });
            await Wait(async () => await Get(payment, "platformStatus") == "Applied" && attempts.Count >= 2);
            var duplicates = attempts.ToArray();
            Assert.HasCount(2, duplicates);
            Assert.IsTrue(duplicates.All(a => a.Status == 200 && a.Signed && a.EventId == duplicates[0].EventId));
            Assert.AreNotEqual(duplicates[0].Nonce, duplicates[1].Nonce);
            Assert.AreEqual(new StockBalance(19, 0, 19, 57), await StockAsync(db, product));

            Assert.IsTrue(raw.TryPeek(out var original));
            using (var duplicate = new HttpRequestMessage(HttpMethod.Post, original.Path) { Content = new ByteArrayContent(original.Body) })
            {
                foreach (var header in original.Headers) duplicate.Headers.TryAddWithoutValidation(header.Key, header.Value);
                using var response = await shop.SendAsync(duplicate, Ct);
                Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
                Assert.Contains("payment_nonce_replayed", await response.Content.ReadAsStringAsync(Ct));
            }
            await RejectAlteredEvent(false, "payment_event_conflict", HttpStatusCode.Conflict);
            await RejectAlteredEvent(true, "untrusted_payment", HttpStatusCode.Unauthorized);

            var retryPayment = Pay(await Checkout(retryOrder));
            await Action($"/pay/{retryPayment}/confirm", new() { ["outcome"] = "success" });
            await Action($"/admin/events/{duplicates[0].EventId}/replay", new() { ["stale"] = "on" });
            await Wait(() => Task.FromResult(attempts.Any(a => a.EventId == duplicates[0].EventId && a.Status == 401)));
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
                var id = Pay(unpaid);
                await Action($"/pay/{id}/confirm", new() { ["outcome"] = choice });
                Assert.AreEqual(expected, await Get(id, "status"));
                await Wait(async () => await Get(id, "platformStatus") == expected);
                Assert.AreEqual(4, await db.ExecuteScalarAsync<int>(
                    "SELECT OrderStatus::int FROM dbo.ShopOrder WHERE ShopOrderKey=@RequestId AND PaymentStatus=0", unpaid));
                Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("""
                    SELECT count(*) FROM dbo.InventoryReservation r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
                    WHERE o.ShopOrderKey=@RequestId AND r.Status=0
                    """, unpaid));
                if (choice == "timeout")
                {
                    await Action($"/pay/{id}/confirm", new() { ["outcome"] = "success" });
                    await Wait(async () => await Get(id, "platformStatus") == "RefundRequired");
                }
            }

            foreach (var (fault, status) in new[] { ("signature", 401), ("amount", 409), ("currency", 409), ("order", 404) })
            {
                var bad = await Checkout();
                var id = Pay(bad);
                var prior = raw.Count;
                await Action($"/pay/{id}/confirm", new() { ["outcome"] = "success", ["fault"] = fault });
                await Wait(() => Task.FromResult(raw.Skip(prior).Any(entry =>
                    JsonSerializer.Deserialize<eShop.Shop.API.OnlineStockPaymentInput>(entry.Body,
                        eShop.Shop.API.ShopRefundSignature.Json)?.PaymentKey == id &&
                    attempts.Any(a => a.Status == status && a.EventId == entry.Headers["X-Payment-Event-Id"].Single()))));
                await StockRequest(HttpMethod.Post, prefix + $"/commerce/orders/{bad.RequestId}/cancel");
            }

            var delayed = Pay(await Checkout());
            await Action($"/pay/{delayed}/confirm", new() { ["outcome"] = "success", ["delay"] = "8" });
            var fast = Pay(await Checkout());
            await Action($"/pay/{fast}/confirm", new() { ["outcome"] = "success" });
            await Wait(async () => await Get(fast, "platformStatus") == "Applied");
            Assert.IsNull(await Get(delayed, "platformStatus"));
            await Wait(async () => await Get(delayed, "platformStatus") == "Applied");
            await Wait(async () => await Get(retryPayment, "platformStatus") == "Applied", 45);
            Assert.AreEqual(17m, (await StockAsync(db, product)).OnHand);
            var measured = retryTimes.ToArray();
            Assert.HasCount(4, measured);
            foreach (var (index, expected) in new[] { (1, 1), (2, 5), (3, 30) })
            {
                var seconds = (measured[index] - measured[index - 1]).TotalSeconds;
                Console.WriteLine($"Retry {index}: {seconds:F3}s (expected {expected}s)");
                Assert.IsTrue(seconds >= expected - 0.1 && seconds <= expected + 5);
            }
            Assert.Contains("RefundRequired", await gateway.GetStringAsync("/admin", Ct));

            async Task RejectAlteredEvent(bool changeHeader, string problem, HttpStatusCode expected)
            {
                var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
                var nonce = Guid.NewGuid().ToString("N");
                var changed = JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonObject>(original.Body)!;
                changed["amount"] = 500;
                var body = changeHeader ? original.Body : JsonSerializer.SerializeToUtf8Bytes(changed);
                var eventId = changeHeader ? Guid.NewGuid().ToString() : original.Headers["X-Payment-Event-Id"].Single();
                using var altered = new HttpRequestMessage(HttpMethod.Post, original.Path) { Content = new ByteArrayContent(body) };
                altered.Headers.Add("X-Stock-Payment-Timestamp", timestamp);
                altered.Headers.Add("X-Stock-Payment-Signature", Convert.ToHexString(
                    eShop.Shop.API.OnlineStockPaymentSignature.Sign(secret, timestamp, original.Path, body)));
                altered.Headers.Add("X-Payment-Timestamp", timestamp);
                altered.Headers.Add("X-Payment-Nonce", nonce);
                altered.Headers.Add("X-Payment-Event-Id", eventId);
                altered.Headers.Add("X-Payment-Signature", Convert.ToHexString(
                    eShop.Shop.API.PaymentWebhookSignature.Sign(secret, timestamp, nonce, body)));
                using var response = await shop.SendAsync(altered, Ct);
                Assert.AreEqual(expected, response.StatusCode);
                Assert.Contains(problem, await response.Content.ReadAsStringAsync(Ct));
            }
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync(Ct);
            Console.WriteLine(await stdout);
            Console.WriteLine(await stderr);
            foreach (var attempt in attempts) Console.WriteLine($"Callback {attempt.EventId}: HTTP {attempt.Status}");
        }

        async Task<GatewayCheckout> Checkout(Guid? requestId = null)
        {
            var path = prefix + "/commerce/cart";
            var cart = (await StockRequest(HttpMethod.Get, path)).Deserialize<StockCart>(eShop.Shop.API.ShopRefundSignature.Json)!;
            var changed = (await StockRequest(HttpMethod.Put, path,
                new { productId = (int)product, quantity = 1, expectedRevision = cart.Revision }))
                .Deserialize<StockCart>(eShop.Shop.API.ShopRefundSignature.Json)!;
            return (await StockRequest(HttpMethod.Post, prefix + "/commerce/checkout",
                new { requestId = requestId ?? Guid.NewGuid(), revision = changed.Revision, expectedTotal = 10,
                    shipping = new { recipient = "F12a fixture", phone = "13000000000", address = "fixture" } }))
                .Deserialize<GatewayCheckout>(eShop.Shop.API.ShopRefundSignature.Json)!;
        }

        async Task<JsonElement> StockRequest(HttpMethod method, string path, object? input = null)
        {
            using var response = await SendAsync(shop, method, path, customer, input);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }

        Guid Pay(GatewayCheckout order)
        {
            Assert.IsTrue(order.CanResumePayment);
            Assert.IsNotNull(order.PayUrl);
            var url = new Uri(order.PayUrl);
            Assert.AreEqual(gateway.BaseAddress!.Authority, url.Authority);
            Assert.StartsWith("/pay/", url.AbsolutePath);
            var id = Guid.Parse(url.Segments[^1]);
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

        async Task Wait(Func<Task<bool>> predicate, int seconds = 15)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (!await predicate())
            {
                Assert.IsTrue(DateTime.UtcNow < deadline, "Timed out waiting for mock payment event.");
                await Task.Delay(100, Ct);
            }
        }
    });

    private sealed record GatewayCheckout(Guid RequestId, string? PayUrl, bool CanResumePayment);
}
