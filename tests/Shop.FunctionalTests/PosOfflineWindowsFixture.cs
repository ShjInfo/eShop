using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    // Opt-in operator fixture. Ordinary test runs never expose a listener or wait for UI input.
    [TestMethod]
    public async Task WindowsPosOfflineAcceptance()
    {
        var root = Environment.GetEnvironmentVariable("ESHOP_POS_OFFLINE_ACCEPTANCE");
        if (string.IsNullOrWhiteSpace(root)) Assert.Inconclusive("Opt in with ESHOP_POS_OFFLINE_ACCEPTANCE.");
        root = Path.GetFullPath(root!);
        Directory.CreateDirectory(root);
        await WithShopsAsync(async fixture =>
        {
            await using (var platform = new NpgsqlConnection(fixture.Platform))
                foreach (var schema in new[] { "CommunityCaptains.Schema.sql", "ShopBusinessHours.Schema.sql", "ShopMapPromotion.Schema.sql" })
                    await platform.ExecuteAsync(ReadResource("PlatformAdmin.API", "PlatformAdmin.API." + schema));
            await using var db = new NpgsqlConnection(fixture.FirstShop);
            await db.OpenAsync(Ct);
            var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
            var product = await db.ExecuteScalarAsync<long>("""
                INSERT INTO dbo.Product(Name,Price,Gtin,TrackInventory)
                VALUES('离线验收商品',12.50,'9900281120261',true) RETURNING Id
                """);
            await db.ExecuteAsync("""
                UPDATE dbo.ShopInstance SET Name='POS离线验收店';
                INSERT INTO dbo.AccountingPeriod(Year,Month)
                VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,extract(month FROM now() AT TIME ZONE 'UTC')::int)
                ON CONFLICT DO NOTHING;
                SELECT dbo.inventory_post(@product,@warehouse,5,3,'Initial',gen_random_uuid(),NULL,'offline-acceptance',NULL,NULL);
                """, new { product, warehouse });
            await using var backend = await OpenHostedAsync(fixture, loopback: true);
            using var http = new HttpClient { BaseAddress = new Uri(backend.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
            const string pos = "/api/hosted-shops/1/api/shop/pos";
            var terminalKey = Guid.NewGuid();
            var terminal = await BackendPost("/terminals", new { terminalKey, name = "离线验收终端", warehouseId = warehouse, taxRate = 0 }, "fixture-terminal");
            var terminalId = terminal.GetProperty("id").GetInt64();
            var shift = await BackendPost("/shifts", new { shiftKey = Guid.NewGuid(), terminalId, openingCash = 0 }, "fixture-shift");
            var attempts = new List<object>();
            string? lastBody = null, lastKey = null;
            var dropped = false;
            var token = "offline-fixture-" + Guid.NewGuid().ToString("N");
            using var requestLog = new SemaphoreSlim(1, 1);
            var gatewayBuilder = WebApplication.CreateSlimBuilder();
            gatewayBuilder.WebHost.UseUrls("http://127.0.0.1:0");
            gatewayBuilder.Logging.ClearProviders();
            gatewayBuilder.Logging.AddSimpleConsole();
            await using var gateway = gatewayBuilder.Build();
            gateway.Run(async context =>
            {
                if (context.Request.Headers.Authorization != "Bearer " + token) { context.Response.StatusCode = 401; return; }
                var path = context.Request.Path.Value!;
                await requestLog.WaitAsync(Ct);
                try { await File.AppendAllTextAsync(Path.Combine(root, "requests.log"), $"{DateTimeOffset.UtcNow:O} {context.Request.Method} {path}\n", Ct); }
                finally { requestLog.Release(); }
                if (path.EndsWith("/api/shops/directory", StringComparison.Ordinal))
                {
                    await context.Response.WriteAsJsonAsync(new[] { new { id = 1, name = "POS离线验收店", canManage = true, isStaff = true } });
                    return;
                }
                if (path.EndsWith("/api/pos-orders/1/checkouts", StringComparison.Ordinal))
                { await context.Response.WriteAsJsonAsync(Array.Empty<object>()); return; }
                if (!path.StartsWith("/platform-admin-api/api/hosted-shops/1/api/shop/", StringComparison.Ordinal))
                { context.Response.StatusCode = 404; return; }
                var body = await new StreamReader(context.Request.Body).ReadToEndAsync(Ct);
                using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), path + context.Request.QueryString);
                request.Headers.Add("X-Test-Person", Owner.ToString());
                request.Headers.Authorization = new("Bearer", "active");
                if (context.Request.Headers.TryGetValue("Idempotency-Key", out var key)) request.Headers.Add("Idempotency-Key", key.ToString());
                if (body.Length > 0) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await http.SendAsync(request, Ct);
                var result = await response.Content.ReadAsStringAsync(Ct);
                if (context.Request.Method == "POST" && path.EndsWith("/pos/sales", StringComparison.Ordinal))
                {
                    lastBody = body; lastKey = key.ToString();
                    attempts.Add(new { key = lastKey, status = (int)response.StatusCode, body = result, dropped = !dropped && response.IsSuccessStatusCode });
                    await File.WriteAllTextAsync(Path.Combine(root, "attempts.json"), JsonSerializer.Serialize(attempts), Ct);
                    if (!dropped && response.IsSuccessStatusCode)
                    { dropped = true; context.Abort(); return; } // Backend committed; the actual TCP response is lost.
                }
                context.Response.StatusCode = (int)response.StatusCode;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(result, Ct);
            });
            await gateway.StartAsync(Ct);
            using var gate = new OfflineTcpGate(new Uri(gateway.Urls.Single()));
            gate.Start();
            var controlBuilder = WebApplication.CreateSlimBuilder();
            controlBuilder.WebHost.UseUrls("http://127.0.0.1:0");
            controlBuilder.Logging.ClearProviders();
            await using var control = controlBuilder.Build();
            control.MapGet("/status", Status);
            control.MapPost("/offline", async () =>
            {
                gate.Stop();
                using var probe = new TcpClient();
                var refused = false;
                try { await probe.ConnectAsync(IPAddress.Loopback, new Uri(gate.Url).Port, Ct); }
                catch (SocketException) { refused = true; }
                Assert.IsTrue(refused, "Gate must refuse a real TCP connection.");
                await File.WriteAllTextAsync(Path.Combine(root, "offline.json"), JsonSerializer.Serialize(await Status()), Ct);
                return new { disconnected = refused, gate.Url };
            });
            control.MapPost("/online", async () =>
            {
                var offline = await Status();
                await File.WriteAllTextAsync(Path.Combine(root, "before-reconnect.json"), JsonSerializer.Serialize(offline), Ct);
                Assert.AreEqual(0, offline.Orders, "No backend sale is allowed during the disconnected stage.");
                Assert.AreEqual(5m, offline.Stock);
                gate.Start();
                return new { connected = true, gate.Url };
            });
            control.MapPost("/replay", async () =>
            {
                if (lastBody is null || string.IsNullOrEmpty(lastKey)) return Results.BadRequest();
                var ids = new List<long>();
                for (var repeat = 0; repeat < 3; repeat++)
                {
                    using var response = await SendAsync(http, HttpMethod.Post, pos + "/sales", Owner,
                        JsonSerializer.Deserialize<JsonElement>(lastBody), lastKey);
                    Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
                    ids.Add((await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("orderId").GetInt64());
                }
                Assert.HasCount(1, ids.Distinct());
                await File.WriteAllTextAsync(Path.Combine(root, "replay.json"), JsonSerializer.Serialize(ids), Ct);
                return Results.Json(new { ids });
            });
            control.MapPost("/finish", () => { File.WriteAllText(Path.Combine(root, "done"), "done"); return Results.Ok(); });
            await control.StartAsync(Ct);
            await File.WriteAllTextAsync(Path.Combine(root, "fixture.json"), JsonSerializer.Serialize(new
            { Gateway = gate.Url, Control = control.Urls.Single(), Token = token, Cashier = Owner, terminalId, terminalKey,
                ShiftId = shift.GetProperty("id").GetInt64(), ProductId = product, DatabasePrefix = fixture.Prefix }), Ct);
            while (!File.Exists(Path.Combine(root, "done"))) await Task.Delay(300, Ct);
            var final = await Status();
            await File.WriteAllTextAsync(Path.Combine(root, "final.json"), JsonSerializer.Serialize(final), Ct);
            Assert.AreEqual(1, final.Orders);
            Assert.AreEqual(1, final.Payments);
            Assert.AreEqual(1, final.FundTransactions);
            Assert.AreEqual(1, final.Vouchers);
            Assert.AreEqual(4m, final.Stock);
            Assert.AreEqual(12.50m, final.Amount);
            Assert.IsTrue(dropped);
            Assert.IsGreaterThanOrEqualTo(2, attempts.Count, "Automatic retry must follow the lost committed response.");
            Assert.IsTrue(File.Exists(Path.Combine(root, "replay.json")));

            async Task<JsonElement> BackendPost(string suffix, object input, string key)
            {
                using var response = await SendAsync(http, HttpMethod.Post, pos + suffix, Owner, input, key);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
                return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            }
            async Task<OfflineEvidence> Status()
            {
                // Fresh connections allow operator status queries while a submission is in flight.
                await using var statusDb = new NpgsqlConnection(fixture.FirstShop);
                return new OfflineEvidence(
                    await statusDb.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder WHERE Channel='InStore'"),
                    await statusDb.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosPayment"),
                    await statusDb.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction WHERE SourceType='PosSale'"),
                    await statusDb.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher WHERE SourceType='SalesDelivery' AND TotalDebit=TotalCredit"),
                    await statusDb.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product AND WarehouseId=@warehouse", new { product, warehouse }),
                    await statusDb.ExecuteScalarAsync<decimal>("SELECT coalesce(sum(Amount),0) FROM dbo.PosPayment"));
            }
        });
    }

    private sealed record OfflineEvidence(int Orders, int Payments, int FundTransactions, int Vouchers, decimal Stock, decimal Amount);

    private sealed class OfflineTcpGate(Uri upstream) : IDisposable
    {
        private readonly ConcurrentDictionary<TcpClient, TcpClient> _clients = new();
        private TcpListener? _listener;
        private CancellationTokenSource? _lifetime;
        private int _port;
        internal string Url => $"http://127.0.0.1:{_port}";
        internal void Start()
        {
            if (_listener is not null) return;
            _lifetime = new();
            _listener = new(IPAddress.Loopback, _port);
            _listener.Start();
            _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Accept(_listener, _lifetime.Token);
        }
        internal void Stop()
        {
            _lifetime?.Cancel();
            _listener?.Stop();
            _listener = null;
            foreach (var pair in _clients) { pair.Key.Dispose(); pair.Value.Dispose(); }
            _lifetime?.Dispose(); _lifetime = null;
        }
        private async Task Accept(TcpListener listener, CancellationToken ct)
        {
            try { while (!ct.IsCancellationRequested) _ = Forward(await listener.AcceptTcpClientAsync(ct), ct); }
            catch (Exception error) when (ct.IsCancellationRequested && error is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }
        private async Task Forward(TcpClient incoming, CancellationToken ct)
        {
            using var outgoing = new TcpClient();
            using (incoming)
            {
                _clients[incoming] = outgoing;
                try
                {
                    await outgoing.ConnectAsync(upstream.Host, upstream.Port, ct);
                    await Task.WhenAny(incoming.GetStream().CopyToAsync(outgoing.GetStream(), ct), outgoing.GetStream().CopyToAsync(incoming.GetStream(), ct));
                }
                catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                finally { _clients.TryRemove(incoming, out _); }
            }
        }
        public void Dispose() => Stop();
    }
}
