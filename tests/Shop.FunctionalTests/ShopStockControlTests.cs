using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    private const string Stocktakes = "/api/shop/inventory/stocktakes";
    private const string Transfers = "/api/shop/inventory/transfers";
    private const string Reports = "/api/shop/reports/inventory";

    [TestMethod]
    public Task StockControlUpgradesSevenToEightWithoutRewritingExistingLedger() => WithDatabaseAsync(async db =>
    {
        await ApplyThroughAsync(db, 7);
        await SeedShopAsync(db, 1, Guid.NewGuid(), Owner);
        var fixture = await SeedPurchaseAsync(db);
        await ChangeStockAsync(db, fixture.Lines[0].ProductId, fixture.WarehouseId, 2, 3);
        var before = (await db.QueryAsync<Migration>("SELECT Version,Name,Checksum FROM dbo.SchemaMigration ORDER BY Version")).ToArray();
        var result = await ShopSchemaMigrator.EnsureAsync(db, Ct);
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 8).ToArray(), result.AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        var after = (await db.QueryAsync<Migration>("SELECT Version,Name,Checksum FROM dbo.SchemaMigration ORDER BY Version")).ToArray();
        CollectionAssert.AreEqual(before, after.Take(7).ToArray());
        Assert.AreEqual("0008_StocktakeTransfer.sql", after[7].Name);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
        Assert.AreEqual(6m, await db.ExecuteScalarAsync<decimal>("SELECT sum(Amount) FROM dbo.InventoryLedger"));
        Assert.AreEqual(6m, await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance"));
        TestContext.WriteLine($"Before: {JsonSerializer.Serialize(before)}");
        TestContext.WriteLine($"After: {JsonSerializer.Serialize(after)}");
    });

    [TestMethod]
    public Task StocktakePostsGainsAndLossesOnceAndRejectsAStaleCount() => WithApiAsync(async (db, client, fixture) =>
    {
        await db.ExecuteAsync("UPDATE dbo.Product SET TrackInventory=true");
        var a = fixture.Lines[0].ProductId;
        var b = fixture.Lines[1].ProductId;
        var warehouse = fixture.WarehouseId;
        await ChangeStockAsync(db, a, warehouse, 5, 2);
        await ChangeStockAsync(db, b, warehouse, 4, 3);
        var input = new ShopStocktakeCreateRequest(Guid.NewGuid(), warehouse, [new(a, 7), new(b, 1)]);
        var draft = await ReadAsync<ShopStocktakeDocument>(client, HttpMethod.Post, Stocktakes, input);
        Assert.AreEqual(0, draft.Status);
        CollectionAssert.AreEqual(new[] { 2m, -3m }, draft.Lines.Select(line => line.Difference).ToArray());
        Assert.AreEqual(draft.Id, (await ReadAsync<ShopStocktakeDocument>(client, HttpMethod.Post, Stocktakes, input)).Id);
        await ErrorAsync(client, HttpMethod.Post, Stocktakes, 409, "duplicate_request", input with { Lines = [new(a, 5)] });
        var path = $"{Stocktakes}/{draft.Id}/post";
        await ErrorAsync(client, HttpMethod.Post, path, 403, "forbidden", key: "viewer", actor: Viewer);
        var posted = await ReadAsync<ShopStocktakeDocument>(client, HttpMethod.Post, path, key: "count");
        Assert.AreEqual(1, posted.Status);
        Assert.IsTrue(posted.Lines.All(line => line.LedgerId is not null));
        Assert.AreEqual(posted.Lines[0].LedgerId,
            (await ReadAsync<ShopStocktakeDocument>(client, HttpMethod.Post, path, key: "count")).Lines[0].LedgerId);
        var movements = (await db.QueryAsync<StockChange>("""
            SELECT Quantity,Amount,IdempotencyKey FROM dbo.InventoryLedger WHERE SourceType='Stocktake' ORDER BY ProductId
            """)).ToArray();
        CollectionAssert.AreEqual(new[] { 2m, -3m }, movements.Select(row => row.Quantity).ToArray());
        CollectionAssert.AreEqual(new[] { 4m, -9m }, movements.Select(row => row.Amount).ToArray());
        Assert.AreEqual($"Stocktake:{draft.StocktakeKey:D}:{draft.Lines[0].LineKey:D}", movements[0].IdempotencyKey);
        CollectionAssert.AreEqual(new[] { 7m, 1m },
            (await db.QueryAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance ORDER BY ProductId")).ToArray());
        CollectionAssert.AreEqual(new[] { 14m, 3m },
            (await db.QueryAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance ORDER BY ProductId")).ToArray());

        var unchanged = await ReadAsync<ShopStocktakeDocument>(client, HttpMethod.Post, Stocktakes,
            input with { StocktakeKey = Guid.NewGuid(), Lines = [new(a, 7)] });
        var noMovement = await ReadAsync<ShopStocktakeDocument>(client, HttpMethod.Post, $"{Stocktakes}/{unchanged.Id}/post", key: "unchanged");
        Assert.IsNull(noMovement.Lines.Single().LedgerId);
        var stale = await ReadAsync<ShopStocktakeDocument>(client, HttpMethod.Post, Stocktakes,
            input with { StocktakeKey = Guid.NewGuid(), Lines = [new(a, 8)] });
        await ChangeStockAsync(db, a, warehouse, 1, 2);
        await ChangeStockAsync(db, a, warehouse, -1, null);
        await ErrorAsync(client, HttpMethod.Post, $"{Stocktakes}/{stale.Id}/post", 409, "stocktake_stale", key: "stale");
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE SourceType='Stocktake'"));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='Stocktake' AND Action='Post'"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable"));
        TestContext.WriteLine($"Stocktake: {JsonSerializer.Serialize(posted)}");
        await AssertBusinessVoucherAsync(db, client, "Stocktake", draft.StocktakeKey,
            [new("1405", 4m, ProductId: a, WarehouseId: warehouse), new("1901", -4m, ProductId: a, WarehouseId: warehouse),
             new("1405", -9m, ProductId: b, WarehouseId: warehouse), new("1901", 9m, ProductId: b, WarehouseId: warehouse)]);
    });

    [TestMethod]
    public Task TransferConservesRoundedValueAndRollsBackWhenIncomingLegFails() => WithApiAsync(async (db, client, fixture) =>
    {
        await db.ExecuteAsync("UPDATE dbo.Product SET TrackInventory=true");
        var product = fixture.Lines[0].ProductId;
        var source = fixture.WarehouseId;
        var target = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Warehouse(Code,Name) VALUES('DEST','Destination') RETURNING Id");
        await ChangeStockAsync(db, product, source, 1.5m, 0.3333m);
        var input = new ShopStockTransferCreateRequest(Guid.NewGuid(), source, target, [new(product, 0.5m)]);
        await ErrorAsync(client, HttpMethod.Post, Transfers, 400, "validation_error", input with { ToWarehouseId = source });
        var draft = await ReadAsync<ShopStockTransferDocument>(client, HttpMethod.Post, Transfers, input);
        Assert.AreEqual(draft.Id, (await ReadAsync<ShopStockTransferDocument>(client, HttpMethod.Post, Transfers, input)).Id);
        var path = $"{Transfers}/{draft.Id}/post";
        var excessive = await ReadAsync<ShopStockTransferDocument>(client, HttpMethod.Post, Transfers,
            input with { StockTransferKey = Guid.NewGuid(), Lines = [new(product, 2)] });
        await ErrorAsync(client, HttpMethod.Post, $"{Transfers}/{excessive.Id}/post", 409, "insufficient_stock", key: "too-much");
        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.fail_transfer_in() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.SourceType='TransferIn' THEN
                    RAISE EXCEPTION 'fixture incoming leg failure' USING ERRCODE='22003';
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER fail_transfer_in BEFORE INSERT ON dbo.InventoryLedger
            FOR EACH ROW EXECUTE FUNCTION dbo.fail_transfer_in();
            """);
        await ErrorAsync(client, HttpMethod.Post, path, 409, "inventory_conflict", key: "transfer");
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(1.5m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT Status::int FROM dbo.StockTransfer WHERE Id=@Id", new { draft.Id }));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOperationRequest WHERE Operation='StockTransferPost'"));
        await db.ExecuteAsync("DROP TRIGGER fail_transfer_in ON dbo.InventoryLedger");
        var posted = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            ReadAsync<ShopStockTransferDocument>(client, HttpMethod.Post, path, key: "transfer")));
        Assert.IsTrue(posted.All(row => row.Lines.Single().OutLedgerId == posted[0].Lines.Single().OutLedgerId));
        var line = posted[0].Lines.Single();
        Assert.AreEqual(0.3333m, line.UnitCost);
        Assert.AreEqual(0.1667m, line.Amount);
        var tail = await ReadAsync<ShopStockTransferDocument>(client, HttpMethod.Post, Transfers,
            input with { StockTransferKey = Guid.NewGuid(), Lines = [new(product, 1)] });
        var final = await ReadAsync<ShopStockTransferDocument>(client, HttpMethod.Post, $"{Transfers}/{tail.Id}/post", key: "tail");
        Assert.AreEqual(0.3333m, final.Lines.Single().Amount);
        var movements = (await db.QueryAsync<StockChange>("""
            SELECT Quantity,Amount,IdempotencyKey FROM dbo.InventoryLedger WHERE SourceType IN ('TransferOut','TransferIn') ORDER BY Id
            """)).ToArray();
        CollectionAssert.AreEqual(new[] { -0.1667m, 0.1667m, -0.3333m, 0.3333m }, movements.Select(row => row.Amount).ToArray());
        Assert.AreEqual(0m, movements.Sum(row => row.Quantity));
        Assert.AreEqual($"TransferIn:{draft.StockTransferKey:D}:{line.LineKey:D}", movements[1].IdempotencyKey);
        Assert.AreEqual(1.5m, await db.ExecuteScalarAsync<decimal>("SELECT sum(QuantityOnHand) FROM dbo.InventoryBalance"));
        Assert.AreEqual(0.5m, await db.ExecuteScalarAsync<decimal>("SELECT sum(InventoryAmount) FROM dbo.InventoryBalance"));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance WHERE WarehouseId=@source", new { source }));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable"));
        TestContext.WriteLine($"Transfer ledger: {JsonSerializer.Serialize(movements)}");
        await AssertBusinessVoucherAsync(db, client, "StockTransfer", draft.StockTransferKey,
            [new("1405", -0.1667m, ProductId: product, WarehouseId: source), new("1409", 0.1667m, ProductId: product, WarehouseId: source),
             new("1405", 0.1667m, ProductId: product, WarehouseId: target), new("1409", -0.1667m, ProductId: product, WarehouseId: target)]);
    });

    [TestMethod]
    public Task InventoryReportsReconcileQuantityAmountLowStockAndFifoLayers() => WithApiAsync(async (db, client, fixture) =>
    {
        await db.ExecuteAsync("UPDATE dbo.Product SET TrackInventory=true");
        var product = fixture.Lines[0].ProductId;
        var other = fixture.Lines[1].ProductId;
        var warehouse = fixture.WarehouseId;
        await ChangeStockAsync(db, product, warehouse, 10, 2);
        var order = await ApproveReceiptOrderAsync(client, fixture with { Lines = [new(product, 4, 3, 0)] });
        var receipt = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptCreatePath(order.Id),
            new ShopGoodsReceiptCreateRequest(Guid.NewGuid(), [new(order.Lines.Single().Id, 4, "BATCH-02")]));
        await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(receipt.Id), key: "report-gr");
        await ChangeStockAsync(db, product, warehouse, -6, null);
        await ChangeStockAsync(db, other, warehouse, 2, 1);
        await db.ExecuteAsync("""
            UPDATE dbo.InventoryLedger SET OccurredOnUtc=CASE
                WHEN SourceType='PurchaseReceipt' THEN '2026-02-10T00:00:00Z'::timestamptz
                WHEN Quantity<0 THEN '2026-02-15T00:00:00Z'::timestamptz
                ELSE '2026-01-01T00:00:00Z'::timestamptz END;
            UPDATE dbo.InventoryBalance SET ReorderPoint=CASE WHEN ProductId=@product THEN 9 ELSE 2 END;
            UPDATE dbo.ShopInstance SET WriteMode=2;
            """, new { product });

        await ReadAsync<ShopInventoryReportPage<ShopStockSummaryRow>>(client, HttpMethod.Get, $"{Reports}/stock-summary", actor: Viewer);
        await ReadAsync<ShopInventoryReportPage<ShopStockMovementRow>>(client, HttpMethod.Get, $"{Reports}/movement", actor: Viewer);
        await ReadAsync<ShopInventoryReportPage<ShopLowStockRow>>(client, HttpMethod.Get, $"{Reports}/low-stock", actor: Viewer);
        await ReadAsync<ShopInventoryReportPage<ShopStockAgeRow>>(client, HttpMethod.Get, $"{Reports}/age", actor: Viewer);

        var filter = $"warehouseId={warehouse}&productId={product}";
        var range = "from=2026-02-01&to=2026-03-01";
        var summary = (await ReadAsync<ShopInventoryReportPage<ShopStockSummaryRow>>(client, HttpMethod.Get,
            $"{Reports}/stock-summary?{filter}&{range}", actor: Viewer)).Data.Single();
        Assert.AreEqual(10m, summary.OpeningQuantity);
        Assert.AreEqual(4m, summary.InQuantity);
        Assert.AreEqual(6m, summary.OutQuantity);
        Assert.AreEqual(8m, summary.ClosingQuantity);
        Assert.AreEqual(20m, summary.OpeningAmount);
        Assert.AreEqual(12m, summary.InAmount);
        Assert.AreEqual(13.7143m, summary.OutAmount);
        Assert.AreEqual(summary.OpeningAmount + summary.InAmount - summary.OutAmount, summary.ClosingAmount);
        Assert.AreEqual(await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance WHERE ProductId=@product", new { product }),
            summary.ClosingAmount);
        var movement = (await ReadAsync<ShopInventoryReportPage<ShopStockMovementRow>>(client, HttpMethod.Get,
            $"{Reports}/movement?{filter}&{range}&sourceType=PurchaseReceipt", actor: Viewer)).Data.Single();
        Assert.AreEqual(4m, movement.InQuantity);
        Assert.AreEqual(12m, movement.InAmount);
        Assert.AreEqual(1L, movement.Entries);
        var low = (await ReadAsync<ShopInventoryReportPage<ShopLowStockRow>>(client, HttpMethod.Get,
            $"{Reports}/low-stock?warehouseId={warehouse}", actor: Viewer)).Data.Single();
        Assert.AreEqual(product, low.ProductId);
        Assert.AreEqual(8m, low.QuantityAvailable);
        var age = await ReadAsync<ShopInventoryReportPage<ShopStockAgeRow>>(client, HttpMethod.Get,
            $"{Reports}/age?{filter}&asOf=2026-03-01&pageSize=1", actor: Viewer);
        Assert.IsTrue(age.HasMore);
        Assert.IsTrue(age.Basis.Contains("FIFO", StringComparison.Ordinal));
        Assert.AreEqual("31-60", age.Data.Single().AgeBucket);
        Assert.AreEqual(4m, age.Data.Single().RemainingQuantity);
        var later = await ReadAsync<ShopInventoryReportPage<ShopStockAgeRow>>(client, HttpMethod.Get,
            $"{Reports}/age?{filter}&asOf=2026-03-01&ageBucket=0-30", actor: Viewer);
        Assert.IsFalse(later.HasMore);
        Assert.AreEqual("BATCH-02", later.Data.Single().BatchNo);
        Assert.AreEqual(4m, later.Data.Single().RemainingQuantity);
        Assert.AreEqual(summary.ClosingQuantity, age.Data.Single().RemainingQuantity + later.Data.Single().RemainingQuantity);
        await ErrorAsync(client, HttpMethod.Get, $"{Reports}/age?pageSize=101", 400, "validation_error");
        await ErrorAsync(client, HttpMethod.Get, $"{Reports}/stock-summary?from=2026-03-01&to=2026-02-01", 400, "validation_error");
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false");
        await ErrorAsync(client, HttpMethod.Get, $"{Reports}/movement", 409, "inventory_not_enabled", actor: Viewer);
        TestContext.WriteLine($"Summary: {JsonSerializer.Serialize(summary)}");
        TestContext.WriteLine($"FIFO layers: {JsonSerializer.Serialize(age.Data.Concat(later.Data))}");
    });

    private static Task ChangeStockAsync(NpgsqlConnection db, long product, long warehouse, decimal quantity, decimal? cost) =>
        db.ExecuteAsync("""
            SELECT * FROM dbo.inventory_post(@product,@warehouse,@quantity,@cost,'Adjustment',
                gen_random_uuid(),NULL,@key,NULL,NULL)
            """, new { product, warehouse, quantity, cost, key = Guid.NewGuid().ToString("D") });

    private sealed record StockChange(decimal Quantity, decimal Amount, string IdempotencyKey);
}

