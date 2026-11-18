using System.Net;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task PurchaseReturnsUpgradeSixToSevenAndPreserveReceiptAndPayable() => WithDatabaseAsync(async db =>
    {
        await ApplyThroughAsync(db, 6);
        await SeedShopAsync(db, 1, Guid.NewGuid(), Owner);
        var input = await SeedPurchaseAsync(db);
        var receiptKey = Guid.NewGuid();
        await db.ExecuteAsync("""
            WITH po AS (
                INSERT INTO dbo.PurchaseOrder(PurchaseOrderKey,OrderNumber,SupplierId,WarehouseId,Status,
                    OrderDate,Subtotal,TaxAmount,TotalAmount,CreatedBy)
                VALUES(@PurchaseOrderKey,'FIXTURE-PO',@SupplierId,@WarehouseId,4,'2026-11-10',100,13,113,@owner) RETURNING Id
            )
            INSERT INTO dbo.GoodsReceipt(GoodsReceiptKey,ReceiptNumber,PurchaseOrderId,SupplierId,WarehouseId,Status,
                ReceivedOnUtc,Subtotal,TaxAmount,TotalAmount,CreatedBy)
            SELECT @receiptKey,'FIXTURE-GR',Id,@SupplierId,@WarehouseId,1,CURRENT_TIMESTAMP,100,13,113,@owner FROM po;
            INSERT INTO dbo.AccountsPayable(SourceType,SourceId,SupplierId,Amount,SettledAmount,DueDate)
            VALUES('GoodsReceipt',@receiptKey,@SupplierId,113,10,'2026-11-10');
            """, new { input.PurchaseOrderKey, input.SupplierId, input.WarehouseId, receiptKey, owner = Owner });
        var before = (await db.QueryAsync<Migration>("SELECT Version,Name,Checksum FROM dbo.SchemaMigration ORDER BY Version")).ToArray();
        var applied = await ShopSchemaMigrator.EnsureAsync(db, Ct);
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 7).ToArray(), applied.AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        var after = (await db.QueryAsync<Migration>("SELECT Version,Name,Checksum FROM dbo.SchemaMigration ORDER BY Version")).ToArray();
        CollectionAssert.AreEqual(before, after.Take(6).ToArray());
        Assert.AreEqual("0007_PurchaseReturns.sql", after[6].Name);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
        Assert.AreEqual(113m, await db.ExecuteScalarAsync<decimal>("SELECT TotalAmount FROM dbo.GoodsReceipt WHERE GoodsReceiptKey=@receiptKey", new { receiptKey }));
        Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("SELECT SettledAmount FROM dbo.AccountsPayable WHERE SourceId=@receiptKey", new { receiptKey }));
        TestContext.WriteLine($"Before: {JsonSerializer.Serialize(before)}");
        TestContext.WriteLine($"After: {JsonSerializer.Serialize(after)}");
    });

    [TestMethod]
    public Task PurchaseReturnUsesOriginalCostAndAppendsCreditWithoutReopeningPurchase() => WithApiAsync(async (db, client, input) =>
    {
        var order = await ApproveReceiptOrderAsync(client, input with
        {
            Lines = [new(input.Lines[0].ProductId, 10, 11.3m, 0.13m)]
        });
        var receipt = await ReceiveAsync(client, order, 10, "full");
        var line = receipt.Lines.Single();
        await AdjustReturnStockAsync(db, receipt, 5, 20);
        await db.ExecuteAsync("UPDATE dbo.CatalogSupplier SET PaymentTermsDays=15; UPDATE dbo.AccountsPayable SET SettledAmount=12");
        var create = new ShopPurchaseReturnCreateRequest(Guid.NewGuid(), [new(line.Id, 3)],
            new DateTimeOffset(2026, 11, 11, 2, 0, 0, TimeSpan.FromHours(8)), receipt.SupplierId);
        var draft = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnCreatePath(receipt.Id), create);
        Assert.AreEqual("PR2026110001", draft.ReturnNumber);
        Assert.AreEqual(0, draft.Status);
        Assert.AreEqual(Owner, draft.CreatedBy);
        Assert.IsNull(draft.Payable);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE SourceType='PurchaseReturn'"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable"));
        var replay = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnCreatePath(receipt.Id), create);
        Assert.AreEqual(draft.Id, replay.Id);
        await ErrorAsync(client, HttpMethod.Post, ReturnCreatePath(receipt.Id), 409, "duplicate_request",
            create with { Lines = [new(line.Id, 2)] });

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnPostPath(draft.Id), key: "return-post")));
        var posted = results[0];
        Assert.AreEqual(1, posted.Status);
        Assert.AreEqual(30m, posted.Subtotal);
        Assert.AreEqual(3.9m, posted.TaxAmount);
        Assert.AreEqual(33.9m, posted.TotalAmount);
        Assert.AreEqual(receipt.Payable!.PayableKey, posted.OriginalPayableKey);
        Assert.IsNotNull(posted.Payable);
        Assert.AreEqual(-33.9m, posted.Payable.Amount);
        Assert.AreEqual(0m, posted.Payable.SettledAmount);
        Assert.AreEqual(new DateOnly(2026, 11, 25), posted.Payable.DueDate);
        Assert.IsTrue(results.All(result => result.Payable?.PayableKey == posted.Payable.PayableKey));
        await ErrorAsync(client, HttpMethod.Post, ReturnPostPath(draft.Id), 409, "invalid_status", key: "different-key");
        var ledger = await db.QuerySingleAsync<ReceiptLedger>("""
            SELECT Quantity,UnitCost,Amount,SourceId,SourceLineId,IdempotencyKey,OperatorId
            FROM dbo.InventoryLedger WHERE SourceType='PurchaseReturn'
            """);
        Assert.AreEqual(-3m, ledger.Quantity);
        Assert.AreEqual(10m, ledger.UnitCost);
        Assert.AreEqual(-30m, ledger.Amount);
        Assert.AreEqual(posted.PurchaseReturnKey, ledger.SourceId);
        Assert.AreEqual(posted.Lines.Single().LineKey, ledger.SourceLineId);
        Assert.AreEqual($"PurchaseReturn:{ledger.SourceId:D}:{ledger.SourceLineId:D}", ledger.IdempotencyKey);
        Assert.AreEqual(Owner, ledger.OperatorId);
        Assert.AreEqual(12m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance"));
        Assert.AreEqual(170m, await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance"));
        Assert.AreEqual(12m, await db.ExecuteScalarAsync<decimal>("SELECT SettledAmount FROM dbo.AccountsPayable WHERE SourceType='GoodsReceipt'"));
        Assert.AreEqual(113m, await db.ExecuteScalarAsync<decimal>("SELECT Amount FROM dbo.AccountsPayable WHERE SourceType='GoodsReceipt'"));
        Assert.AreEqual(-33.9m, await db.ExecuteScalarAsync<decimal>("SELECT Amount FROM dbo.AccountsPayable WHERE SourceType='PurchaseReturn'"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable WHERE SourceType='PurchaseReturn'"));
        Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("SELECT ReceivedQuantity FROM dbo.PurchaseOrderLine"));
        Assert.AreEqual(receipt.PurchaseOrderRowVersion, await db.ExecuteScalarAsync<long>("SELECT RowVersion FROM dbo.PurchaseOrder WHERE Status=4"));
        await ErrorAsync(client, HttpMethod.Post, ReceiptCreatePath(order.Id), 409, "invalid_status",
            new ShopGoodsReceiptCreateRequest(Guid.NewGuid(), [new(order.Lines.Single().Id, 1)]));
        var audit = await db.QuerySingleAsync<string>("""
            SELECT jsonb_build_object('operator',OperatorId,'before',BeforeJson,'after',AfterJson)::text
            FROM dbo.DocumentAudit WHERE EntityType='PurchaseReturn' AND Action='Post' AND OperatorId=@owner
            """, new { owner = Owner });
        TestContext.WriteLine($"Return: {JsonSerializer.Serialize(posted)}");
        TestContext.WriteLine($"Inventory: {JsonSerializer.Serialize(ledger)}");
        TestContext.WriteLine($"Audit: {audit}");
        await AssertBusinessVoucherAsync(db, client, "PurchaseReturn", posted.PurchaseReturnKey,
            [new("1405", -30m, receipt.SupplierId, ProductId: line.ProductId, WarehouseId: receipt.WarehouseId),
             new("222102", -3.9m, receipt.SupplierId), new("220201", 33.9m, receipt.SupplierId)]);
    });

    [TestMethod]
    public Task PurchaseReturnValidatesReceiptSupplierGatesAndConcurrentQuantity() => WithApiAsync(async (db, client, input) =>
    {
        var order = await ApproveReceiptOrderAsync(client, input with
        {
            Lines = [new(input.Lines[0].ProductId, 11, 11.3m, 0.13m)]
        });
        var receipt = await ReceiveAsync(client, order, 10, "first");
        var other = await ReceiveAsync(client, order, 1, "other");
        var line = receipt.Lines.Single();
        var create = new ShopPurchaseReturnCreateRequest(Guid.NewGuid(), [new(line.Id, 7)]);
        var path = ReturnCreatePath(receipt.Id);
        await ErrorAsync(client, HttpMethod.Post, path, 403, "forbidden", create, actor: Viewer);
        await ErrorAsync(client, HttpMethod.Post, path, 409, "supplier_mismatch", create with { SupplierId = receipt.SupplierId + 1 });
        await ErrorAsync(client, HttpMethod.Post, path, 409, "receipt_line_mismatch", create with { Lines = [new(other.Lines.Single().Id, 1)] });
        await ErrorAsync(client, HttpMethod.Post, path, 409, "over_return", create with { Lines = [new(line.Id, 11)] });
        var first = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, path, create);
        var second = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, path, create with { PurchaseReturnKey = Guid.NewGuid() });
        await ErrorAsync(client, HttpMethod.Post, ReturnPostPath(first.Id), 403, "forbidden", key: "viewer", actor: Viewer);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false");
        await ErrorAsync(client, HttpMethod.Post, ReturnPostPath(first.Id), 409, "inventory_not_enabled", key: "gated");
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=true");
        foreach (var mode in new[] { 1, 2 })
        {
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=@mode", new { mode });
            await ErrorAsync(client, HttpMethod.Post, ReturnPostPath(first.Id), 423, "shop_write_paused", key: "gated");
        }
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0");
        var responses = await Task.WhenAll(
            SendAsync(client, HttpMethod.Post, ReturnPostPath(first.Id), null, "first-return", Owner),
            SendAsync(client, HttpMethod.Post, ReturnPostPath(second.Id), null, "second-return", Owner));
        using var responseA = responses[0];
        using var responseB = responses[1];
        CollectionAssert.AreEquivalent(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict },
            responses.Select(response => response.StatusCode).ToArray());
        var rejected = responses.Single(response => response.StatusCode == HttpStatusCode.Conflict);
        using var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(Ct));
        Assert.AreEqual("over_return", problem.RootElement.GetProperty("type").GetString());
        Assert.AreEqual(4m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE SourceType='PurchaseReturn'"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable WHERE SourceType='PurchaseReturn'"));
    });

    [TestMethod]
    public Task PurchaseReturnRejectsInsufficientStockAndCostAndRollsBackLateFailure() => WithApiAsync(async (db, client, input) =>
    {
        var order = await ApproveReceiptOrderAsync(client, input with { Lines = [new(input.Lines[0].ProductId, 10, 10, 0)] });
        var receipt = await ReceiveAsync(client, order, 10, "rollback");
        var draft = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnCreatePath(receipt.Id),
            new ShopPurchaseReturnCreateRequest(Guid.NewGuid(), [new(receipt.Lines.Single().Id, 7)]));
        await AdjustReturnStockAsync(db, receipt, 10, 0);
        await AdjustReturnStockAsync(db, receipt, -10, null);
        await ErrorAsync(client, HttpMethod.Post, ReturnPostPath(draft.Id), 409, "inventory_value_conflict", key: "retry-return");
        await AdjustReturnStockAsync(db, receipt, -4, null);
        await ErrorAsync(client, HttpMethod.Post, ReturnPostPath(draft.Id), 409, "insufficient_stock", key: "retry-return");
        await AdjustReturnStockAsync(db, receipt, 4, 20);
        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.fail_purchase_return_audit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.EntityType='PurchaseReturn' AND NEW.Action='Post' THEN
                    RAISE EXCEPTION 'fixture after ledger and credit' USING ERRCODE='22003';
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER fail_purchase_return_audit BEFORE INSERT ON dbo.DocumentAudit
            FOR EACH ROW EXECUTE FUNCTION dbo.fail_purchase_return_audit();
            """);
        await ErrorAsync(client, HttpMethod.Post, ReturnPostPath(draft.Id), 409, "inventory_value_conflict", key: "retry-return");
        Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance"));
        Assert.AreEqual(110m, await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE SourceType='PurchaseReturn'"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable WHERE SourceType='PurchaseReturn'"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOperationRequest WHERE Operation='PurchaseReturnPost'"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT Status::int FROM dbo.PurchaseReturn"));
        await db.ExecuteAsync("DROP TRIGGER fail_purchase_return_audit ON dbo.DocumentAudit");
        var posted = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnPostPath(draft.Id), key: "retry-return");
        Assert.AreEqual(1, posted.Status);
        Assert.AreEqual(3m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance"));
        Assert.AreEqual(40m, await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance"));
        TestContext.WriteLine("Insufficient cost and quantity were rejected. Injected audit failure rolled back stock, credit, state and request; same key retry succeeded.");
    });

    [TestMethod]
    public Task PurchaseReturnSplitsOriginalRoundingTailAndClosesZeroBalance() => WithApiAsync(async (db, client, input) =>
    {
        var order = await ApproveReceiptOrderAsync(client, input with { Lines = [new(input.Lines[0].ProductId, 1.5m, 0.3333m, 0)] });
        var receipt = await ReceiveAsync(client, order, 1.5m, "tail-receipt");
        for (var index = 0; index < 3; index++)
        {
            var draft = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnCreatePath(receipt.Id),
                new ShopPurchaseReturnCreateRequest(Guid.NewGuid(), [new(receipt.Lines.Single().Id, 0.5m)]));
            await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnPostPath(draft.Id), key: $"tail-{index}");
        }
        var entries = (await db.QueryAsync<decimal>(
            "SELECT Amount FROM dbo.InventoryLedger WHERE SourceType='PurchaseReturn' ORDER BY Id")).ToArray();
        CollectionAssert.AreEqual(new[] { -0.1667m, -0.1666m, -0.1667m }, entries);
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance"));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance"));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT sum(Amount) FROM dbo.AccountsPayable"));
    });

    private async Task<ShopGoodsReceipt> ReceiveAsync(HttpClient client, ShopPurchaseOrder order, decimal quantity, string key)
    {
        var draft = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptCreatePath(order.Id),
            new ShopGoodsReceiptCreateRequest(Guid.NewGuid(), [new(order.Lines.Single().Id, quantity)]));
        return await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(draft.Id), key: key);
    }

    private static Task AdjustReturnStockAsync(NpgsqlConnection db, ShopGoodsReceipt receipt, decimal quantity, decimal? cost) =>
        db.ExecuteAsync("""
            SELECT * FROM dbo.inventory_post(@ProductId,@WarehouseId,@quantity,@cost,'Adjustment',
                gen_random_uuid(),NULL,@key,NULL,NULL)
            """, new { receipt.Lines.Single().ProductId, receipt.WarehouseId, quantity, cost, key = Guid.NewGuid().ToString("D") });

    private static string ReturnCreatePath(long receiptId) => $"/api/shop/purchase-receipts/{receiptId}/returns";
    private static string ReturnPostPath(long id) => $"/api/shop/purchase-returns/{id}/post";
}

