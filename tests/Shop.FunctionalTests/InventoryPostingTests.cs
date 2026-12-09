using System.Security.Cryptography;
using System.Text;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

[TestClass]
public sealed class InventoryPostingTests
{
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;
    private static readonly Guid Source = Guid.NewGuid();

    [TestMethod]
    public Task VersionOneUpgradesWithoutBackfillOrChangingVersionOne() => WithDatabaseAsync(async db =>
    {
        var before = await db.QuerySingleAsync<MigrationRow>("SELECT Version, Checksum, AppliedOnUtc FROM dbo.SchemaMigration");
        var product = await ProductAsync(db, 13m);
        var order = await OrderAsync(db);
        var item = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.ShopOrderItem(ShopOrderId, ProductId, ProductKey, ProductName, UnitPrice, Quantity, LineTotal)
            SELECT @order, Id, ProductKey, Name, 1, 1, 1 FROM dbo.Product WHERE Id=@product RETURNING Id
            """, new { order, product });
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,
                OwnerUsername,Name,PlatformBaseUrl)
            VALUES(1,gen_random_uuid(),1,1,gen_random_uuid(),'owner','Test','https://platform.test')
            """);

        var result = await ShopSchemaMigrator.EnsureAsync(db, Ct);
        Assert.AreEqual(ShopSchemaMigrator.LatestVersion, result.Version);
        CollectionAssert.AreEqual(
            ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 2).ToArray(),
            result.AppliedVersions.ToArray());
        Assert.AreEqual(before, await db.QuerySingleAsync<MigrationRow>(
            "SELECT Version, Checksum, AppliedOnUtc FROM dbo.SchemaMigration WHERE Version=1"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
        Assert.AreEqual(13m, await StockAsync(db, product));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryBalance"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryReservation"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Warehouse WHERE Code='MAIN' AND IsDefault AND IsActive"));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT WriteMode=0 AND NOT InventoryEnabled FROM dbo.ShopInstance WHERE Id=1"));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT NOT IsBundle AND BundleSnapshotJson IS NULL AND TrackInventorySnapshot IS NULL
            FROM dbo.ShopOrderItem WHERE Id=@item
            """, new { item }));
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
    }, startAtVersionOne: true);

    [TestMethod]
    public Task ReceiptsAndIssueUseMovingValue() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        var first = await PostAsync(db, product, warehouse, 10, 5);
        Assert.AreEqual(new Balance(10, 0, 10, 50, 5, 5), await BalanceAsync(db, product, warehouse));
        Assert.AreEqual(10m, await StockAsync(db, product));
        Assert.AreEqual(50m, first.Amount);
        await PostAsync(db, product, warehouse, 10, 7);
        Assert.AreEqual(new Balance(20, 0, 20, 120, 6, 7), await BalanceAsync(db, product, warehouse));
        var issued = await PostAsync(db, product, warehouse, -5, 99);
        Assert.AreEqual(-30m, issued.Amount);
        Assert.AreEqual(6m, issued.CostUsed);
        Assert.AreEqual(new Balance(15, 0, 15, 90, 6, 7), await BalanceAsync(db, product, warehouse));
        Assert.AreEqual(15m, await StockAsync(db, product));
    });

    [TestMethod]
    public Task OversellingRollsBackAndCannotSpendReservedStock() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        await PostAsync(db, product, warehouse, 10, 5);
        await ReserveAsync(db, await OrderAsync(db), product, warehouse, 8);
        foreach (var quantity in new[] { -999m, -3m })
            await ExpectErrorAsync(() => PostAsync(db, product, warehouse, quantity), "P0001", "insufficient_stock");
        Assert.AreEqual(new Balance(10, 8, 2, 50, 5, 5), await BalanceAsync(db, product, warehouse));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
    });

    [TestMethod]
    public Task PostIdempotencyReturnsOriginalValuesAndRejectsChangedRequest() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var other = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        var first = await PostAsync(db, product, warehouse, 10, 5, key: "same");
        await PostAsync(db, product, warehouse, 1, 9);
        Assert.AreEqual(first, await PostAsync(db, product, warehouse, 10, 5, key: "same"));
        await ExpectErrorAsync(() => PostAsync(db, other, warehouse, 10, 5, key: "same"), "P0001", "duplicate_request");
        await ExpectErrorAsync(() => PostAsync(db, product, warehouse, 11, 5, key: "same"), "P0001", "duplicate_request");
        await ExpectErrorAsync(() => PostAsync(db, product, warehouse, 10, 6, key: "same"), "P0001", "duplicate_request");
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
    });

    [TestMethod]
    public Task FiftyConcurrentPostingsRemainConsistent() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        await PostAsync(db, product, warehouse, 25, 5);
        var connectionString = db.ConnectionString;
        await Task.WhenAll(Enumerable.Range(0, 50).Select(async index =>
        {
            await using var worker = new NpgsqlConnection(connectionString);
            await worker.OpenAsync(Ct);
            await PostAsync(worker, product, warehouse, index % 2 == 0 ? 1 : -1, 5);
        }));
        Assert.AreEqual(new Balance(25, 0, 25, 125, 5, 5), await BalanceAsync(db, product, warehouse));
        Assert.AreEqual(51, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
    });

    [TestMethod]
    public Task ReservationAndReleaseChangeOnlyAvailability() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        var order = await OrderAsync(db);
        await PostAsync(db, product, warehouse, 10, 5);
        var reservation = await ReserveAsync(db, order, product, warehouse, 5);
        Assert.AreEqual(5m, reservation.AvailableAfter);
        Assert.AreEqual(5m, await StockAsync(db, product));
        await PostAsync(db, product, warehouse, 2, 5);
        Assert.AreEqual(reservation, await ReserveAsync(db, order, product, warehouse, 5));
        await ExpectErrorAsync(() => ReserveAsync(db, order, product, warehouse, 4), "P0001", "duplicate_request");
        Assert.IsTrue(await ReleaseAsync(db, reservation.ReservationId, product));
        Assert.IsFalse(await ReleaseAsync(db, reservation.ReservationId, product));
        Assert.AreEqual(new Reservation(0, 2), await ReservationAsync(db, reservation.ReservationId));
        Assert.AreEqual(new Balance(12, 0, 12, 60, 5, 5), await BalanceAsync(db, product, warehouse));
        Assert.AreEqual(12m, await StockAsync(db, product));
    });

    [TestMethod]
    public Task PartialAndFinalConsumptionAreAtomicAndReplayable() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        await PostAsync(db, product, warehouse, 10, 5);
        var reservation = await ReserveAsync(db, await OrderAsync(db), product, warehouse, 5);
        var delivery = Guid.NewGuid();
        var quantities = new[] { 2m, 2m, 1m };
        var remaining = 5m;
        for (var index = 0; index < quantities.Length; index++)
        {
            var line = Guid.NewGuid();
            var quantity = quantities[index];
            var first = await ConsumeAsync(db, reservation.ReservationId, product, quantity, delivery, line);
            remaining -= quantity;
            Assert.AreEqual(-5m * quantity, first.Amount);
            Assert.AreEqual(first, await ConsumeAsync(db, reservation.ReservationId, product, quantity, delivery, line));
            await ExpectErrorAsync(() => ConsumeAsync(db, reservation.ReservationId, product, quantity + 1, delivery, line),
                "P0001", "duplicate_request");
            Assert.AreEqual(new Reservation(remaining, remaining == 0 ? (short)1 : (short)0),
                await ReservationAsync(db, reservation.ReservationId));
            Assert.AreEqual(5m, await StockAsync(db, product));
        }
        Assert.AreEqual(new Balance(5, 0, 5, 25, 5, 5), await BalanceAsync(db, product, warehouse));
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE SourceType='SalesDelivery'"));
    });

    [TestMethod]
    public Task ExpiryFiltersClosedOrdersBeforeApplyingBatchLimit() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var secondProduct = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        var now = DateTime.UtcNow;
        await PostAsync(db, product, warehouse, 5, 2);
        await PostAsync(db, secondProduct, warehouse, 5, 2);
        var open = await ReserveAsync(db, await OrderAsync(db), product, warehouse, 1, now.AddMinutes(-2));
        var laterProductFirst = await ReserveAsync(db, await OrderAsync(db, 4), secondProduct, warehouse, 1, now.AddMinutes(-1));
        var earlierProductSecond = await ReserveAsync(db, await OrderAsync(db, 4), product, warehouse, 1, now.AddMinutes(-1));
        var future = await ReserveAsync(db, await OrderAsync(db, 4), product, warehouse, 1, now.AddMinutes(1));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT dbo.inventory_expire(@now, 1, true)", new { now }));
        Assert.AreEqual(new Reservation(0, 3), await ReservationAsync(db, laterProductFirst.ReservationId));
        Assert.AreEqual(new Reservation(1, 0), await ReservationAsync(db, earlierProductSecond.ReservationId));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT dbo.inventory_expire(@now, 200, true)", new { now }));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT dbo.inventory_expire(@now, 200, true)", new { now }));
        Assert.AreEqual(new Reservation(0, 3), await ReservationAsync(db, earlierProductSecond.ReservationId));
        Assert.AreEqual(new Reservation(1, 0), await ReservationAsync(db, open.ReservationId));
        Assert.AreEqual(new Reservation(1, 0), await ReservationAsync(db, future.ReservationId));
    });

    [TestMethod]
    public Task MissingProductAndWarehouseLeaveNoPartialPosting() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        await ExpectErrorAsync(() => PostAsync(db, -1, warehouse, 1, 2), "P0002", "product_not_found");
        await ExpectErrorAsync(() => PostAsync(db, product, -1, 1, 2), "23503");
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryBalance"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task LastOutflowClosesTheExactInventoryAmount(bool consume) => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        await PostAsync(db, product, warehouse, 1, 1);
        await PostAsync(db, product, warehouse, 2, 2);
        var held = consume ? await ReserveAsync(db, await OrderAsync(db), product, warehouse, 3) : null;
        var delivery = Guid.NewGuid();
        var amount = 0m;
        for (var index = 0; index < 3; index++)
        {
            amount += held is null
                ? (await PostAsync(db, product, warehouse, -1)).Amount
                : (await ConsumeAsync(db, held.ReservationId, product, 1, delivery, Guid.NewGuid())).Amount;
            await AssertInvariantsAsync(db);
        }
        Assert.AreEqual(-5m, amount);
        Assert.AreEqual(new Balance(0, 0, 0, 0, 0, 2), await BalanceAsync(db, product, warehouse));
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task ReleaseOrExpiryAfterPartialConsumptionKeepsThePostedCost(bool expire) => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        var now = DateTime.UtcNow;
        await PostAsync(db, product, warehouse, 5, 2);
        var held = await ReserveAsync(db, await OrderAsync(db), product, warehouse, 5, now.AddMinutes(-1));
        var delivery = Guid.NewGuid();
        var line = Guid.NewGuid();
        var first = await ConsumeAsync(db, held.ReservationId, product, 2, delivery, line);
        if (expire)
            Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT dbo.inventory_expire(@now, 200)", new { now }));
        else
            Assert.IsTrue(await ReleaseAsync(db, held.ReservationId, product));
        Assert.AreEqual(new Reservation(0, expire ? (short)3 : (short)2), await ReservationAsync(db, held.ReservationId));
        Assert.AreEqual(first, await ConsumeAsync(db, held.ReservationId, product, 2, delivery, line));
        await ExpectErrorAsync(() => ConsumeAsync(db, held.ReservationId, product, 1, delivery, Guid.NewGuid()),
            "P0001", "invalid_state");
        Assert.AreEqual(new Balance(3, 0, 3, 6, 2, 2), await BalanceAsync(db, product, warehouse));
    });

    [TestMethod]
    public Task ReturnUsesActualAmountAndRejectsInvalidPrecision() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        var posted = await PostAsync(db, product, warehouse, 3, 1.6667m, "SalesReturn", "return", 5);
        Assert.AreEqual(5m, posted.Amount);
        Assert.AreEqual(posted, await PostAsync(db, product, warehouse, 3, 1.6667m, "SalesReturn", "return", 5));
        await ExpectErrorAsync(() => PostAsync(db, product, warehouse, 3, 1.6667m, "SalesReturn", "return", 5.0001m),
            "P0001", "duplicate_request");
        await ExpectErrorAsync(() => PostAsync(db, product, warehouse, 1, 1, "SalesReturn"), "22023");
        await ExpectErrorAsync(() => PostAsync(db, product, warehouse, 1, 1, returnAmount: 1), "22023");
        await ExpectErrorAsync(() => PostAsync(db, product, warehouse, 1.00001m, 1), "22023");
        await ExpectErrorAsync(() => PostAsync(db, product, warehouse, 1, 1.00001m), "22023");
        Assert.AreEqual(5m, (await BalanceAsync(db, product, warehouse)).InventoryAmount);
    });

    [TestMethod]
    public Task OrderedMultiWarehouseBatchesDoNotDeadlock() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var other = await ProductAsync(db);
        var main = await MainAsync(db);
        var overflow = await db.ExecuteScalarAsync<long>(
            "INSERT INTO dbo.Warehouse(Code,Name) VALUES('OVERFLOW','Overflow') RETURNING Id");
        var keys = new[] { (product, main), (product, overflow), (other, main), (other, overflow) };
        foreach (var (item, warehouse) in keys)
            await PostAsync(db, item, warehouse, 50, 2);

        var connectionString = db.ConnectionString;
        await Task.WhenAll(Enumerable.Range(0, 100).Select(async index =>
        {
            await using var worker = new NpgsqlConnection(connectionString);
            await worker.OpenAsync(Ct);
            await using var tx = await worker.BeginTransactionAsync(Ct);
            foreach (var (item, warehouse) in keys)
                await PostAsync(worker, item, warehouse, index % 2 == 0 ? 1 : -1, 2, transaction: tx);
            await tx.CommitAsync(Ct);
        }));

        Assert.AreEqual(404, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        foreach (var (item, warehouse) in keys)
            Assert.AreEqual(new Balance(50, 0, 50, 100, 2, 2), await BalanceAsync(db, item, warehouse));
        Assert.AreEqual(100m, await StockAsync(db, product));
        Assert.AreEqual(100m, await StockAsync(db, other));
    });

    [TestMethod]
    public Task ExpiryRacingWithReleaseAndConsumptionDoesNotDoubleChangeStock() => WithDatabaseAsync(async db =>
    {
        var product = await ProductAsync(db);
        var other = await ProductAsync(db);
        var warehouse = await MainAsync(db);
        var now = DateTime.UtcNow;
        await PostAsync(db, product, warehouse, 5, 2);
        await PostAsync(db, other, warehouse, 5, 2);
        // Reserve the higher product ID first so the candidate IDs and lock order differ.
        var toRelease = await ReserveAsync(db, await OrderAsync(db), other, warehouse, 2, now.AddMinutes(-1));
        var toConsume = await ReserveAsync(db, await OrderAsync(db), product, warehouse, 2, now.AddMinutes(-1));
        var connectionString = db.ConnectionString;
        var expire = OnWorkerAsync(worker => worker.ExecuteScalarAsync<int>(
            "SELECT dbo.inventory_expire(@now, 200)", new { now }));
        var release = OnWorkerAsync(async worker => await ReleaseAsync(worker, toRelease.ReservationId, other) ? 1 : 0);
        var consume = OnWorkerAsync(async worker =>
        {
            try
            {
                await ConsumeAsync(worker, toConsume.ReservationId, product, 2, Guid.NewGuid(), Guid.NewGuid());
                return 1;
            }
            catch (PostgresException error) when (error.SqlState == "P0001" && error.MessageText == "invalid_state")
            {
                return 0;
            }
        });

        Assert.AreEqual(2, (await Task.WhenAll(expire, release, consume)).Sum());
        Assert.AreEqual(new Reservation(0, await release == 1 ? (short)2 : (short)3),
            await ReservationAsync(db, toRelease.ReservationId));
        Assert.AreEqual(new Reservation(0, await consume == 1 ? (short)1 : (short)3),
            await ReservationAsync(db, toConsume.ReservationId));
        Assert.AreEqual(await consume == 1 ? 3m : 5m, await StockAsync(db, product));
        Assert.AreEqual(5m, await StockAsync(db, other));

        async Task<int> OnWorkerAsync(Func<NpgsqlConnection, Task<int>> operation)
        {
            await using var worker = new NpgsqlConnection(connectionString);
            await worker.OpenAsync(Ct);
            return await operation(worker);
        }
    });


    [TestMethod]
    public Task CoreInventoryVoucherFunctionsAndTriggersExist() => WithDatabaseAsync(async db =>
    {
        string[] functions =
        [
            "inventory_post", "inventory_reserve", "inventory_release", "inventory_consume",
            "inventory_expire", "inventory_pos_sale", "voucher_guard", "voucher_check_balance"
        ];
        var presentFunctions = await db.QueryAsync<string>("""
            SELECT p.proname
            FROM pg_proc p
            JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'dbo' AND p.proname = ANY(@functions)
            """, new { functions });
        CollectionAssert.AreEquivalent(functions, presentFunctions.ToArray());

        string[] triggers =
        [
            "voucherimmutable", "voucherentryimmutable", "tr_fundtransaction_appendonly",
            "tr_posshiftclosesnapshot_immutable", "tr_posdayclosesnapshot_immutable"
        ];
        var presentTriggers = await db.QueryAsync<string>("""
            SELECT lower(t.tgname)
            FROM pg_trigger t
            JOIN pg_class c ON c.oid = t.tgrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'dbo' AND NOT t.tgisinternal AND lower(t.tgname) = ANY(@triggers)
            """, new { triggers });
        CollectionAssert.AreEquivalent(triggers, presentTriggers.ToArray());
    });

    private async Task WithDatabaseAsync(Func<NpgsqlConnection, Task> test, bool startAtVersionOne = false)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated PostgreSQL inventory tests.");

        var database = "eshop_p002_" + Guid.NewGuid().ToString("N");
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
            await db.ExecuteAsync("INSERT INTO dbo.DatabaseVersion(Version, Description) VALUES (1, 'Test base schema')");
            if (startAtVersionOne)
                await ApplyVersionOneAsync(db);
            else
                await ShopSchemaMigrator.EnsureAsync(db, Ct);
            await test(db);
            await AssertInvariantsAsync(db);
        }
        finally
        {
            ShopSchemaMigrator.ResetCacheForTests();
            await admin.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }

    private static string ReadBaseSchema()
    {
        using var stream = typeof(InventoryPostingTests).Assembly.GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task ApplyVersionOneAsync(NpgsqlConnection db)
    {
        const string name = "0001_Base.sql";
        using var stream = typeof(ShopSchemaMigrator).Assembly.GetManifestResourceStream("Shop.Schema." + name)!;
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        var bytes = buffer.ToArray();
        await using var tx = await db.BeginTransactionAsync();
        await db.ExecuteAsync(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'), transaction: tx);
        await db.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(
                Version int PRIMARY KEY, Name varchar(200) NOT NULL, Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP, AppliedBy varchar(200));
            INSERT INTO dbo.SchemaMigration(Version, Name, Checksum) VALUES(1, @name, @checksum)
            """, new { name, checksum = Convert.ToHexStringLower(SHA256.HashData(bytes)) }, tx);
        await tx.CommitAsync();
    }

    private static async Task AssertInvariantsAsync(NpgsqlConnection db)
    {
        var discrepancies = await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.InventoryBalance b
            CROSS JOIN LATERAL (
                SELECT COALESCE(sum(l.Quantity),0) AS Quantity, COALESCE(sum(l.Amount),0) AS Amount
                FROM dbo.InventoryLedger l WHERE (l.ProductId,l.WarehouseId) = (b.ProductId,b.WarehouseId)
            ) totals
            WHERE (b.QuantityOnHand, b.InventoryAmount) IS DISTINCT FROM (totals.Quantity, totals.Amount)
            OR b.QuantityReserved <> (SELECT COALESCE(sum(r.Quantity),0) FROM dbo.InventoryReservation r
                WHERE (r.ProductId,r.WarehouseId) = (b.ProductId,b.WarehouseId) AND r.Status=0)
            OR b.QuantityOnHand < b.QuantityReserved OR b.QuantityReserved < 0
            OR b.InventoryAmount < 0 OR (b.QuantityOnHand=0 AND b.InventoryAmount<>0)
            """);
        Assert.AreEqual(0, discrepancies);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.InventoryReservation r
            WHERE (r.Status=0 AND r.Quantity<=0) OR (r.Status IN (1,2,3) AND r.Quantity<>0)
               OR (r.Status=1 AND NOT EXISTS (SELECT 1 FROM dbo.InventoryLedger l
                    WHERE l.IdempotencyKey LIKE ('Consume:' || r.Id || ':%')))
            """));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.Product p WHERE p.TrackInventory
                AND EXISTS (SELECT 1 FROM dbo.InventoryBalance b WHERE b.ProductId=p.Id)
                AND p.StockQuantity <> (SELECT sum(b.QuantityAvailable) FROM dbo.InventoryBalance b WHERE b.ProductId=p.Id)
            """));
    }

    private static async Task ExpectErrorAsync(Func<Task> call, string code, string? message = null)
    {
        var error = await Assert.ThrowsExactlyAsync<PostgresException>(call);
        Assert.AreEqual(code, error.SqlState);
        if (message is not null)
            Assert.AreEqual(message, error.MessageText);
    }

    private static Task<long> ProductAsync(NpgsqlConnection db, decimal stock = 0) =>
        db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name, Price, StockQuantity) VALUES ('Test item', 1, @stock) RETURNING Id", new { stock });

    private static Task<long> OrderAsync(NpgsqlConnection db, short status = 1) =>
        db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey, PlatformShopOrderKey, OrderNumber,
                CurrencyCode, Subtotal, PayableAmount, OrderStatus)
            VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid()::text,'CNY',1,1,@status) RETURNING Id
            """, new { status });

    private static Task<long> MainAsync(NpgsqlConnection db) =>
        db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE Code='MAIN'");

    private static Task<decimal> StockAsync(NpgsqlConnection db, long product) =>
        db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@product", new { product });

    private static Task<Balance> BalanceAsync(NpgsqlConnection db, long product, long warehouse) =>
        db.QuerySingleAsync<Balance>("""
            SELECT QuantityOnHand, QuantityReserved, QuantityAvailable, InventoryAmount, AverageCost, LastCost
            FROM dbo.InventoryBalance WHERE ProductId=@product AND WarehouseId=@warehouse
            """, new { product, warehouse });

    private static Task<Reservation> ReservationAsync(NpgsqlConnection db, long id) =>
        db.QuerySingleAsync<Reservation>("SELECT Quantity, Status FROM dbo.InventoryReservation WHERE Id=@id", new { id });

    private static Task<PostResult> PostAsync(NpgsqlConnection db, long product, long warehouse, decimal quantity,
        decimal? cost = null, string sourceType = "Adjustment", string? key = null, decimal? returnAmount = null, NpgsqlTransaction? transaction = null) =>
        db.QuerySingleAsync<PostResult>("""
            SELECT ledger_id AS LedgerId, balance_after AS BalanceAfter, cost_used AS CostUsed, amount
            FROM dbo.inventory_post(@product,@warehouse,@quantity,@cost,@sourceType,@source,NULL,@key,NULL,NULL,@returnAmount)
            """, new { product, warehouse, quantity, cost, sourceType, source = Source, key = key ?? Guid.NewGuid().ToString(), returnAmount }, transaction);

    private static Task<ReserveResult> ReserveAsync(NpgsqlConnection db, long order, long product, long warehouse,
        decimal quantity, DateTime? expires = null) =>
        db.QuerySingleAsync<ReserveResult>("""
            SELECT reservation_id AS ReservationId, available_after AS AvailableAfter
            FROM dbo.inventory_reserve(@order,NULL,@product,@warehouse,@quantity,@expires)
            """, new { order, product, warehouse, quantity, expires });

    private static Task<bool> ReleaseAsync(NpgsqlConnection db, long id, long product) =>
        db.ExecuteScalarAsync<bool>("SELECT dbo.inventory_release(@id,@product,'cancel')", new { id, product });

    private static Task<ConsumeResult> ConsumeAsync(NpgsqlConnection db, long id, long product, decimal quantity,
        Guid delivery, Guid line) =>
        db.QuerySingleAsync<ConsumeResult>("""
            SELECT ledger_id AS LedgerId, cost_used AS CostUsed, amount
            FROM dbo.inventory_consume(@id,@product,@quantity,@delivery,@line,NULL)
            """, new { id, product, quantity, delivery, line });

    private sealed record MigrationRow(int Version, string Checksum, DateTime AppliedOnUtc);
    private sealed record Balance(decimal QuantityOnHand, decimal QuantityReserved, decimal QuantityAvailable,
        decimal InventoryAmount, decimal AverageCost, decimal LastCost);
    private sealed record Reservation(decimal Quantity, short Status);
    private sealed record PostResult(long LedgerId, decimal BalanceAfter, decimal CostUsed, decimal Amount);
    private sealed record ReserveResult(long ReservationId, decimal AvailableAfter);
    private sealed record ConsumeResult(long LedgerId, decimal CostUsed, decimal Amount);
}
