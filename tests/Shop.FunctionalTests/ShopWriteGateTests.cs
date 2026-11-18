using System.Net;
using System.Net.Http.Json;
using System.Runtime.Loader;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

[TestClass]
public sealed class ShopWriteGateTests
{
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Viewer = Guid.NewGuid();
    private static readonly Guid PlatformAdmin = Guid.NewGuid();
    private static readonly Guid Unverified = Guid.NewGuid();
    private const string Root = "/api/shop";

    [TestMethod]
    public Task CapabilitiesAndSwitchesReflectDatabaseStateAndAuditExactlyOnce() => WithShopAsync(async (db, client) =>
    {
        var initial = await ReadAsync(client, Owner);
        Assert.AreEqual(new ShopCapabilitiesDto(1, ShopSchemaMigrator.LatestVersion, 0, true, true, "Owner"), initial);
        Assert.AreEqual(initial with { Role = "Viewer" }, await ReadAsync(client, Viewer));
        using (var anonymous = await SendAsync(client, HttpMethod.Get, "/capabilities", null))
            Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using (var denied = await SendAsync(client, HttpMethod.Post, "/maintenance", Viewer, "viewer", new ShopMaintenanceRequest(2, "check")))
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var denied = await SendAsync(client, HttpMethod.Post, "/maintenance", PlatformAdmin, "unverified", new ShopMaintenanceRequest(2, "check")))
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        await ErrorAsync(client, "/maintenance", null, new ShopMaintenanceRequest(2, "check"), 400, "validation_error");
        await ErrorAsync(client, "/maintenance", "bad", new ShopMaintenanceRequest(3, "check"), 400, "validation_error");

        var first = await SetModeAsync(client, 2, "Stop writes", "pause");
        Assert.AreEqual(2, first.WriteMode);
        Assert.AreEqual(first, await ReadAsync(client, Owner));
        Assert.AreEqual(1, await AuditCountAsync(db));
        await ErrorAsync(client, "/maintenance", "pause", new ShopMaintenanceRequest(2, "different"), 409, "duplicate_request");

        Assert.AreEqual(1, (await SetModeAsync(client, 1, "Opening window", "opening")).WriteMode);
        Assert.AreEqual(first, await SetModeAsync(client, 2, "Stop writes", "pause"));
        Assert.AreEqual(1, (await ReadAsync(client, Owner)).WriteMode);
        Assert.AreEqual(0, (await SetModeAsync(client, 0, "Resume", "resume")).WriteMode);
        Assert.AreEqual(3, await AuditCountAsync(db));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT EXISTS(SELECT 1 FROM dbo.DocumentAudit
                WHERE EntityType='ShopMaintenance' AND Action='SetWriteMode' AND OperatorId=@owner
                AND EntityId=(SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1)
                AND BeforeJson->>'WriteMode'='0' AND AfterJson->>'WriteMode'='2'
                AND AfterJson->>'Reason'='Stop writes')
            """, new { owner = Owner }));
    });

    [TestMethod]
    public Task OnlyHostVerifiedPlatformAdministratorCanSwitchMode() => WithShopAsync(async (db, client) =>
    {
        using (var denied = await SendAsync(client, HttpMethod.Post, "/maintenance", Unverified, "unverified",
                   new ShopMaintenanceRequest(2, "check")))
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        var result = await SetModeAsync(client, 2, "Platform maintenance", "platform", PlatformAdmin);
        Assert.AreEqual("PlatformAdmin", result.Role);
        Assert.AreEqual(result, await ReadAsync(client, PlatformAdmin));
        Assert.AreEqual(PlatformAdmin, await db.ExecuteScalarAsync<Guid>("SELECT OperatorId FROM dbo.DocumentAudit"));
    }, verifyPlatform: true);

    [TestMethod]
    public Task RealInventorySalesAndOpeningRoutesObserveTheModes() => WithShopAsync(async (db, client) =>
    {
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price) VALUES('Gate test',1) RETURNING Id");
        var adjustment = new ShopInventoryAdjustmentRequest(warehouse, "stock", null, [new(product, 2, 1)]);
        Assert.IsFalse((await ReadAsync(client, Owner)).OpeningCompleted);
        await ErrorAsync(client, "/inventory/adjustments", null, adjustment, 409, "inventory_not_enabled");
        await ErrorAsync(client, "/orders/1/complete", "legacy", null, 409, "inventory_not_enabled");

        await SetModeAsync(client, 2, "Stop writes", "pause");
        using (var orders = await SendAsync(client, HttpMethod.Get, "/orders", Viewer))
            Assert.AreEqual(HttpStatusCode.OK, orders.StatusCode);
        await ErrorAsync(client, "/inventory/adjustments", null, adjustment, 423, "shop_write_paused");
        await ErrorAsync(client, "/inventory/reservations/expire", "expire", null, 423, "shop_write_paused");
        await ErrorAsync(client, "/orders/1/deliveries", "delivery", new ShopSalesDeliveryRequest(warehouse, null, null, [new(1, 1)]),
            423, "shop_write_paused");
        await ErrorAsync(client, "/orders/1/returns", "return", new ShopSalesReturnRequest([new(1, 1)], null),
            423, "shop_write_paused");
        await ErrorAsync(client, "/orders/1/complete", "complete", null, 423, "shop_write_paused");
        await ErrorAsync(client, "/inventory/opening", null, new ShopOpeningRequest(false), 409, "opening_mode_required");
        await ErrorAsync(client, "/inventory/opening/orders/1/review", null, new ShopOpeningOrderReviewRequest("Reserve", "check"),
            409, "opening_mode_required");

        await SetModeAsync(client, 1, "Opening window", "opening");
        await ErrorAsync(client, "/inventory/adjustments", null, adjustment, 423, "shop_write_paused");
        using (var response = await SendAsync(client, HttpMethod.Post, "/inventory/opening", Owner, body: new ShopOpeningRequest(false)))
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        var capability = await ReadAsync(client, Owner);
        Assert.IsTrue(capability.InventoryEnabled);
        Assert.IsTrue(capability.OpeningCompleted);
        Assert.AreEqual(1, capability.WriteMode);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        using (var balances = await SendAsync(client, HttpMethod.Get, "/inventory/balances", Viewer))
            Assert.AreEqual(HttpStatusCode.OK, balances.StatusCode);
        await SetModeAsync(client, 0, "Resume", "resume");
        using (var response = await SendAsync(client, HttpMethod.Post, "/inventory/adjustments", Owner, body: adjustment))
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        Assert.AreEqual(2m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance"));
    }, enabled: false);

    [TestMethod]
    public Task MaintenanceWaitsForAnInFlightInventoryWrite() => WithShopAsync(async (db, client) =>
    {
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price) VALUES('Gate test',1) RETURNING Id");
        await using var writer = new NpgsqlConnection(db.ConnectionString);
        await writer.OpenAsync(Ct);
        await using var tx = await writer.BeginTransactionAsync(Ct);
        var state = await ShopOperationGate.EnsureWritableAsync(writer, tx, Ct);
        Assert.AreEqual(new ShopWriteState(ShopWriteMode.Normal, true), state);
        await writer.ExecuteAsync(new CommandDefinition("""
            SELECT * FROM dbo.inventory_post(@product,@warehouse,2,1,'Adjustment',gen_random_uuid(),NULL,'in-flight',NULL,NULL)
            """, new { product, warehouse }, tx, cancellationToken: Ct));

        var switching = SetModeAsync(client, 2, "Wait for writer", "pause");
        await WaitForLockAsync(db, "FOR UPDATE");
        Assert.IsFalse(switching.IsCompleted);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        await tx.CommitAsync(Ct);
        Assert.AreEqual(2, (await switching).WriteMode);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(1, await AuditCountAsync(db));
    });

    [TestMethod]
    public Task WaitingAdjustmentSeesNewModeAndLeavesNoPartialWrite() => WithShopAsync(async (db, client) =>
    {
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price) VALUES('Gate test',1) RETURNING Id");
        await using var maintenance = new NpgsqlConnection(db.ConnectionString);
        await maintenance.OpenAsync(Ct);
        await using var tx = await maintenance.BeginTransactionAsync(Ct);
        await maintenance.ExecuteAsync("SELECT 1 FROM dbo.ShopInstance WHERE Id=1 FOR UPDATE", transaction: tx);
        await maintenance.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2 WHERE Id=1", transaction: tx);
        var request = new ShopInventoryAdjustmentRequest(warehouse, "waiting", null, [new(product, 1, 2)]);
        var pending = ErrorAsync(client, "/inventory/adjustments", null, request, 423, "shop_write_paused");
        await WaitForLockAsync(db, "FOR SHARE");
        Assert.IsFalse(pending.IsCompleted);
        await tx.CommitAsync(Ct);
        await pending;
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOperationRequest"));
    });

    [TestMethod]
    public Task WaitingHostedCheckoutAndCancellationObserveCommittedMaintenanceMode() => WithShopAsync(async (db, client) =>
    {
        // PlatformAdmin links the same shop sources. Load its real artifact without adding a conflicting project reference.
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        var path = Path.Combine(output.Parent!.Parent!.FullName, "PlatformAdmin.API", output.Name, "PlatformAdmin.API.dll");
        var loadContext = new AssemblyLoadContext("Hosted write gate fixture", isCollectible: true);
        try
        {
            var host = loadContext.LoadFromAssemblyPath(path);
            var commerceType = host.GetType("eShop.PlatformAdmin.API.HostedShopCommerce", throwOnError: true)!;
            var connection = new NpgsqlConnectionStringBuilder(db.ConnectionString);
            connection.ApplicationName += "-http";
            var commerce = Activator.CreateInstance(commerceType, connection.ConnectionString)!;
            object Create(string type, params object[] args) =>
                Activator.CreateInstance(host.GetType("eShop.StoreCommerce." + type, throwOnError: true)!, args)!;
            Task Call(string method, params object[] args) =>
                (Task)commerceType.GetMethod(method)!.Invoke(commerce, args)!;

            var product = await db.ExecuteScalarAsync<int>("""
                INSERT INTO dbo.Product(Name,Price,StockQuantity,Published)
                VALUES('Hosted gate test',1,5,true) RETURNING Id::int
                """);
            var subject = "gate-buyer";
            var orderKey = Guid.NewGuid();
            var person = Guid.NewGuid();
            var shipping = Create("StoreShippingAddress", "Fixture", "1234567", "Fixture");
            await Call("ChangeAsync", subject, Create("StoreCartChange", product, 1, 0L), Ct);
            await Call("CheckoutAsync", subject, person, Create("StoreCheckoutRequest", orderKey, 1L, 1m, shipping), Ct);

            await using var maintenance = new NpgsqlConnection(db.ConnectionString);
            await maintenance.OpenAsync(Ct);
            await using var tx = await maintenance.BeginTransactionAsync(Ct);
            await maintenance.ExecuteAsync("SELECT 1 FROM dbo.ShopInstance WHERE Id=1 FOR UPDATE", transaction: tx);
            await maintenance.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2 WHERE Id=1", transaction: tx);
            var checkout = Call("CheckoutAsync", subject, person,
                Create("StoreCheckoutRequest", Guid.NewGuid(), 2L, 1m, shipping), Ct);
            var cancellation = Call("CancelAsync", subject, orderKey, Ct);
            await WaitForLockAsync(db, "FOR SHARE", count: 2);
            await tx.CommitAsync(Ct);

            foreach (var operation in new[] { checkout, cancellation })
            {
                try
                {
                    await operation;
                    Assert.Fail("A hosted operation entered the closed write gate.");
                }
                catch (Exception error) when (error.GetType().FullName == typeof(ShopWritePausedException).FullName)
                {
                    Assert.AreEqual(423, (int)error.GetType().GetProperty("StatusCode")!.GetValue(error)!);
                }
            }
            Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder WHERE OrderStatus=1"));
            Assert.AreEqual(4m, await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product"));
            Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryReservation"));
        }
        finally
        {
            loadContext.Unload();
        }
    }, enabled: false);

    [TestMethod]
    public Task AuditFailureRollsBackModeAndIdempotencyRecord() => WithShopAsync(async (db, client) =>
    {
        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.fail_maintenance_test() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'maintenance fixture failure'; END;
            $$;
            CREATE TRIGGER fail_maintenance_test BEFORE INSERT ON dbo.DocumentAudit
                FOR EACH ROW WHEN (NEW.Action='SetWriteMode') EXECUTE FUNCTION dbo.fail_maintenance_test();
            """);
        using (var response = await SendAsync(client, HttpMethod.Post, "/maintenance", Owner, "retry", new ShopMaintenanceRequest(2, "Check rollback")))
            Assert.AreEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.AreEqual(0, (await ReadAsync(client, Owner)).WriteMode);
        Assert.AreEqual(0, await AuditCountAsync(db));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOperationRequest"));
        await db.ExecuteAsync("DROP TRIGGER fail_maintenance_test ON dbo.DocumentAudit");
        Assert.AreEqual(2, (await SetModeAsync(client, 2, "Check rollback", "retry")).WriteMode);
        Assert.AreEqual(1, await AuditCountAsync(db));
    });

    private async Task WaitForLockAsync(NpgsqlConnection db, string clause, int count = 1)
    {
        var application = new NpgsqlConnectionStringBuilder(db.ConnectionString).ApplicationName + "-http";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT count(*)>=@count FROM pg_stat_activity WHERE application_name=@application
                AND wait_event_type='Lock' AND strpos(query,@clause)>0
            """, new { application, clause, count }, cancellationToken: timeout.Token)))
            await Task.Delay(25, timeout.Token);
    }

    private async Task WithShopAsync(Func<NpgsqlConnection, HttpClient, Task> run, bool verifyPlatform = false, bool enabled = true)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated maintenance tests.");
        var database = "eshop_p011_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = "postgres", Pooling = false, PersistSecurityInfo = true, ApplicationName = database
        };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync(Ct);
        await admin.ExecuteAsync($"CREATE DATABASE \"{database}\"");
        try
        {
            settings.Database = database;
            await using var db = new NpgsqlConnection(settings.ConnectionString);
            await db.OpenAsync(Ct);
            await db.ExecuteAsync(ReadBaseSchema());
            await ShopSchemaMigrator.EnsureAsync(db, Ct);
            await db.ExecuteAsync("""
                INSERT INTO dbo.DatabaseVersion(Version,Description) VALUES(1,'Test base schema');
                INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,
                    OwnerUsername,Name,PlatformBaseUrl,InventoryEnabled)
                VALUES(1,gen_random_uuid(),1,1,@owner,'owner','Test shop','https://platform.test',@enabled);
                INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@viewer,'Viewer');
                """, new { owner = Owner, viewer = Viewer, enabled });
            settings.ApplicationName += "-http";
            var repository = new ShopOperationsRepository(settings.ConnectionString);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("Fixture", null);
            builder.Services.AddAuthorization();
            await using var app = builder.Build();
            app.UseExceptionHandler(handler => handler.Run(context =>
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                return Task.CompletedTask;
            }));
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapShopMaintenance(_ => repository, verifyPlatform
                ? (context, _) => Task.FromResult(context.User.FindFirst("global_person_id")?.Value == PlatformAdmin.ToString())
                : null);
            app.MapShopInventory(_ => repository);
            app.MapShopOpeningStock(_ => repository);
            app.MapShopSales(_ => repository);
            await app.StartAsync(Ct);
            using var client = app.GetTestClient();
            await run(db, client);
        }
        finally
        {
            ShopSchemaMigrator.ResetCacheForTests();
            await admin.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }

    private static string ReadBaseSchema()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        var path = Path.Combine(output.Parent!.Parent!.FullName, "ShopHost.Runtime", output.Name, "ShopHost.Runtime.dll");
        var context = new AssemblyLoadContext("Maintenance base schema", isCollectible: true);
        try
        {
            using var stream = context.LoadFromAssemblyPath(path).GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        finally
        {
            context.Unload();
        }
    }

    private async Task<ShopCapabilitiesDto> ReadAsync(HttpClient client, Guid actor)
    {
        using var response = await SendAsync(client, HttpMethod.Get, "/capabilities", actor);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ShopCapabilitiesDto>(Ct))!;
    }

    private async Task<ShopCapabilitiesDto> SetModeAsync(HttpClient client, int mode, string reason, string key, Guid? actor = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/maintenance", actor ?? Owner, key,
            new ShopMaintenanceRequest(mode, reason));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ShopCapabilitiesDto>(Ct))!;
    }

    private async Task ErrorAsync(HttpClient client, string route, string? key, object? body, int status, string type)
    {
        using var response = await SendAsync(client, HttpMethod.Post, route, Owner, key, body);
        var payload = await response.Content.ReadAsStringAsync(Ct);
        Assert.AreEqual(status, (int)response.StatusCode, payload);
        using var json = JsonDocument.Parse(payload);
        Assert.AreEqual(type, json.RootElement.GetProperty("type").GetString());
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string route, Guid? actor,
        string? key = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, Root + route);
        if (actor is not null)
            request.Headers.Add("X-Test-Person", actor.ToString());
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await client.SendAsync(request, Ct);
    }

    private static Task<int> AuditCountAsync(NpgsqlConnection db) =>
        db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='ShopMaintenance'");

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Test-Person"], out var person))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim("global_person_id", person.ToString()),
                new Claim(ClaimTypes.Role, "PlatformAdmin")], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
