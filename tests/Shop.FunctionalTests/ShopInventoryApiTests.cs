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
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

[TestClass]
public sealed class ShopInventoryApiTests
{
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;
    private const string Root = "/api/shop/inventory";
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Viewer = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly Guid OtherOwner = Guid.NewGuid();

    [TestMethod]
    public Task ReadsEnforceRolesAndSupportPagingAndLiteralSearch() => WithShopAsync(async (db, client, warehouse) =>
    {
        var alpha = await ProductAsync(db, "Alpha");
        var beta = await ProductAsync(db, "Beta");
        await PostAsync(client, "adjustments", Request(warehouse, "setup", new(alpha, 2, 5), new(beta, 4, 3)));
        await db.ExecuteAsync("UPDATE dbo.InventoryBalance SET ReorderPoint=3 WHERE ProductId=@alpha", new { alpha });

        await AssertStatusAsync(client, HttpMethod.Get, "balances", HttpStatusCode.Unauthorized, null);
        await AssertStatusAsync(client, HttpMethod.Get, "balances", HttpStatusCode.Forbidden, Customer);
        await AssertStatusAsync(client, HttpMethod.Get, "balances", HttpStatusCode.Forbidden, OtherOwner);
        await AssertStatusAsync(client, HttpMethod.Post, "adjustments", HttpStatusCode.Forbidden, Viewer,
            Request(warehouse, "viewer", new ShopInventoryAdjustmentLine(alpha, 1, 5)));
        Assert.AreEqual(2, await CountLedgerAsync(db));

        var warehouses = await ReadAsync<ShopWarehouseDto[]>(client, "warehouses", Viewer);
        Assert.AreEqual(warehouse, warehouses.Single().Id);
        var first = await ReadAsync<ShopInventoryBalancePage>(client, "balances?pageSize=1", Viewer);
        Assert.AreEqual(2L, first.Count);
        Assert.AreEqual(alpha, first.Data.Single().ProductId);
        var second = await ReadAsync<ShopInventoryBalancePage>(client, "balances?pageIndex=1&pageSize=1", Owner);
        Assert.AreEqual(beta, second.Data.Single().ProductId);
        var oversized = await ReadAsync<ShopInventoryBalancePage>(client, "balances?pageSize=1000", Owner);
        Assert.AreEqual(100, oversized.PageSize);
        var low = await ReadAsync<ShopInventoryBalancePage>(client, "balances?lowStock=true", Owner);
        Assert.AreEqual(alpha, low.Data.Single().ProductId);
        var literal = await ReadAsync<ShopInventoryBalancePage>(client,
            "balances?search=" + Uri.EscapeDataString("' OR 1=1--"), Owner);
        Assert.AreEqual(0L, literal.Count);
        Assert.IsEmpty(literal.Data);
        await AssertProblemAsync(client, HttpMethod.Get, "balances?pageIndex=-1", HttpStatusCode.BadRequest, "validation_error");

        var ledger = await ReadAsync<ShopInventoryLedgerPage>(client, $"ledger?productId={alpha}", Owner);
        var posted = ledger.Data.Single();
        var boundary = Uri.EscapeDataString(posted.OccurredOnUtc.ToString("O"));
        var dated = await ReadAsync<ShopInventoryLedgerPage>(client, $"ledger?productId={alpha}&from={boundary}&to={boundary}", Owner);
        Assert.AreEqual(posted.Id, dated.Data.Single().Id);
        await ReserveAsync(db, alpha, warehouse, 1);
        var held = await ReadAsync<ShopInventoryReservationPage>(client, "reservations?status=0", Viewer);
        Assert.AreEqual(alpha, held.Data.Single().ProductId);
    });

