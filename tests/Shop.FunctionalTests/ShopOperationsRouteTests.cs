using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dapper;
using eShop.ServiceDefaults;
using eShop.Shop.API;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

[TestClass]
public sealed partial class ShopOperationsRouteTests
{
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid OtherOwner = Guid.NewGuid();
    private static readonly Guid Viewer = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid UnverifiedAdmin = Guid.NewGuid();
    private static readonly string[] Routes =
    [
        "GET /api/shop/inventory/warehouses", "GET /api/shop/inventory/balances", "GET /api/shop/inventory/ledger",
        "GET /api/shop/inventory/reservations", "POST /api/shop/inventory/adjustments",
        "POST /api/shop/inventory/reservations/expire",
        "GET /api/shop/inventory/opening/orders", "POST /api/shop/inventory/opening/orders/{id:long}/review",
        "POST /api/shop/inventory/opening", "GET /api/shop/inventory/opening/export",
        "GET /api/shop/inventory/reconciliation", "GET /api/shop/orders", "GET /api/shop/orders/{id:long}",
        "POST /api/shop/orders/{id:long}/deliveries", "POST /api/shop/orders/{id:long}/returns",
        "POST /api/shop/orders/{id:long}/complete", "GET /api/shop/returns", "GET /api/shop/capabilities",
        "POST /api/shop/maintenance",
        "GET /api/shop/pos/terminals", "POST /api/shop/pos/terminals", "POST /api/shop/pos/shifts",
        "POST /api/shop/pos/shifts/{id:long}/close", "POST /api/shop/pos/sales",
        "POST /api/shop/pos/sales/{id:long}/returns", "GET /api/shop/pos/sales/{id:long}/receipt",
        "GET /api/shop/accounting/accounts", "GET /api/shop/accounting/accounts/tree",
        "GET /api/shop/accounting/periods", "GET /api/shop/accounting/periods/{year:int}/{month:int}",
        "GET /api/shop/accounting/mappings", "PUT /api/shop/accounting/mappings",
        "GET /api/shop/accounting/opening-balances", "POST /api/shop/accounting/opening-balances",
        "GET /api/shop/accounting/vouchers", "POST /api/shop/accounting/vouchers", "GET /api/shop/accounting/vouchers/{key:guid}",
        "POST /api/shop/accounting/vouchers/{key:guid}/post", "POST /api/shop/accounting/vouchers/{key:guid}/reverse",
        "GET /api/shop/accounting/open-items/{kind}", "GET /api/shop/accounting/open-items/{kind}/aging",
        "GET /api/shop/accounting/open-items/{key:guid}/allocations", "POST /api/shop/accounting/open-items/{kind}/allocations",
        "GET /api/shop/accounting/ledger", "GET /api/shop/accounting/account-balances", "GET /api/shop/accounting/trial-balance",
        "GET /api/shop/accounting/income-statement", "GET /api/shop/accounting/balance-sheet", "GET /api/shop/accounting/cash-flow",
        "GET /api/shop/accounting/reports/{report}/export",
        "GET /api/shop/accounting/periods/{year:int}/{month:int}/close-check",
        "POST /api/shop/accounting/periods/{year:int}/{month:int}/close", "POST /api/shop/accounting/periods/{year:int}/{month:int}/reopen"
    ];

