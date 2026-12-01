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
public sealed partial class ShopOpeningStockTests
{
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Viewer = Guid.NewGuid();

    [TestMethod]
    public Task LegacyBundleAndDirectDemandAreReconstructedAndCanBeDelivered() => WithShopAsync(async db =>
    {
        await CreateLegacyTableAsync(db);
        var tracked = await ProductAsync(db, 10, 4);
        var untracked = await ProductAsync(db, 5, 2, track: false);
        var noCost = await ProductAsync(db, 5, null);
        var empty = await ProductAsync(db, 0, 2);
        var order = await OrderAsync(db);
        var bundle = await ItemAsync(db, order, null, 2, LegacySnapshot(tracked, untracked));
        var direct = await ItemAsync(db, order, tracked, 1);
        await db.ExecuteAsync("""
            INSERT INTO dbo.HostedBundleReservation VALUES(@order,@tracked,2),(@order,@untracked,4)
            """, new { order, tracked, untracked });

        var ignored = await OrderAsync(db);
        var shipped = await OrderAsync(db);
        await ItemAsync(db, ignored, tracked, 3);
        await ItemAsync(db, shipped, tracked, 4);
        await ReviewAsync(db, ignored, "Ignore");
        await ReviewAsync(db, shipped, "AlreadyShipped");

        var unreviewed = await ExecuteAsync(db, true);
        Assert.AreEqual(1, unreviewed.UnreviewedOrderCount);
        Assert.AreEqual("opening_review_incomplete", (await Assert.ThrowsExactlyAsync<ShopOperationException>(
            () => ExecuteAsync(db, false))).Type);
        await ReviewAsync(db, order, "Reserve");
        var preview = await ExecuteAsync(db, true);
        Assert.AreEqual(2, preview.ProductCount);
        Assert.AreEqual(3, preview.OrderCount);
        Assert.AreEqual(1, preview.ReserveOrderCount);
        Assert.AreEqual(2, preview.IgnoredOrderCount);
        Assert.AreEqual(1, preview.ReservationCount);
        Assert.AreEqual(1, preview.MissingCostCount);
        var line = preview.Preview.Single(row => row.ProductId == tracked);
        Assert.AreEqual(new ShopOpeningLine(tracked, "Product", 10, 3, 13, 3, 4, 52), line);
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.IsNull(await db.ExecuteScalarAsync<string>("SELECT BundleSnapshotJson FROM dbo.ShopOrderItem WHERE Id=@bundle", new { bundle }));

        var applied = await ExecuteAsync(db, false);
        Assert.AreEqual(preview with { DryRun = false, Preview = applied.Preview }, applied);
        Assert.AreEqual(10m, await StockAsync(db, tracked));
        Assert.AreEqual(5m, await StockAsync(db, untracked));
        Assert.AreEqual(0m, await StockAsync(db, empty));
        Assert.AreEqual(new Balance(13, 3, 10, 52), await BalanceAsync(db, tracked));
        var productStock = (await ShopProductMetadata.ReadPurchaseDetailsAsync(db, tracked, Ct)).Warehouses.Single();
        Assert.AreEqual(13m, productStock.OnHand);
        Assert.AreEqual(3m, productStock.Reserved);
        Assert.AreEqual(10m, productStock.Available);
        Assert.AreEqual(new Balance(5, 0, 5, 0), await BalanceAsync(db, noCost));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT IsBundle AND TrackInventorySnapshot
               AND BundleSnapshotJson::jsonb @> jsonb_build_array(
                   jsonb_build_object('ProductId',@untracked,'Quantity',2,'TrackInventory',false))
            FROM dbo.ShopOrderItem WHERE Id=@bundle
            """, new { bundle, untracked }));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT TrackInventorySnapshot FROM dbo.ShopOrderItem WHERE Id=@direct", new { direct }));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT ShopOrderId=@order AND ShopOrderItemId=@bundle AND Quantity=3 AND Status=0 AND ExpiresOnUtc IS NULL
            FROM dbo.InventoryReservation
            """, new { order, bundle }));
        Assert.AreEqual(0, (await ShopOpeningStockService.ReconcileAsync(db, Ct)).MismatchCount);

        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0");
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var delivery = await ShopSales.DeliverAsync(db, order, "opening-bundle-delivery",
            new(warehouse, null, null, [new(bundle, 1)]), Owner, Ct);
        Assert.AreEqual(4m, delivery.Items.Single().CostAmount);
        var returned = await ShopSales.ReturnAsync(db, order, "opening-bundle-return",
            new([new(delivery.Items.Single().Id, 1)], "核对退货"), Owner, Ct);
        Assert.AreEqual(4m, returned.CostAmount);
        Assert.AreEqual(11m, await StockAsync(db, tracked));
        await db.ExecuteAsync("UPDATE dbo.Product SET Name='Renamed',Cost=7 WHERE Id=@tracked; UPDATE dbo.ShopInstance SET WriteMode=1",
            new { tracked });
        Assert.AreEqual(line, (await ShopOpeningStockService.ExportAsync(db, Ct)).Single(row => row.ProductId == tracked));
        Assert.AreEqual("invalid_state", (await Assert.ThrowsExactlyAsync<ShopOperationException>(() => ExecuteAsync(db, false))).Type);
        Assert.AreEqual(0, (await ShopOpeningStockService.ReconcileAsync(db, Ct)).MismatchCount);
    });

    [TestMethod]
    public Task InvalidOrInconsistentLegacySnapshotsBlockApply() => WithShopAsync(async db =>
    {
        await CreateLegacyTableAsync(db);
        var product = await ProductAsync(db, 5, 2);
        var other = await ProductAsync(db, 2, 2);
        var order = await OrderAsync(db);
        var item = await ItemAsync(db, order, null, 2);
        await ReviewAsync(db, order, "Reserve");
        Assert.AreEqual(1, (await ExecuteAsync(db, true)).UnreviewedOrderCount);
        await db.ExecuteAsync("""
            UPDATE dbo.ShopOrderItem SET AttributeSnapshotJson=@snapshot WHERE Id=@item;
            INSERT INTO dbo.HostedBundleReservation VALUES(@order,@product,1),(@order,@other,4)
            """, new { snapshot = LegacySnapshot(product, other), item, order, product, other });
        Assert.AreEqual(1, (await ExecuteAsync(db, true)).UnreviewedOrderCount);
        Assert.AreEqual("opening_review_incomplete", (await Assert.ThrowsExactlyAsync<ShopOperationException>(
            () => ExecuteAsync(db, false))).Type);
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.IsFalse(await EnabledAsync(db));
        Assert.IsNull(await db.ExecuteScalarAsync<string>("SELECT BundleSnapshotJson FROM dbo.ShopOrderItem"));
    });

    [TestMethod]
    public Task ConcurrentApplyAndRepeatCommitOnlyOnce() => WithShopAsync(async db =>
    {
        var product = await ProductAsync(db, 0, 5);
        var order = await OrderAsync(db);
        await ItemAsync(db, order, product, 2);
        await ReviewAsync(db, order, "Reserve");
        var connectionString = db.ConnectionString;
        var results = await Task.WhenAll(ApplyOnWorkerAsync(), ApplyOnWorkerAsync());
        CollectionAssert.AreEquivalent(new[] { 0, 1 }, results.Select(result => result.ProductCount).ToArray());
        Assert.IsTrue(results.All(result => result.ReservationCount == 1 && result.TotalCost == 10));
        Assert.AreEqual(0, (await ExecuteAsync(db, false)).ProductCount);
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryReservation"));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.DocumentAudit WHERE Action='Apply'"));
        Assert.AreEqual(new Balance(2, 2, 0, 10), await BalanceAsync(db, product));
        Assert.IsTrue(await EnabledAsync(db));
        Assert.AreEqual("invalid_state", (await Assert.ThrowsExactlyAsync<ShopOperationException>(
            () => ReviewAsync(db, order, "Ignore"))).Type);

        async Task<ShopOpeningResult> ApplyOnWorkerAsync()
        {
            await using var worker = new NpgsqlConnection(connectionString);
            await worker.OpenAsync(Ct);
            return await ExecuteAsync(worker, false);
        }
    });

    [TestMethod]
    public Task FailedAuditRollsBackSnapshotBalanceReservationAndEnablement() => WithShopAsync(async db =>
    {
        var product = await ProductAsync(db, 4, 2);
        var order = await OrderAsync(db);
        await ItemAsync(db, order, product, 2);
        await ReviewAsync(db, order, "Reserve");
        await db.ExecuteAsync("""
            DELETE FROM dbo.Warehouse;
            CREATE FUNCTION dbo.fail_opening_test() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'opening fixture failure'; END;
            $$;
            CREATE TRIGGER fail_opening_test BEFORE INSERT ON dbo.DocumentAudit
                FOR EACH ROW WHEN (NEW.Action='Apply') EXECUTE FUNCTION dbo.fail_opening_test();
            """);
        var dryRun = await ExecuteAsync(db, true);
        Assert.AreEqual(1, dryRun.ProductCount);
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.Warehouse"));
        await Assert.ThrowsExactlyAsync<PostgresException>(() => ExecuteAsync(db, false));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryBalance"));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryReservation"));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.Warehouse"));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.DocumentAudit"));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.ShopOrderItem WHERE TrackInventorySnapshot IS NOT NULL"));
        Assert.AreEqual(4m, await StockAsync(db, product));
        Assert.IsFalse(await EnabledAsync(db));
        await db.ExecuteAsync("DROP TRIGGER fail_opening_test ON dbo.DocumentAudit");
        Assert.AreEqual(1, (await ExecuteAsync(db, false)).ProductCount);
        Assert.AreEqual(new Balance(6, 2, 4, 12), await BalanceAsync(db, product));
    });

    [TestMethod]
    public Task EndpointExportReturnsAllRowsAndReconciliationDetectsDrift() => WithShopAsync(async db =>
    {
        await db.ExecuteAsync("""
            INSERT INTO dbo.Product(Name,Price,StockQuantity,Cost)
            SELECT 'Product ' || n,1,1,2 FROM generate_series(1,500) n
            """);
        var repository = new ShopOperationsRepository(db.ConnectionString);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("Fixture", null);
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapShopOpeningStock(_ => repository);
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        const string root = "/api/shop/inventory";
        client.DefaultRequestHeaders.Add("X-Test-Person", Viewer.ToString());
        using (var draftDenied = await client.GetAsync(root + "/opening/draft", Ct))
            Assert.AreEqual(HttpStatusCode.Forbidden, draftDenied.StatusCode);
        using (var draftDenied = await client.GetAsync(root + "/opening/DRAFT/", Ct))
            Assert.AreEqual(HttpStatusCode.Forbidden, draftDenied.StatusCode);
        using (var financeDenied = await client.GetAsync(root + "/opening/FINANCIAL-RECORD/", Ct))
            Assert.AreEqual(HttpStatusCode.Forbidden, financeDenied.StatusCode);
        using (var partiesDenied = await client.GetAsync(root + "/opening/parties", Ct))
            Assert.AreEqual(HttpStatusCode.Forbidden, partiesDenied.StatusCode);
        var page = await client.GetFromJsonAsync<ShopOpeningOrderPage>(root + "/opening/orders?status=1", Ct);
        Assert.AreEqual(0L, page!.Count);
        using (var denied = await client.PostAsJsonAsync(root + "/opening", new ShopOpeningRequest(false), Ct))
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-Person");
        client.DefaultRequestHeaders.Add("X-Test-Person", Owner.ToString());
        using (var response = await client.PostAsJsonAsync(root + "/opening", new ShopOpeningRequest(true), Ct))
        {
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            var result = (await response.Content.ReadFromJsonAsync<ShopOpeningResult>(Ct))!;
            Assert.AreEqual(500, result.ProductCount);
            Assert.HasCount(200, result.Preview);
        }

        var json = await client.GetFromJsonAsync<ShopOpeningLine[]>(root + "/opening/export?format=json", Ct);
        Assert.HasCount(500, json!);
        var csv = await client.GetStringAsync(root + "/opening/export?format=csv", Ct);
        Assert.HasCount(501, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.AreEqual(500, (await ExecuteAsync(db, false)).ProductCount);
        await db.ExecuteAsync("UPDATE dbo.Product SET StockQuantity=3 WHERE Id=(SELECT min(Id) FROM dbo.Product)");
        var resultAfter = await client.GetFromJsonAsync<ShopInventoryReconciliation>(root + "/reconciliation", Ct);
        Assert.AreEqual(1, resultAfter!.MismatchCount);
        Assert.AreEqual(3m, resultAfter.Mismatches.Single().StockQuantity);
        Assert.AreEqual(1m, resultAfter.Mismatches.Single().BalanceAvailable);
    });

    [TestMethod]
    public Task FirstApplyRejectsExistingLedgerAndRequiresOpeningMode() => WithShopAsync(async db =>
    {
        var product = await ProductAsync(db, 1, 2);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2");
        Assert.AreEqual("opening_mode_required", (await Assert.ThrowsExactlyAsync<ShopOperationException>(
            () => ExecuteAsync(db, true))).Type);
        await db.ExecuteAsync("""
            UPDATE dbo.ShopInstance SET WriteMode=1;
            SELECT * FROM dbo.inventory_post(@product,(SELECT Id FROM dbo.Warehouse WHERE IsDefault),
                1,2,'Initial',gen_random_uuid(),NULL,'already',NULL,NULL)
            """, new { product });
        Assert.AreEqual("opening_existing_ledger", (await Assert.ThrowsExactlyAsync<ShopOperationException>(
            () => ExecuteAsync(db, false))).Type);
        Assert.IsFalse(await EnabledAsync(db));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryLedger"));
    });

    [TestMethod]
    public Task EmptyShopCanBeEnabledWithoutInventingInventory() => WithShopAsync(async db =>
    {
        var result = await ExecuteAsync(db, false);
        Assert.AreEqual(0, result.ProductCount);
        Assert.AreEqual(0, result.ReservationCount);
        Assert.IsTrue(await EnabledAsync(db));
        Assert.AreEqual(0, (await ExecuteAsync(db, false)).ProductCount);
        Assert.IsEmpty(await ShopOpeningStockService.ExportAsync(db, Ct));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.DocumentAudit WHERE Action='Apply'"));
    });

    private async Task WithShopAsync(Func<NpgsqlConnection, Task> run)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated opening stock tests.");
        var database = "eshop_p008_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false, PersistSecurityInfo = true };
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
                INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,
                    OwnerUsername,Name,PlatformBaseUrl,WriteMode)
                VALUES(1,gen_random_uuid(),1,1,@owner,'owner','Test shop','https://platform.test',1);
                INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@viewer,'Viewer');
                """, new { owner = Owner, viewer = Viewer });
            await run(db);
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
        var context = new AssemblyLoadContext("Opening base schema", isCollectible: true);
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

    private Task<ShopOpeningResult> ExecuteAsync(NpgsqlConnection db, bool dryRun)
        => ShopOpeningStockService.ExecuteAsync(db, new(dryRun), Owner, Ct);
    private Task<ShopOpeningOrderDto> ReviewAsync(NpgsqlConnection db, long order, string decision)
        => ShopOpeningStockService.ReviewAsync(db, order, new(decision, "历史核对"), Owner, Ct);
    private static Task<int> CountAsync(NpgsqlConnection db, string sql) => db.ExecuteScalarAsync<int>(sql);
    private static Task<bool> EnabledAsync(NpgsqlConnection db) => db.ExecuteScalarAsync<bool>("SELECT InventoryEnabled FROM dbo.ShopInstance");
    private static Task<decimal> StockAsync(NpgsqlConnection db, long id)
        => db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@id", new { id });
    private static Task<Balance> BalanceAsync(NpgsqlConnection db, long id)
        => db.QuerySingleAsync<Balance>("""
            SELECT QuantityOnHand,QuantityReserved,QuantityAvailable,InventoryAmount
            FROM dbo.InventoryBalance WHERE ProductId=@id
            """, new { id });

    private static Task<long> ProductAsync(NpgsqlConnection db, decimal stock, decimal? cost, bool track = true)
        => db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.Product(Name,Price,StockQuantity,Cost,TrackInventory)
            VALUES('Product',1,@stock,@cost,@track) RETURNING Id
            """, new { stock, cost, track });
    private static Task<long> OrderAsync(NpgsqlConnection db) => db.ExecuteScalarAsync<long>("""
        INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey,PlatformShopOrderKey,OrderNumber,CurrencyCode,Subtotal,PayableAmount,OrderStatus)
        VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid()::text,'CNY',10,10,1) RETURNING Id
        """);
    private static Task<long> ItemAsync(NpgsqlConnection db, long order, long? product, decimal quantity, string? snapshot = null)
        => db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal,AttributeSnapshotJson)
            VALUES(@order,@product,gen_random_uuid(),'Product',10,@quantity,10*@quantity,@snapshot) RETURNING Id
            """, new { order, product, quantity, snapshot });
    private static Task CreateLegacyTableAsync(NpgsqlConnection db) => db.ExecuteAsync("""
        CREATE TABLE dbo.HostedBundleReservation (
            ShopOrderId bigint NOT NULL REFERENCES dbo.ShopOrder(Id) ON DELETE CASCADE,
            ProductId bigint NOT NULL REFERENCES dbo.Product(Id),
            Quantity bigint NOT NULL CHECK(Quantity > 0),
            PRIMARY KEY(ShopOrderId,ProductId)
        )
        """);
    private static string LegacySnapshot(long first, long second) => JsonSerializer.Serialize(new[]
    {
        new { ProductId = first, Name = "First", Quantity = 1 },
        new { ProductId = second, Name = "Second", Quantity = 2 }
    });
    private sealed record Balance(decimal QuantityOnHand, decimal QuantityReserved, decimal QuantityAvailable, decimal InventoryAmount);

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Test-Person"], out var person))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim("global_person_id", person.ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