    [TestMethod]
    public Task AdjustmentReplaysFirstSnapshotAndRejectsChangedPayload() => WithShopAsync(async (db, client, warehouse) =>
    {
        var alpha = await ProductAsync(db, "Alpha");
        var beta = await ProductAsync(db, "Beta");
        var request = Request(warehouse, "same", new(beta, 2, 4), new(alpha, 3, 2));
        var calls = await Task.WhenAll(PostAsync(client, "adjustments", request), PostAsync(client, "adjustments", request));
        Assert.AreEqual(2, await CountLedgerAsync(db));
        Assert.AreEqual(1, await AuditCountAsync(db));
        CollectionAssert.AreEqual(calls[0].Balances.ToArray(), calls[1].Balances.ToArray());
        Assert.AreEqual(alpha, calls[0].Balances[0].ProductId);
        Assert.AreEqual(3m, calls[0].Balances[0].QuantityOnHand);
        Assert.AreEqual(2m, calls[0].Balances[1].QuantityOnHand);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT OperatorId=@owner AND jsonb_array_length(AfterJson->'Balances')=2
            FROM dbo.DocumentAudit
            """, new { owner = Owner }));

        await PostAsync(client, "adjustments", Request(warehouse, "different", new ShopInventoryAdjustmentLine(alpha, 1, 2)));
        var reordered = Request(warehouse, "same", new(alpha, 3.0000m, 2.00m), new(beta, 2, 4));
        var replay = await PostAsync(client, "adjustments", reordered);
        CollectionAssert.AreEqual(calls[0].Balances.ToArray(), replay.Balances.ToArray());
        foreach (var changed in new[]
        {
            Request(warehouse, "same", new ShopInventoryAdjustmentLine(alpha, 3, 2)),
            Request(warehouse, "same", new(alpha, 4, 2), new(beta, 2, 4)),
            Request(warehouse, "same", new(alpha, 3, 9), new(beta, 2, 4)),
            reordered with { WarehouseId = warehouse + 10 }
        })
            await AssertProblemAsync(client, HttpMethod.Post, "adjustments", HttpStatusCode.Conflict, "duplicate_request", changed);
        Assert.AreEqual(3, await CountLedgerAsync(db));
        Assert.AreEqual(2, await AuditCountAsync(db));
    });

    [TestMethod]
    public Task ConflictsAndValidationRollBackWholeAdjustment() => WithShopAsync(async (db, client, warehouse) =>
    {
        var alpha = await ProductAsync(db, "Alpha");
        var beta = await ProductAsync(db, "Beta");
        await PostAsync(client, "adjustments", Request(warehouse, "setup", new ShopInventoryAdjustmentLine(beta, 5, 2)));

        await AssertProblemAsync(client, HttpMethod.Post, "adjustments", HttpStatusCode.Conflict, "insufficient_stock",
            Request(warehouse, "rollback", new(alpha, 2, 1), new(beta, -6, null)));
        Assert.AreEqual(1, await CountLedgerAsync(db));
        Assert.AreEqual(1, await AuditCountAsync(db));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM dbo.ShopOperationRequest WHERE RequestKey='rollback'"));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@alpha", new { alpha }));

        await ReserveAsync(db, beta, warehouse, 4);
        await AssertProblemAsync(client, HttpMethod.Post, "adjustments", HttpStatusCode.Conflict, "reserved_stock_conflict",
            Request(warehouse, "reserved", new ShopInventoryAdjustmentLine(beta, -2, null)));
        var balance = (await ReadAsync<ShopInventoryBalancePage>(client, "balances", Owner)).Data.Single();
        Assert.AreEqual(5m, balance.QuantityOnHand);
        Assert.AreEqual(4m, balance.QuantityReserved);
        foreach (var invalid in new[]
        {
            Request(warehouse, "invalid"),
            Request(warehouse, "invalid", new ShopInventoryAdjustmentLine(beta, 0, null)),
            Request(warehouse, "invalid", new ShopInventoryAdjustmentLine(beta, 1.00001m, null)),
            Request(warehouse, "invalid", new(beta, 1, null), new(beta, 2, null))
        })
            await AssertProblemAsync(client, HttpMethod.Post, "adjustments", HttpStatusCode.BadRequest, "validation_error", invalid);

        await PostAsync(client, "adjustments", Request(warehouse, "rollback", new(alpha, 2, 1), new(beta, -1, null)));
        Assert.AreEqual(3, await CountLedgerAsync(db));
        Assert.AreEqual(2, await AuditCountAsync(db));
    });

    [TestMethod]
    public Task MaintenanceAndOpeningModesEnforceWriteGate() => WithShopAsync(async (db, client, warehouse) =>
    {
        var product = await ProductAsync(db, "Product");
        var request = Request(warehouse, "gated", new ShopInventoryAdjustmentLine(product, 1, 2));
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false WHERE Id=1");
        await AssertProblemAsync(client, HttpMethod.Get, "balances", HttpStatusCode.Conflict, "inventory_not_enabled");
        await AssertProblemAsync(client, HttpMethod.Post, "adjustments", HttpStatusCode.Conflict, "inventory_not_enabled", request);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=true,WriteMode=1 WHERE Id=1");
        Assert.AreEqual(ShopWriteMode.Opening, await ShopOperationGate.GetModeAsync(db, Ct));
        await AssertProblemAsync(client, HttpMethod.Post, "adjustments", (HttpStatusCode)423, "shop_write_paused", request);
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            Assert.AreEqual(new ShopWriteState(ShopWriteMode.Opening, true), await ShopOperationGate.LockOpeningAsync(db, tx, Ct));
            await tx.RollbackAsync(Ct);
        }

        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2 WHERE Id=1");
        await AssertProblemAsync(client, HttpMethod.Post, "adjustments", (HttpStatusCode)423, "shop_write_paused", request);
        await AssertStatusAsync(client, HttpMethod.Get, "balances", HttpStatusCode.OK, Owner);
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            var error = await Assert.ThrowsExactlyAsync<ShopOperationException>(
                () => ShopOperationGate.LockOpeningAsync(db, tx, Ct));
            Assert.AreEqual("opening_mode_required", error.Type);
        }
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0,IsActive=false WHERE Id=1");
        await AssertProblemAsync(client, HttpMethod.Get, "balances", (HttpStatusCode)423, "shop_disabled");
        await AssertProblemAsync(client, HttpMethod.Post, "adjustments", (HttpStatusCode)423, "shop_disabled", request);
        Assert.AreEqual(0, await CountLedgerAsync(db));
        Assert.AreEqual(0, await AuditCountAsync(db));
    });

    [TestMethod]
    public Task WriteGateHoldsShopLockUntilTransactionEnds() => WithShopAsync(async (db, client, warehouse) =>
    {
        await using var tx = await db.BeginTransactionAsync(Ct);
        Assert.AreEqual(new ShopWriteState(ShopWriteMode.Normal, true), await ShopOperationGate.EnsureWritableAsync(db, tx, Ct));
        await using var maintenance = new NpgsqlConnection(db.ConnectionString);
        await maintenance.OpenAsync(Ct);
        await using (var attempt = await maintenance.BeginTransactionAsync(Ct))
        {
            var error = await Assert.ThrowsExactlyAsync<PostgresException>(() => maintenance.ExecuteAsync(
                new CommandDefinition("SELECT 1 FROM dbo.ShopInstance WHERE Id=1 FOR UPDATE NOWAIT",
                    transaction: attempt, cancellationToken: Ct)));
            Assert.AreEqual("55P03", error.SqlState);
            await attempt.RollbackAsync(Ct);
        }
        await tx.CommitAsync(Ct);
        await maintenance.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2 WHERE Id=1");
        var product = await ProductAsync(db, "Product");
        await AssertProblemAsync(client, HttpMethod.Post, "adjustments", (HttpStatusCode)423, "shop_write_paused",
            Request(warehouse, "after-maintenance", new ShopInventoryAdjustmentLine(product, 1, 2)));
    });

    [TestMethod]
    public Task ManualExpiryOnlyReleasesClosedOrdersAndAuditsOnce() => WithShopAsync(async (db, client, warehouse) =>
    {
        var product = await ProductAsync(db, "Product");
        await PostAsync(client, "adjustments", Request(warehouse, "stock", new ShopInventoryAdjustmentLine(product, 5, 2)));
        var closed = await ReserveAsync(db, product, warehouse, 1, closed: true);
        var open = await ReserveAsync(db, product, warehouse, 1);
        await AssertStatusAsync(client, HttpMethod.Post, "reservations/expire", HttpStatusCode.Forbidden, Viewer, key: "expire");
        await AssertProblemAsync(client, HttpMethod.Post, "reservations/expire", HttpStatusCode.BadRequest, "validation_error");
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await SendAsync(client, HttpMethod.Post, "reservations/expire", Owner, key: "expire");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            var result = await response.Content.ReadFromJsonAsync<ShopInventoryExpirationResult>(Ct);
            Assert.AreEqual(1, result!.ReleasedCount);
        }
        Assert.AreEqual((short)3, await db.ExecuteScalarAsync<short>("SELECT Status FROM dbo.InventoryReservation WHERE Id=@closed", new { closed }));
        Assert.AreEqual((short)0, await db.ExecuteScalarAsync<short>("SELECT Status FROM dbo.InventoryReservation WHERE Id=@open", new { open }));
        Assert.AreEqual(2, await AuditCountAsync(db));
    });

    private async Task WithShopAsync(Func<NpgsqlConnection, HttpClient, long, Task> test)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated inventory endpoint tests.");

        var database = "eshop_p003_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = "postgres", Pooling = false, PersistSecurityInfo = true
        };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync(Ct);
        await admin.ExecuteAsync(new CommandDefinition($"CREATE DATABASE \"{database}\"", cancellationToken: Ct));
        try
        {
            settings.Database = database;
            await using var db = new NpgsqlConnection(settings.ConnectionString);
            await db.OpenAsync(Ct);
            await db.ExecuteAsync(new CommandDefinition(ReadBaseSchema(), cancellationToken: Ct));
            await db.ExecuteAsync("""
                INSERT INTO dbo.DatabaseVersion(Version, Description) VALUES(1,'Test base schema');
                INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,
                    OwnerUsername,Name,PlatformBaseUrl)
                VALUES(1,gen_random_uuid(),1,1,@owner,'owner','Test shop','https://platform.test');
                """, new { owner = Owner });

            var repository = new ShopOperationsRepository(settings.ConnectionString);
            await using (var migrated = await repository.OpenAsync(Ct))
            {
                await migrated.ExecuteAsync("""
                    UPDATE dbo.ShopInstance SET InventoryEnabled=true WHERE Id=1;
                    INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@viewer,'Viewer');
                    INSERT INTO dbo.Customer(GlobalPersonId) VALUES(@customer);
                    """, new { viewer = Viewer, customer = Customer });
            }
            var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE Code='MAIN'");

            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("Fixture", null);
            builder.Services.AddAuthorization();
            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapShopInventory(_ => repository);
            await app.StartAsync(Ct);
            using var client = app.GetTestClient();
            await test(db, client, warehouse);
        }
        finally
        {
            ShopSchemaMigrator.ResetCacheForTests();
            await admin.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }

    private async Task<ShopInventoryAdjustmentResult> PostAsync(HttpClient client, string route, ShopInventoryAdjustmentRequest request)
    {
        using var response = await SendAsync(client, HttpMethod.Post, route, Owner, request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ShopInventoryAdjustmentResult>(Ct))!;
    }

    private async Task<T> ReadAsync<T>(HttpClient client, string route, Guid actor)
    {
        using var response = await SendAsync(client, HttpMethod.Get, route, actor);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private async Task AssertStatusAsync(HttpClient client, HttpMethod method, string route, HttpStatusCode status,
        Guid? actor, object? payload = null, string? key = null)
    {
        using var response = await SendAsync(client, method, route, actor, payload, key);
        Assert.AreEqual(status, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task AssertProblemAsync(HttpClient client, HttpMethod method, string route, HttpStatusCode status,
        string type, object? payload = null)
    {
        using var response = await SendAsync(client, method, route, Owner, payload);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.AreEqual(status, response.StatusCode, body);
        using var problem = JsonDocument.Parse(body);
        Assert.AreEqual(type, problem.RootElement.GetProperty("type").GetString());
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string route, Guid? actor,
        object? payload = null, string? key = null)
    {
        using var request = new HttpRequestMessage(method, $"{Root}/{route}");
        if (actor is not null)
            request.Headers.Add("X-Fixture-Person", actor.ToString());
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        if (payload is not null)
            request.Content = JsonContent.Create(payload);
        return await client.SendAsync(request, Ct);
    }

    private static ShopInventoryAdjustmentRequest Request(long warehouse, string key, params ShopInventoryAdjustmentLine[] lines)
        => new(warehouse, key, null, lines);

    private static Task<int> CountLedgerAsync(NpgsqlConnection db)
        => db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger");

    private static Task<int> AuditCountAsync(NpgsqlConnection db)
        => db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit");

    private static Task<long> ProductAsync(NpgsqlConnection db, string name)
        => db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price) VALUES(@name,1) RETURNING Id", new { name });

    private static async Task<long> ReserveAsync(NpgsqlConnection db, long product, long warehouse, decimal quantity, bool closed = false)
    {
        var order = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey,PlatformShopOrderKey,OrderNumber,
                CurrencyCode,Subtotal,PayableAmount,OrderStatus)
            VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid()::text,'CNY',1,1,@status) RETURNING Id
            """, new { status = closed ? 4 : 1 });
        return await db.ExecuteScalarAsync<long>("""
            SELECT reservation_id FROM dbo.inventory_reserve(@order,NULL,@product,@warehouse,@quantity,
                CURRENT_TIMESTAMP - interval '1 minute')
            """, new { order, product, warehouse, quantity });
    }

    private static string ReadBaseSchema()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        var path = Path.Combine(output.Parent!.Parent!.FullName, "ShopHost.Runtime", output.Name, "ShopHost.Runtime.dll");
        var context = new AssemblyLoadContext("Inventory API base schema", isCollectible: true);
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

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Fixture-Person"], out var person))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim("global_person_id", person.ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