    [TestMethod]
    public Task MountedRoutesAndCapabilitiesMatchAcrossTheFourHosts() => WithShopsAsync(async fixture =>
    {
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await db.ExecuteAsync("INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(@year,@month) ON CONFLICT DO NOTHING",
            new { year = today.Year, month = today.Month });
        var export = FormattableString.Invariant($"/api/shop/accounting/reports/trial-balance/export?period={today:yyyy-MM}&format=csv");
        var pdfExport = export.Replace("format=csv", "format=pdf", StringComparison.Ordinal);
        await using var hosted = await OpenHostedAsync(fixture);
        using var hostedClient = hosted.GetTestClient();
        const string prefix = "/api/hosted-shops/{shopId:int}";
        var hostedRoutes = Routes.Select(route => route.Insert(route.IndexOf(' ') + 1, prefix)).ToArray();
        AssertRoutes(hosted.Services, hostedRoutes, hosted: true);
        var hostedCapability = await ReadCapabilitiesAsync(hostedClient, "/api/hosted-shops/1", Owner);
        Assert.AreEqual(new ShopCapabilitiesDto(1, ShopSchemaMigrator.LatestVersion, 0, true, true, "Owner"), hostedCapability);
        using var hostedExport = await SendAsync(hostedClient, HttpMethod.Get, "/api/hosted-shops/1" + export, Viewer);
        Assert.AreEqual(HttpStatusCode.OK, hostedExport.StatusCode);
        var expected = await hostedExport.Content.ReadAsByteArrayAsync(Ct);
        await CheckPdf(hostedClient, "/api/hosted-shops/1" + pdfExport);
        await ExpectAsync(hostedClient, HttpMethod.Get, "/api/hosted-shops/2" + pdfExport, Viewer, HttpStatusCode.Forbidden);

        foreach (var host in new[] { "Shop.API", "ShopAdmin.API", "ShopHost.Runtime" })
        {
            using var factory = OpenDirect(host, fixture.FirstShop);
            using var client = factory.CreateClient();
            AssertRoutes(factory.Services, Routes, hosted: false);
            Assert.AreEqual(hostedCapability, await ReadCapabilitiesAsync(client, "", Owner), host);
            Assert.AreEqual(hostedCapability with { Role = "Viewer" }, await ReadCapabilitiesAsync(client, "", Viewer), host);
            using var directExport = await SendAsync(client, HttpMethod.Get, export, Viewer);
            Assert.AreEqual(HttpStatusCode.OK, directExport.StatusCode, host);
            CollectionAssert.AreEqual(expected, await directExport.Content.ReadAsByteArrayAsync(Ct), host);
            await CheckPdf(client, pdfExport);
            using var denied = await SendAsync(client, HttpMethod.Post, "/api/shop/maintenance", Admin,
                new ShopMaintenanceRequest(2, "Check"), "direct-admin");
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode, host);
        }

        async Task CheckPdf(HttpClient client, string path)
        {
            using var response = await SendAsync(client, HttpMethod.Get, path, Viewer);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.AreEqual("application/pdf", response.Content.Headers.ContentType?.MediaType);
            var bytes = await response.Content.ReadAsByteArrayAsync(Ct);
            Assert.IsTrue(bytes.AsSpan().StartsWith("%PDF-"u8));
        }
    });

    [TestMethod]
    public Task HostedAuthorizationChecksShopMembershipAndVerifiedPlatformMaintenance() => WithShopsAsync(async fixture =>
    {
        await using var hosted = await OpenHostedAsync(fixture);
        using var client = hosted.GetTestClient();
        const string first = "/api/hosted-shops/1";
        const string second = "/api/hosted-shops/2";
        var inventory = first + "/api/shop/inventory";
        await ExpectAsync(client, HttpMethod.Get, first + "/api/shop/accounting/accounts", Viewer, HttpStatusCode.OK);
        await ExpectAsync(client, HttpMethod.Get, second + "/api/shop/accounting/accounts", Viewer, HttpStatusCode.Forbidden);
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        var product = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price) VALUES('Fixture',1) RETURNING Id");
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var adjustment = new ShopInventoryAdjustmentRequest(warehouse, "add-stock", null, [new(product, 2, 1)]);

        await ExpectAsync(client, HttpMethod.Get, inventory + "/warehouses", null, HttpStatusCode.Unauthorized);
        await ExpectAsync(client, HttpMethod.Get, inventory + "/warehouses", Owner, HttpStatusCode.Unauthorized, token: "revoked");
        await ExpectAsync(client, HttpMethod.Get, inventory + "/warehouses", Owner, HttpStatusCode.OK);
        await ExpectAsync(client, HttpMethod.Post, inventory + "/adjustments", Owner, HttpStatusCode.OK, adjustment);
        await ExpectAsync(client, HttpMethod.Get, inventory + "/balances", Viewer, HttpStatusCode.OK);
        await ExpectAsync(client, HttpMethod.Post, inventory + "/adjustments", Viewer, HttpStatusCode.Forbidden, adjustment);
        await ExpectAsync(client, HttpMethod.Get, first + "/api/catalog/items?includeUnpublished=true", Viewer, HttpStatusCode.Forbidden);
        await ExpectAsync(client, HttpMethod.Get, first + "/api/catalog/items", Viewer, HttpStatusCode.OK);

        await ExpectAsync(client, HttpMethod.Get, second + "/api/shop/orders", Owner, HttpStatusCode.Forbidden);
        await ExpectAsync(client, HttpMethod.Post, second + "/api/shop/inventory/adjustments", Owner, HttpStatusCode.Forbidden, adjustment);
        await ExpectAsync(client, HttpMethod.Get, inventory + "/balances", OtherOwner, HttpStatusCode.Forbidden);
        await ExpectAsync(client, HttpMethod.Get, second + "/api/shop/inventory/warehouses", OtherOwner, HttpStatusCode.OK);
        await ExpectAsync(client, HttpMethod.Get, second + "/api/shop/inventory/warehouses", Viewer, HttpStatusCode.Forbidden);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));

        var maintenance = first + "/api/shop/maintenance";
        var pause = new ShopMaintenanceRequest(2, "Platform maintenance");
        await ExpectAsync(client, HttpMethod.Post, maintenance, Viewer, HttpStatusCode.Forbidden, pause, "viewer");
        await ExpectAsync(client, HttpMethod.Post, maintenance, UnverifiedAdmin, HttpStatusCode.Forbidden, pause, "forged");
        await ExpectAsync(client, HttpMethod.Get, inventory + "/balances", Admin, HttpStatusCode.Forbidden);
        await ExpectAsync(client, HttpMethod.Post, inventory + "/adjustments", Admin, HttpStatusCode.Forbidden, adjustment);
        await ExpectAsync(client, HttpMethod.Post, maintenance, Admin, HttpStatusCode.OK, pause, "admin-pause");
        var adminView = await ReadCapabilitiesAsync(client, first, Admin);
        Assert.AreEqual("PlatformAdmin", adminView.Role);
        Assert.AreEqual(2, adminView.WriteMode);
        Assert.AreEqual(2, (await ReadCapabilitiesAsync(client, first, Owner)).WriteMode);
        Assert.AreEqual(Admin, await db.ExecuteScalarAsync<Guid>(
            "SELECT OperatorId FROM dbo.DocumentAudit WHERE EntityType='ShopMaintenance'"));

        await using var platform = new NpgsqlConnection(fixture.Platform);
        await platform.ExecuteAsync("UPDATE dbo.Shop SET IsDisabled=true WHERE Id=1");
        await ExpectAsync(client, HttpMethod.Post, maintenance, Admin, HttpStatusCode.Locked,
            new ShopMaintenanceRequest(0, "Resume"), "disabled");
        await ExpectAsync(client, HttpMethod.Get, inventory + "/warehouses", Viewer, HttpStatusCode.Locked);
    });

    [TestMethod]
    public Task ProductWritesLeaveStockReadOnlyAcrossTheFourHosts() => WithShopsAsync(async fixture =>
    {
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        foreach (var host in new[] { "Shop.API", "ShopAdmin.API", "ShopHost.Runtime" })
        {
            using var factory = OpenDirect(host, fixture.FirstShop);
            using var client = factory.CreateClient();
            await AssertProductWritesAsync(db, client, "", host);
        }

        await using var hosted = await OpenHostedAsync(fixture);
        using var hostedClient = hosted.GetTestClient();
        await AssertProductWritesAsync(db, hostedClient, "/api/hosted-shops/1", "PlatformAdmin.API");
    });

    [TestMethod]
    public Task ProductWritesPassThroughFourIndependentProcesses() => WithShopsAsync(async fixture =>
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "product-smoke" };
        var publicKey = JsonWebKeyConverter.ConvertFromRSASecurityKey(key);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var identity = builder.Build();
        string Authority() => identity.Urls.Single();
        identity.MapGet("/.well-known/openid-configuration", () => Results.Ok(new
        {
            issuer = Authority(), jwks_uri = Authority() + "/keys"
        }));
        identity.MapGet("/keys", () => Results.Ok(new
        {
            keys = new[] { new { kty = "RSA", kid = key.KeyId, use = "sig", n = publicKey.N, e = publicKey.E } }
        }));
        identity.MapPost("/connect/introspect", () => Results.Ok(new
        {
            active = true, sub = "smoke-owner", scope = "shops", role = new[] { "Registered", "ShopAdministrator" }, global_person_id = Owner
        }));
        identity.MapGet("/api/identity/account/messaging-access", () => Results.NoContent());
        await identity.StartAsync(Ct);
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Authority(), Audience = "shops",
            Subject = new ClaimsIdentity([new Claim("sub", "smoke-owner")]),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
        });

        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        foreach (var host in new[] { "Shop.API", "ShopAdmin.API", "ShopHost.Runtime", "PlatformAdmin.API" })
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var url = new Uri($"http://127.0.0.1:{port}");
            var artifact = HostPath(host);
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = Path.GetDirectoryName(artifact)!,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add(artifact);
            start.Environment["ASPNETCORE_URLS"] = url.ToString().TrimEnd('/');
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
            start.Environment["DOTNET_ENVIRONMENT"] = "Testing";
            start.Environment["ConnectionStrings__shopdb"] = fixture.FirstShop;
            start.Environment["ConnectionStrings__platformdb"] = fixture.Platform;
            start.Environment["ShopProvisioning__DatabasePrefix"] = fixture.Prefix;
            start.Environment["ShopProvisioning__StorageRoot"] = fixture.Storage;
            start.Environment["ShopStorage__Root"] = fixture.Storage;
            start.Environment["SystemAdministrator__PersonGuid"] = SystemAdministrator.DefaultPersonGuid.ToString();
            start.Environment["Identity__Url"] = Authority();
            start.Environment["Identity__Audience"] = "shops";
            start.Environment["Identity__UseLegacyAccountContext"] = "false";
            start.Environment["Identity__IntrospectionSecret"] = Guid.NewGuid().ToString("N");
            start.Environment["PlatformRegistry__Url"] = "";
            start.Environment.Remove("OTEL_EXPORTER_OTLP_ENDPOINT");
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync(Ct);
            var stderr = process.StandardError.ReadToEndAsync(Ct);
            var passed = false;
            try
            {
                using var client = new HttpClient(new SmokeTokenHandler(token)) { BaseAddress = url };
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                while (true)
                {
                    Assert.IsFalse(process.HasExited, $"{host} exited before accepting requests.");
                    try
                    {
                        using var probe = await client.GetAsync("/__smoke_ready", deadline.Token);
                        break;
                    }
                    catch (HttpRequestException)
                    {
                        await Task.Delay(200, deadline.Token);
                    }
                }
                var prefix = host == "PlatformAdmin.API" ? "/api/hosted-shops/1" : "";
                await AssertProductWritesAsync(db, client, prefix, host);
                TestContext.WriteLine($"{host} PID {process.Id} passed on {url}");
                passed = true;
            }
            finally
            {
                if (!process.HasExited) process.Kill();
                await process.WaitForExitAsync(Ct);
                var output = await stdout;
                var errors = await stderr;
                if (!passed)
                    TestContext.WriteLine((output + errors).Replace(fixture.FirstShop, "[test connection]").Replace(fixture.Platform, "[test connection]"));
            }
        }
    });

    private sealed class SmokeTokenHandler(string token) : DelegatingHandler(new HttpClientHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization is not null)
                request.Headers.Authorization = new("Bearer", token);
            return base.SendAsync(request, cancellationToken);
        }
    }

    private async Task AssertProductWritesAsync(NpgsqlConnection db, HttpClient client, string prefix, string host)
    {
        var path = prefix + "/api/catalog/items";
        var key = Guid.NewGuid();
        var input = new ProductInput(key, host, 0m, null);
        await ExpectAsync(client, HttpMethod.Post, path, Owner, HttpStatusCode.BadRequest,
            input with { ProductKey = Guid.Empty });
        using (var oldClient = await SendAsync(client, HttpMethod.Post, path, Owner,
            input with { InitialQuantity = 3.125m, InitialUnitCost = 0m }))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, oldClient.StatusCode);
            var problem = await oldClient.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.AreEqual("use_opening_stock", problem.GetProperty("type").GetString());
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(async i =>
        {
            using var response = await SendAsync(client, HttpMethod.Post, path, Owner,
                i == 0 ? input : input with { InitialQuantity = 0.0000m });
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<ShopCatalogItem>(Ct))!;
        }));
        var id = results[0].Id;
        Assert.IsGreaterThan(0, id);
        Assert.IsTrue(results.All(item => item.Id == id && item.ProductKey == key && item.AvailableQuantity == 0m && !item.Published));
        if (host == "Shop.API")
            await ExpectAsync(client, HttpMethod.Get, $"{path}/{id}", null, HttpStatusCode.NotFound);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Product WHERE ProductKey=@key", new { key }));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE ProductId=@id", new { id }));
        Assert.AreEqual(Owner, await db.ExecuteScalarAsync<Guid>(
            "SELECT OperatorId FROM dbo.DocumentAudit WHERE EntityType='Product' AND EntityId=@key AND Action='Create'", new { key }));

        foreach (var altered in new[] { input with { Name = "Changed" }, input with { InitialQuantity = 4 }, input with { InitialUnitCost = 1 } })
            await ExpectAsync(client, HttpMethod.Post, path, Owner, HttpStatusCode.Conflict, altered);

        var orphan = await db.ExecuteScalarAsync<Guid>("INSERT INTO dbo.Product(Name,Price) VALUES('Orphan',1) RETURNING ProductKey");
        await ExpectAsync(client, HttpMethod.Post, path, Owner, HttpStatusCode.Conflict, input with { ProductKey = orphan });

        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE Code='MAIN'");
        var adjustment = new ShopInventoryAdjustmentRequest(warehouse, Guid.NewGuid().ToString("N"), "Fixture",
            [new(id, 3.125m, 2m)]);
        await ExpectAsync(client, HttpMethod.Post, prefix + "/api/shop/inventory/adjustments", Owner, HttpStatusCode.OK, adjustment);
        var order = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey,PlatformShopOrderKey,OrderNumber,CurrencyCode,Subtotal,PayableAmount,OrderStatus)
            VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid()::text,'CNY',1,1,1) RETURNING Id
            """);
        await db.ExecuteAsync("""
            SELECT * FROM dbo.inventory_reserve(@order,NULL,@id,@warehouse,1,CURRENT_TIMESTAMP+interval '1 hour')
            """, new { order, id, warehouse });
        using (var edit = await SendAsync(client, HttpMethod.Put, $"{path}/{id}", Owner,
            new { Name = "Edited", Price = 2, Published = true, AvailableStock = -99, AvailableQuantity = 99 }))
        {
            Assert.AreEqual(HttpStatusCode.OK, edit.StatusCode, await edit.Content.ReadAsStringAsync(Ct));
            var updated = (await edit.Content.ReadFromJsonAsync<ShopCatalogItem>(Ct))!;
            Assert.AreEqual(2.125m, updated.AvailableQuantity);
            Assert.IsTrue(updated.Published);
        }
        using (var edit = await SendAsync(client, HttpMethod.Put, $"{path}/{id}", Owner,
            new { Name = "Draft again", Price = 2, Published = false }))
        {
            Assert.AreEqual(HttpStatusCode.OK, edit.StatusCode, await edit.Content.ReadAsStringAsync(Ct));
            Assert.IsFalse((await edit.Content.ReadFromJsonAsync<ShopCatalogItem>(Ct))!.Published);
        }
        await AssertPurchaseFieldsAsync(db, client, prefix, path, id, warehouse);
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT Published FROM dbo.Product WHERE Id=@id", new { id }));
        Assert.AreEqual(1m, await db.ExecuteScalarAsync<decimal>(
            "SELECT QuantityReserved FROM dbo.InventoryBalance WHERE ProductId=@id", new { id }));
        Assert.AreEqual(1m, await db.ExecuteScalarAsync<decimal>(
            "SELECT Quantity FROM dbo.InventoryReservation WHERE ProductId=@id AND Status=0", new { id }));
        Assert.AreEqual(2.125m, await db.ExecuteScalarAsync<decimal>(
            "SELECT StockQuantity FROM dbo.Product WHERE Id=@id", new { id }));

        using (var replay = await SendAsync(client, HttpMethod.Post, path, Owner, input))
        {
            Assert.AreEqual(HttpStatusCode.OK, replay.StatusCode);
            var first = (await replay.Content.ReadFromJsonAsync<ShopCatalogItem>(Ct))!;
            Assert.AreEqual(host, first.Name);
            Assert.AreEqual(0m, first.AvailableQuantity);
            Assert.IsFalse(first.Published);
        }

        await db.ExecuteAsync("UPDATE dbo.Product SET StockQuantity=0 WHERE Id=@id", new { id });
        await ExpectAsync(client, HttpMethod.Delete, $"{path}/{id}", Owner, HttpStatusCode.Conflict);

        var failing = input with { ProductKey = Guid.NewGuid(), InitialQuantity = 10_000_000, InitialUnitCost = 10_000_000 };
        using (var failure = await SendAsync(client, HttpMethod.Post, path, Owner, failing))
            Assert.IsGreaterThanOrEqualTo(400, (int)failure.StatusCode, await failure.Content.ReadAsStringAsync(Ct));
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("""
            SELECT EXISTS(SELECT 1 FROM dbo.Product WHERE ProductKey=@key)
                OR EXISTS(SELECT 1 FROM dbo.ShopOperationRequest WHERE Operation='ProductCreate' AND RequestKey=@requestKey)
                OR EXISTS(SELECT 1 FROM dbo.InventoryLedger WHERE SourceId=@key)
            """, new { key = failing.ProductKey, requestKey = failing.ProductKey.ToString("D") }));

        var emptyKey = Guid.NewGuid();
        using var empty = await SendAsync(client, HttpMethod.Post, path, Owner,
            input with { ProductKey = emptyKey, InitialQuantity = 0, InitialUnitCost = null });
        Assert.AreEqual(HttpStatusCode.OK, empty.StatusCode, await empty.Content.ReadAsStringAsync(Ct));
        var emptyProduct = (await empty.Content.ReadFromJsonAsync<ShopCatalogItem>(Ct))!;
        Assert.AreEqual(0m, emptyProduct.AvailableQuantity);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE ProductId=@Id", emptyProduct));
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal,IsBundle,BundleSnapshotJson)
            VALUES(@order,gen_random_uuid(),'Old bundle',1,1,1,true,
                jsonb_build_array(jsonb_build_object('ProductId',@component,'Quantity',1,'TrackInventory',false))::text)
            """, new { order, component = emptyProduct.Id });
        await ExpectAsync(client, HttpMethod.Delete, $"{path}/{emptyProduct.Id}", Owner, HttpStatusCode.Conflict);
        await db.ExecuteAsync("UPDATE dbo.ShopOrder SET OrderStatus=4 WHERE Id=@order", new { order });
        await ExpectAsync(client, HttpMethod.Delete, $"{path}/{emptyProduct.Id}", Owner, HttpStatusCode.NoContent);

        foreach (var status in new[] { 4, 6, 8, 9, 1 })
        {
            using var draft = await SendAsync(client, HttpMethod.Post, path, Owner,
                input with { ProductKey = Guid.NewGuid(), InitialQuantity = 0, InitialUnitCost = null });
            Assert.AreEqual(HttpStatusCode.OK, draft.StatusCode);
            var orderedProduct = (await draft.Content.ReadFromJsonAsync<ShopCatalogItem>(Ct))!;
            await db.ExecuteAsync("""
                UPDATE dbo.ShopOrder SET OrderStatus=@status, DeliveryStatus=0 WHERE Id=@order;
                INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal)
                VALUES(@order,@productId,@productKey,'Direct product',1,1,1)
                """, new { status, order, productId = orderedProduct.Id, orderedProduct.ProductKey });
            var orderedPath = $"{path}/{orderedProduct.Id}";
            if (status == 1)
            {
                await ExpectAsync(client, HttpMethod.Delete, orderedPath, Owner, HttpStatusCode.Conflict);
                await db.ExecuteAsync("UPDATE dbo.ShopOrder SET DeliveryStatus=2 WHERE Id=@order", new { order });
            }
            await ExpectAsync(client, HttpMethod.Delete, orderedPath, Owner, HttpStatusCode.NoContent);
        }

        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2");
        await ExpectAsync(client, HttpMethod.Post, path, Owner, HttpStatusCode.Locked, input);
        await ExpectAsync(client, HttpMethod.Put, $"{path}/{id}", Owner, HttpStatusCode.Locked, input);
        await ExpectAsync(client, HttpMethod.Delete, $"{path}/{id}", Owner, HttpStatusCode.Locked);
        await ExpectAsync(client, HttpMethod.Post, $"{path}/{id}/unpublish", Owner, HttpStatusCode.Locked);

        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0, InventoryEnabled=false");
        try
        {
            using var legacy = await SendAsync(client, HttpMethod.Post, path, Owner,
                new { Name = "Legacy", Price = 2, AvailableStock = 5, Published = false });
            Assert.AreEqual(HttpStatusCode.OK, legacy.StatusCode, await legacy.Content.ReadAsStringAsync(Ct));
            var product = (await legacy.Content.ReadFromJsonAsync<ShopCatalogItem>(Ct))!;
            Assert.AreEqual(0, product.AvailableStock);
            await db.ExecuteAsync("UPDATE dbo.Product SET StockQuantity=5 WHERE Id=@Id", product);
            Assert.IsFalse(product.Published);
            await ExpectAsync(client, HttpMethod.Put, $"{path}/{product.Id}", Owner, HttpStatusCode.OK,
                new { Name = "Legacy", Price = 2, AvailableStock = 7, Published = true });
            Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT Published FROM dbo.Product WHERE Id=@Id", product));
            Assert.AreEqual(5m, await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@Id", product));
            Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE ProductId=@Id", product));
        }
        finally
        {
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=true");
        }
    }

    private sealed record ProductInput(Guid ProductKey, string Name, decimal InitialQuantity, decimal? InitialUnitCost)
    {
        public decimal Price => 1;
        public bool Published => false;
    }

    private static void AssertRoutes(IServiceProvider services, string[] expected, bool hosted)
    {
        var endpoints = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => (Route: method + " " + endpoint.RoutePattern.RawText, Endpoint: endpoint)))
            .Where(row => expected.Contains(row.Route)).ToArray();
        CollectionAssert.AreEquivalent(expected, endpoints.Select(row => row.Route).ToArray());
        foreach (var row in endpoints)
        {
            Assert.IsNotEmpty(row.Endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(), row.Route);
            if (!hosted)
                continue;
            var tag = row.Endpoint.Metadata.Single(metadata => metadata.GetType().Name == "HostedShopOperationMetadata");
            var kind = tag.GetType().GetProperty("Operation")!.GetValue(tag)!.ToString();
            var expectedKind = row.Route.EndsWith("/maintenance", StringComparison.Ordinal) ? "Maintenance"
                : row.Route.EndsWith("/capabilities", StringComparison.Ordinal) ? "Capability"
                : row.Route.StartsWith("GET ", StringComparison.Ordinal) ? "Read" : "Write";
            Assert.AreEqual(expectedKind, kind, row.Route);
            Assert.IsFalse(row.Endpoint.Metadata.Any(metadata => metadata.GetType().Name == "HostedManagementOperation"));
        }
    }

    private static DirectFactoryHandle OpenDirect(string host, string connection)
    {
        var artifact = HostPath(host);
        var assembly = host == "Shop.API" ? typeof(ShopCatalogRepository).Assembly
            : AssemblyLoadContext.Default.LoadFromAssemblyPath(artifact);
        var marker = assembly.GetType("eShop.Shop.API.ShopCatalogRepository", throwOnError: true)!;
        var entryDeps = Path.Combine(AppContext.BaseDirectory, host + ".deps.json");
        if (!File.Exists(entryDeps))
            File.Copy(Path.ChangeExtension(artifact, ".deps.json"), entryDeps);
        var name = "ASPNETCORE_TEST_CONTENTROOT_" + host.ToUpperInvariant().Replace('.', '_');
        var previous = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, Path.GetDirectoryName(artifact));
        try
        {
            return (DirectFactoryHandle)Activator.CreateInstance(typeof(DirectFactory<>).MakeGenericType(marker),
                connection, name, previous)!;
        }
        catch
        {
            Environment.SetEnvironmentVariable(name, previous);
            throw;
        }
    }

    private abstract class DirectFactoryHandle : IDisposable
    {
        public abstract IServiceProvider Services { get; }
        public abstract HttpClient CreateClient();
        public abstract void Dispose();
    }

    private sealed class DirectFactory<T>(string connection, string envName, string? previous) : DirectFactoryHandle
        where T : class
    {
        private readonly Factory<T> _factory = new(connection);
        public override IServiceProvider Services => _factory.Services;
        public override HttpClient CreateClient() => _factory.CreateClient();
        public override void Dispose()
        {
            try { _factory.Dispose(); }
            finally { Environment.SetEnvironmentVariable(envName, previous); }
        }
    }

    private sealed class Factory<T>(string connection) : WebApplicationFactory<T> where T : class
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.UseSetting("ConnectionStrings:shopdb", connection);
            builder.UseSetting("Identity:IntrospectionSecret", "unused-test-secret");
            builder.UseSetting("Identity:Audience", "shops");
            builder.UseSetting("Identity:Url", "https://identity.test");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:shopdb"] = connection, ["Identity:IntrospectionSecret"] = "unused-test-secret",
                ["Identity:Audience"] = "shops", ["Identity:Url"] = "https://identity.test", ["PlatformRegistry:Url"] = ""
            }));
            builder.ConfigureServices(services =>
            {
                foreach (var service in services.Where(service => service.ImplementationType == typeof(ShopMigrationService)).ToArray())
                    services.Remove(service);
                AddAuthentication(services);
            });
        }
    }

    private async Task<WebApplication> OpenHostedAsync(ShopFixture fixture, bool loopback = false, TimeProvider? timeProvider = null,
        IReadOnlyDictionary<string, Guid>? browserTokens = null, string? fulfillmentClockKey = null)
    {
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(HostPath("PlatformAdmin.API"));
        assembly.GetType("eShop.PlatformAdmin.API.PlatformDatabase")!.GetMethod("ConfigureMappings")!.Invoke(null, null);
        var builder = WebApplication.CreateSlimBuilder();
        if (loopback)
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        else
            builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (loopback)
            builder.Logging.AddSimpleConsole();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:platformdb"] = fixture.Platform, ["Identity:Url"] = "https://identity.test",
            ["ShopProvisioning:DatabasePrefix"] = fixture.Prefix, ["ShopProvisioning:StorageRoot"] = fixture.Storage,
            ["Pos:SandboxEnabled"] = "true"
        });
        builder.Services.AddSingleton(assembly.GetType("eShop.PlatformAdmin.API.PlatformAdminRepository")!);
        var custodyType=assembly.GetType("eShop.PlatformAdmin.API.WitnessStorageProtection")!;
        builder.Services.AddSingleton(custodyType,services=>
        {
            var constructor=custodyType.GetConstructor(BindingFlags.Instance|BindingFlags.NonPublic,null,
                [typeof(Microsoft.AspNetCore.DataProtection.IDataProtectionProvider),typeof(string),typeof(string)],null)!;
            return constructor.Invoke([services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),null,null]);
        });
        builder.Services.AddSingleton(assembly.GetType("eShop.PlatformAdmin.API.HostedShopRuntime")!);
        builder.Services.AddSingleton(assembly.GetType("eShop.PlatformAdmin.API.CommunityCaptainService")!);
        builder.Services.AddSingleton(assembly.GetType("eShop.PlatformAdmin.API.ChatImageReader")!);
        builder.Services.AddSingleton(assembly.GetType("eShop.PlatformAdmin.API.ListingTemplateLibrary")!);
        builder.Services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider,
            Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider>();
        if(timeProvider is not null) builder.Services.AddSingleton<TimeProvider>(timeProvider);
        builder.Services.AddOwnedResourceAuthorization();
        builder.Services.AddHttpClient("PlatformMessageAccess").ConfigurePrimaryHttpMessageHandler(() => new SessionFixture());
        AddAuthentication(builder.Services);
        builder.Services.AddAuthorizationBuilder().AddPolicy("PlatformAdmin", SystemAdministrator.ConfigurePolicy)
            .AddPolicy("ShopApplicant", policy => policy.RequireAuthenticatedUser().RequireClaim("scope", "shops")
                .RequireAssertion(context => context.User.IsInRole("Registered") && !context.User.IsInRole("Guests")));

        var app = builder.Build();
        try
        {
            if (loopback)
            {
                app.Use((context, next) =>
                {
                    if (context.Request.Path.StartsWithSegments("/platform-admin-api", out var remaining))
                        context.Request.Path = remaining;
                    var bearer = context.Request.Headers.Authorization.ToString();
                    if (browserTokens is not null && bearer.StartsWith("Bearer ", StringComparison.Ordinal) &&
                        browserTokens.TryGetValue(bearer[7..], out var actor))
                    {
                        context.Request.Headers["X-Test-Person"] = actor.ToString("D");
                        context.Request.Headers.Authorization = "Bearer active";
                    }
                    return next(context);
                });
                app.UseRouting();
            }
            app.UseAuthentication();
            app.UseAuthorization();
            assembly.GetType("eShop.PlatformAdmin.API.HostedShopEndpoints")!.GetMethod("MapHostedShops")!.Invoke(null, [app]);
            assembly.GetType("eShop.PlatformAdmin.API.ListingLibraryEndpoints")!
                .GetMethod("MapListingLibrary", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [app]);
            assembly.GetType("eShop.PlatformAdmin.API.CommunityCaptainEndpoints")!
                .GetMethod("MapCommunityCaptains", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [app]);
            assembly.GetType("eShop.PlatformAdmin.API.TradeReminders")!
                .GetMethod("MapTradeReminders", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [app]);
            if(Environment.GetEnvironmentVariable("ESHOP_TEST_ORDER_WITNESS")=="1")
                assembly.GetType("eShop.PlatformAdmin.API.PlatformChatEndpoints")!.GetMethod("MapPlatformChats")!.Invoke(null,[app]);
            if (loopback && timeProvider is CleaningTestClock clock && fulfillmentClockKey is not null)
                app.MapPost("/fixture/fulfillment-clock", (HttpContext context, string at) =>
                {
                    if (context.Request.Headers["X-Fixture-Clock"] != fulfillmentClockKey ||
                        !DateTimeOffset.TryParse(at, out var instant)) return Results.NotFound();
                    clock.Set(instant);
                    return Results.NoContent();
                });
            await app.StartAsync(Ct);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private static void AddAuthentication(IServiceCollection services) =>
        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = "Fixture";
            options.DefaultChallengeScheme = "Fixture";
            options.DefaultForbidScheme = "Fixture";
        }).AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("Fixture", null);

    private async Task WithShopsAsync(Func<ShopFixture, Task> run, bool reuseConnections = false)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated route tests.");
        var prefix = (Environment.GetEnvironmentVariable("ESHOP_TEST_RENTAL_ACCOUNTING")=="1"?"eshop_rental_":"eshop_p006_")
            + Guid.NewGuid().ToString("N")[..12];
        var platformName = prefix + "_platform";
        var first = prefix + "_0000000001";
        var second = prefix + "_0000000002";
        var firstKey = Guid.NewGuid();
        var secondKey = Guid.NewGuid();
        var storage = Path.Combine(Path.GetTempPath(), prefix);
        const int lifecycleTimeoutSeconds = 180;
        var settings = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = "postgres", Pooling = false, PersistSecurityInfo = true
        };
        string Connection(string name)
        {
            var connection = new NpgsqlConnectionStringBuilder(settings.ConnectionString) { Database = name };
            if (reuseConnections)
            {
                connection.Pooling = true;
                connection.MaxPoolSize = 16;
            }
            return connection.ConnectionString;
        }
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync(Ct);
        var names = new[] { platformName, first, second };
        // Serialize route fixture database lifecycles even when separate test runners share a cluster.
        await admin.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_lock(751028907)",
            commandTimeout: lifecycleTimeoutSeconds, cancellationToken: Ct));
        Exception? fixtureFailure = null;
        try
        {
            foreach (var name in names)
                await admin.ExecuteAsync(new CommandDefinition($"CREATE DATABASE \"{name}\"",
                    commandTimeout: lifecycleTimeoutSeconds, cancellationToken: Ct));

            await SeedShopAsync(Connection(first), 1, firstKey, Owner, viewer: true);
            await SeedShopAsync(Connection(second), 2, secondKey, OtherOwner, viewer: false);
            await using (var platform = new NpgsqlConnection(Connection(platformName)))
            {
                await platform.ExecuteAsync(ReadResource("PlatformAdmin.API", "PlatformAdmin.API.Schema.sql"));
                await platform.ExecuteAsync(ReadResource("PlatformAdmin.API", "PlatformAdmin.API.ShopBusinessHours.Schema.sql"));
                await platform.ExecuteAsync(ReadResource("PlatformAdmin.API", "PlatformAdmin.API.CommunityCaptains.Schema.sql"));
                await platform.OpenAsync(Ct);
                await SeedListingLibraryAsync(platform);
                await platform.ExecuteAsync("""
                    INSERT INTO dbo.Person(PersonGuid,Username,PasswordFormatId,IsTaxExempt,Active,Deleted,
                        Star,IsSystemAccount,CreatedOnUtc,LastActivityDateUtc)
                    SELECT id,id::text,1,false,true,false,0,false,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP
                    FROM unnest(ARRAY[@owner,@other,@admin]::uuid[]) id;
                    INSERT INTO dbo.CustomerRole(Name,FreeShipping,TaxExempt,Active,IsSystemRole,SystemName)
                    VALUES('Platform admins',false,false,true,true,'PlatformAdministrators');
                    INSERT INTO dbo.PersonRoles(Person_Id,CustomerRole_Id)
                    SELECT p.Id,r.Id FROM dbo.Person p CROSS JOIN dbo.CustomerRole r WHERE p.PersonGuid=@admin;
                    INSERT INTO dbo.Shop(Id,Name,State,OwnerId,ShopCategoryId,StorageId,Url,SslEnabled,AddressId,
                        ShopInstanceKey,DatabaseName,DatabaseProvisioningStatus)
                    SELECT shop.Id,'Fixture',1,p.Id,1,1,'https://shop.test/' || shop.Id,false,1,shop.Key,shop.Db,2
                    FROM (VALUES (1,@owner,@firstKey,@first),(2,@other,@secondKey,@second)) shop(Id,Owner,Key,Db)
                    JOIN dbo.Person p ON p.PersonGuid=shop.Owner;
                    """, new { owner = Owner, other = OtherOwner, admin = Admin, firstKey, secondKey, first, second });
            }

            await run(new ShopFixture(Connection(platformName), Connection(first), prefix, storage));
        }
        catch (Exception error)
        {
            fixtureFailure = error;
            throw;
        }
        finally
        {
            ShopSchemaMigrator.ResetCacheForTests();
            // A canceled create can leave the lock-owning connection unusable. Cleanup uses its own connection and budget.
            var cleanupErrors = new List<Exception>();
            foreach (var name in names.Reverse())
            {
                try
                {
                    if (reuseConnections)
                    {
                        using var fixturePool = new NpgsqlConnection(Connection(name));
                        NpgsqlConnection.ClearPool(fixturePool);
                    }
                    await using var cleanup = new NpgsqlConnection(settings.ConnectionString);
                    await cleanup.OpenAsync(CancellationToken.None);
                    await cleanup.ExecuteAsync($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)",
                        commandTimeout: lifecycleTimeoutSeconds);
                }
                catch (Exception error)
                {
                    cleanupErrors.Add(new InvalidOperationException($"Could not drop route fixture database {name}.", error));
                }
            }
            try
            {
                foreach (var id in new[] { "1", "2" })
                {
                    var shopStorage = Path.Combine(storage, id);
                    if (Directory.Exists(shopStorage))
                        Directory.Delete(shopStorage);
                }
                if (Directory.Exists(storage))
                    Directory.Delete(storage);
            }
            catch (Exception error)
            {
                cleanupErrors.Add(error);
            }
            if (cleanupErrors.Count > 0)
            {
                var error = new AggregateException("Route fixture cleanup failed.", cleanupErrors);
                if (fixtureFailure is null)
                    throw error;
                TestContext.WriteLine(error.ToString());
            }
        }
    }

    private async Task SeedListingLibraryAsync(NpgsqlConnection platform)
    {
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(HostPath("PlatformAdmin.API"));
        var initializer = assembly.GetType("eShop.PlatformAdmin.API.ListingTemplateLibrary")!
            .GetMethod("InitializeAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        await using var transaction = await platform.BeginTransactionAsync(Ct);
        await (Task)initializer.Invoke(null, [platform, transaction, Ct])!;
        await transaction.CommitAsync(Ct);
    }

    private async Task SeedShopAsync(string connection, int shop, Guid key, Guid owner, bool viewer)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(Ct);
        await db.ExecuteAsync(ReadResource("ShopHost.Runtime", "ShopHost.Runtime.Schema.sql"));
        await ShopSchemaMigrator.EnsureAsync(db, Ct);
        await db.ExecuteAsync("""
            INSERT INTO dbo.DatabaseVersion(Version,Description) VALUES(1,'Test base schema');
            INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,
                OwnerUsername,Name,PlatformBaseUrl,InventoryEnabled)
            VALUES(1,@key,@shop,1,@owner,'owner','Test shop','https://platform.test',true);
            """, new { key, shop, owner });
        if (viewer)
            await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@viewer,'Viewer')", new { viewer = Viewer });
    }

    private static string HostPath(string host)
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        return Path.Combine(output.Parent!.Parent!.FullName, host, output.Name, host + ".dll");
    }

    private static string ReadResource(string host, string name)
    {
        var context = new AssemblyLoadContext(host + " schema", isCollectible: true);
        try
        {
            using var stream = context.LoadFromAssemblyPath(HostPath(host)).GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        finally { context.Unload(); }
    }

    private async Task<ShopCapabilitiesDto> ReadCapabilitiesAsync(HttpClient client, string prefix, Guid person)
    {
        using var response = await SendAsync(client, HttpMethod.Get, prefix + "/api/shop/capabilities", person);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ShopCapabilitiesDto>(Ct))!;
    }

    private async Task ExpectAsync(HttpClient client, HttpMethod method, string path, Guid? actor, HttpStatusCode status,
        object? body = null, string? key = null, string token = "active")
    {
        using var response = await SendAsync(client, method, path, actor, body, key, token);
        Assert.AreEqual(status, response.StatusCode, $"{path}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, Guid? actor,
        object? body = null, string? key = null, string token = "active")
    {
        using var request = new HttpRequestMessage(method, path);
        if (actor is not null)
        {
            request.Headers.Add("X-Test-Person", actor.ToString());
            request.Headers.Authorization = new("Bearer", token);
        }
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await client.SendAsync(request, Ct);
    }

    private sealed record ShopFixture(string Platform, string FirstShop, string Prefix, string Storage);

    private sealed class SessionFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(request.Headers.Authorization?.Parameter == "active"
                ? HttpStatusCode.NoContent : HttpStatusCode.Unauthorized));
    }

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Test-Person"], out var person))
                return Task.FromResult(AuthenticateResult.NoResult());
            var platform = person == Admin || person == UnverifiedAdmin;
            var claims = new List<Claim> { new("global_person_id", person.ToString()), new("sub", person.ToString()),
                new(ClaimTypes.Role, "Registered"), new("scope", platform ? "platform-admin" : "shops") };
            if (platform)
                claims.Add(new(ClaimTypes.Role, SystemAdministrator.Role));
            else if (person == Owner || person == OtherOwner)
                claims.Add(new(ClaimTypes.Role, "ShopAdministrator"));
            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
