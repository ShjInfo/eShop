using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task ReceiptsUpgradeFiveToSixAndPreserveExistingPurchase() => WithDatabaseAsync(async db =>
    {
        await ApplyThroughAsync(db, 5);

        await SeedShopAsync(db, 1, Guid.NewGuid(), Owner);
        var input = await SeedPurchaseAsync(db);
        var purchaseId = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.PurchaseOrder(PurchaseOrderKey,OrderNumber,SupplierId,WarehouseId,Status,
                OrderDate,Subtotal,TaxAmount,TotalAmount,CreatedBy)
            VALUES(@PurchaseOrderKey,'FIXTURE-PO',@SupplierId,@WarehouseId,2,'2026-11-10',100,13,113,@owner) RETURNING Id
            """, new { input.PurchaseOrderKey, input.SupplierId, input.WarehouseId, owner = Owner });
        await db.ExecuteAsync("""
            INSERT INTO dbo.PurchaseOrderLine(PurchaseOrderId,ProductId,ProductName,Quantity,UnitPrice,TaxRate,
                                             TaxAmount,DiscountAmount,LineAmount)
            VALUES(@purchaseId,@ProductId,'Fixture A',10,11.3,0.13,13,0,113)
            """, new { purchaseId, input.Lines[0].ProductId });
        var before = (await db.QueryAsync<Migration>("SELECT Version,Name,Checksum FROM dbo.SchemaMigration ORDER BY Version")).ToArray();
        var applied = await ShopSchemaMigrator.EnsureAsync(db, Ct);
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 6).ToArray(), applied.AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        var after = (await db.QueryAsync<Migration>("SELECT Version,Name,Checksum FROM dbo.SchemaMigration ORDER BY Version")).ToArray();
        CollectionAssert.AreEqual(before, after.Take(5).ToArray());
        Assert.AreEqual("0006_ReceiptsPayables.sql", after[5].Name);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
        Assert.AreEqual(113m, await db.ExecuteScalarAsync<decimal>("SELECT TotalAmount FROM dbo.PurchaseOrder WHERE Id=@purchaseId", new { purchaseId }));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT ReceivedQuantity FROM dbo.PurchaseOrderLine WHERE PurchaseOrderId=@purchaseId", new { purchaseId }));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.GoodsReceipt"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable"));
        TestContext.WriteLine($"Before: {JsonSerializer.Serialize(before)}");
        TestContext.WriteLine($"After: {JsonSerializer.Serialize(after)}");
    });

    [TestMethod]
    public Task ReceiptsPostFourThenSixWithIdempotentInventoryAndPayable() => WithApiAsync(async (db, client, input) =>
    {
        var order = await ApproveReceiptOrderAsync(client, input with
        {
            Lines = [new(input.Lines[0].ProductId, 10, 11.3m, 0.13m)]
        });
        await db.ExecuteAsync("UPDATE dbo.Product SET TrackInventory=true");
        var path = ReceiptCreatePath(order.Id);
        var line = order.Lines.Single();
        var firstInput = new ShopGoodsReceiptCreateRequest(Guid.NewGuid(),
            [new(line.Id, 4, "TEST-BATCH", new DateOnly(2026, 10, 1), new DateOnly(2027, 10, 1))],
            new DateTimeOffset(2026, 11, 11, 2, 30, 0, TimeSpan.FromHours(8)));
        var firstDraft = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, path, firstInput);
        Assert.AreEqual("GR2026110001", firstDraft.ReceiptNumber);
        Assert.AreEqual(0, firstDraft.Status);
        Assert.AreEqual(Owner, firstDraft.CreatedBy);
        Assert.AreEqual("TEST-BATCH", firstDraft.Lines.Single().BatchNo);
        Assert.AreEqual(firstInput.Lines.Single().ProductionDate, firstDraft.Lines.Single().ProductionDate);
        Assert.AreEqual(firstInput.Lines.Single().ExpiryDate, firstDraft.Lines.Single().ExpiryDate);
        Assert.IsNull(firstDraft.Payable);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable"));
        await ErrorAsync(client, HttpMethod.Post, path, 409, "duplicate_request",
            firstInput with { Lines = [new(line.Id, 3)] });
        var first = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(firstDraft.Id), key: "post-first");
        Assert.AreEqual(3, first.PurchaseOrderStatus);
        Assert.AreEqual(order.RowVersion + 1, first.PurchaseOrderRowVersion);
        Assert.AreEqual(4m, await db.ExecuteScalarAsync<decimal>("SELECT ReceivedQuantity FROM dbo.PurchaseOrderLine"));
        Assert.AreEqual(40m, first.Subtotal);
        Assert.AreEqual(5.2m, first.TaxAmount);
        Assert.AreEqual(45.2m, first.TotalAmount);
        Assert.AreEqual(10m, first.Lines.Single().UnitCost);
        Assert.IsNotNull(first.Payable);
        Assert.AreEqual(new DateOnly(2026, 11, 10), first.Payable.DueDate);
        Assert.AreEqual(first.TotalAmount, first.Payable.Amount);
        Assert.AreEqual(first.GoodsReceiptKey, (await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post,
            ReceiptPostPath(first.Id), key: "post-first")).GoodsReceiptKey);
        await AssertBusinessVoucherAsync(db, client, "GoodsReceipt", first.GoodsReceiptKey,
            [new("1405", 40m, first.SupplierId, ProductId: line.ProductId, WarehouseId: first.WarehouseId),
             new("222102", 5.2m, first.SupplierId), new("220201", -45.2m, first.SupplierId)]);

        await db.ExecuteAsync("UPDATE dbo.CatalogSupplier SET PaymentTermsDays=30");
        var secondInput = firstInput with { GoodsReceiptKey = Guid.NewGuid(), Lines = [new(line.Id, 6)] };
        var drafts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, path, secondInput)));
        var secondDraft = drafts[0];
        Assert.AreEqual(1, drafts.Select(draft => draft.Id).Distinct().Count());
        await ErrorAsync(client, HttpMethod.Post, ReceiptPostPath(secondDraft.Id), 409, "duplicate_request", key: "post-first");
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(secondDraft.Id), key: "post-second")));
        var second = results[0];
        Assert.AreEqual(4, second.PurchaseOrderStatus);
        Assert.AreEqual(1, second.Status);
        Assert.AreEqual(order.RowVersion + 2, second.PurchaseOrderRowVersion);
        Assert.AreEqual(60m, second.Subtotal);
        Assert.AreEqual(7.8m, second.TaxAmount);
        Assert.AreEqual(67.8m, second.TotalAmount);
        Assert.IsNotNull(second.Payable);
        Assert.AreEqual(new DateOnly(2026, 12, 10), second.Payable.DueDate);
        Assert.AreEqual(second.TotalAmount, second.Payable.Amount);
        Assert.AreEqual(1, results.Select(receipt => receipt.Payable!.PayableKey).Distinct().Count());
        Assert.AreEqual(0, (await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, path, secondInput)).Status);
        await ErrorAsync(client, HttpMethod.Post, ReceiptPostPath(second.Id), 409, "invalid_status", key: "another-key");
        var stored = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Get, $"{Root}/{order.Id}");
        Assert.AreEqual(10m, stored.Lines.Single().ReceivedQuantity);
        var ledger = (await db.QueryAsync<ReceiptLedger>("""
            SELECT Quantity,UnitCost,Amount,SourceId,SourceLineId,IdempotencyKey,OperatorId
            FROM dbo.InventoryLedger WHERE SourceType='PurchaseReceipt' ORDER BY Id
            """)).ToArray();
        Assert.HasCount(2, ledger);
        Assert.AreEqual(10m, ledger.Sum(row => row.Quantity));
        Assert.AreEqual(100m, ledger.Sum(row => row.Amount));
        Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance"));
        Assert.AreEqual(100m, await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance"));
        Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@ProductId", new { line.ProductId }));
        foreach (var (receipt, entry) in new[] { (first, ledger[0]), (second, ledger[1]) })
        {
            Assert.AreEqual(receipt.GoodsReceiptKey, entry.SourceId);
            Assert.AreEqual(receipt.Lines.Single().LineKey, entry.SourceLineId);
            Assert.AreEqual($"PurchaseReceipt:{entry.SourceId:D}:{entry.SourceLineId:D}", entry.IdempotencyKey);
            Assert.AreEqual(Owner, entry.OperatorId);
        }
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.GoodsReceipt"));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable WHERE SourceType='GoodsReceipt' AND CurrencyCode='CNY' AND Status=0 AND SettledAmount=0"));
        Assert.AreEqual(113m, await db.ExecuteScalarAsync<decimal>("SELECT sum(Amount) FROM dbo.AccountsPayable"));
        var audit = (await db.QueryAsync<string>("""
            SELECT jsonb_build_object('action',Action,'operator',OperatorId,'before',BeforeJson,'after',AfterJson)::text
            FROM dbo.DocumentAudit WHERE EntityType='GoodsReceipt' AND Action='Post' AND OperatorId=@owner ORDER BY Id
            """, new { owner = Owner })).ToArray();
        Assert.HasCount(2, audit);
        TestContext.WriteLine($"First posted: {JsonSerializer.Serialize(first)}");
        TestContext.WriteLine($"Second posted: {JsonSerializer.Serialize(second)}");
        TestContext.WriteLine($"Ledger: {JsonSerializer.Serialize(ledger)}");
        TestContext.WriteLine($"Audit: {string.Join(" | ", audit)}");
    });

    [TestMethod]
    public Task ReceiptPostsSerializeOverReceiptAndEnforceWriteGates() => WithApiAsync(async (db, client, input) =>
    {
        var request = input with { Lines = [new(input.Lines[0].ProductId, 10, 2, 0)] };
        var unapproved = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, request);
        var path = ReceiptCreatePath(unapproved.Id);
        var firstInput = new ShopGoodsReceiptCreateRequest(Guid.NewGuid(), [new(unapproved.Lines.Single().Id, 7)]);
        await ErrorAsync(client, HttpMethod.Post, path, 409, "invalid_status", firstInput);
        var order = await ApproveReceiptOrderAsync(client, request);
        await ErrorAsync(client, HttpMethod.Post, path, 403, "forbidden", firstInput, actor: Viewer);
        await ErrorAsync(client, HttpMethod.Post, path, 400, "validation_error",
            firstInput with { Lines = [new(long.MaxValue, 1)] });
        await ErrorAsync(client, HttpMethod.Post, path, 400, "validation_error",
            firstInput with { Lines = [new(order.Lines.Single().Id, 0.00001m)] });
        await ErrorAsync(client, HttpMethod.Post, path, 409, "over_receipt",
            firstInput with { Lines = [new(order.Lines.Single().Id, 11)] });
        var first = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, path, firstInput);
        var second = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, path,
            firstInput with { GoodsReceiptKey = Guid.NewGuid() });
        var postPath = ReceiptPostPath(first.Id);
        await ErrorAsync(client, HttpMethod.Post, postPath, 400, "validation_error");
        await ErrorAsync(client, HttpMethod.Post, postPath, 403, "forbidden", key: "viewer-post", actor: Viewer);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false");
        await ErrorAsync(client, HttpMethod.Post, path, 409, "inventory_not_enabled", firstInput);
        await ErrorAsync(client, HttpMethod.Post, postPath, 409, "inventory_not_enabled", key: "blocked");
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=true");
        foreach (var mode in new[] { 1, 2 })
        {
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=@mode", new { mode });
            await ErrorAsync(client, HttpMethod.Post, path, 423, "shop_write_paused", firstInput);
            await ErrorAsync(client, HttpMethod.Post, postPath, 423, "shop_write_paused", key: "blocked");
        }
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0; UPDATE dbo.Warehouse SET IsActive=false");
        await ErrorAsync(client, HttpMethod.Post, postPath, 409, "warehouse_inactive", key: "blocked");
        await db.ExecuteAsync("UPDATE dbo.Warehouse SET IsActive=true; UPDATE dbo.Product SET Deleted=true");
        await ErrorAsync(client, HttpMethod.Post, postPath, 409, "product_unavailable", key: "blocked");
        await db.ExecuteAsync("UPDATE dbo.Product SET Deleted=false");

        var responses = await Task.WhenAll(
            SendAsync(client, HttpMethod.Post, postPath, null, "post-a", Owner),
            SendAsync(client, HttpMethod.Post, ReceiptPostPath(second.Id), null, "post-b", Owner));
        using var responseA = responses[0];
        using var responseB = responses[1];
        CollectionAssert.AreEquivalent(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict },
            responses.Select(response => response.StatusCode).ToArray());
        var rejected = responses.Single(response => response.StatusCode == HttpStatusCode.Conflict);
        using var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(Ct));
        Assert.AreEqual("over_receipt", problem.RootElement.GetProperty("type").GetString());
        Assert.AreEqual(7m, await db.ExecuteScalarAsync<decimal>("SELECT ReceivedQuantity FROM dbo.PurchaseOrderLine"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable"));
    });

    [TestMethod]
    public Task ReceiptPostingRecalculatesDraftsAndAllocatesTheTaxRoundingTail() => WithApiAsync(async (db, client, input) =>
    {
        var order = await ApproveReceiptOrderAsync(client, input with
        {
            Lines = [new(input.Lines[0].ProductId, 3, 0.3333m, 0.13m)]
        });
        var path = ReceiptCreatePath(order.Id);
        var drafts = new List<ShopGoodsReceipt>();
        for (var i = 0; i < 3; i++)
            drafts.Add(await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, path,
                new ShopGoodsReceiptCreateRequest(Guid.NewGuid(), [new(order.Lines.Single().Id, 1)])));
        Assert.IsTrue(drafts.All(draft => draft.TaxAmount == 0.0383m));

        var posted = new List<ShopGoodsReceipt>();
        foreach (var draft in drafts)
            posted.Add(await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(draft.Id), key: $"tail-{draft.Id}"));
        CollectionAssert.AreEqual(new[] { 0.0383m, 0.0384m, 0.0383m }, posted.Select(row => row.TaxAmount).ToArray());
        Assert.AreEqual(order.TaxAmount, posted.Sum(row => row.TaxAmount));
        Assert.AreEqual(order.TotalAmount, posted.Sum(row => row.TotalAmount));
        Assert.AreEqual(order.Subtotal, await db.ExecuteScalarAsync<decimal>("SELECT sum(Amount) FROM dbo.InventoryLedger"));
        Assert.AreEqual(order.TotalAmount, await db.ExecuteScalarAsync<decimal>("SELECT sum(Amount) FROM dbo.AccountsPayable"));
    });

    [TestMethod]
    public Task ReceiptAuditFailureRollsBackBothLinesAndPayableAndCanRetry() => WithApiAsync(async (db, client, input) =>
    {
        var order = await ApproveReceiptOrderAsync(client, input);
        var draft = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptCreatePath(order.Id),
            new ShopGoodsReceiptCreateRequest(Guid.NewGuid(), order.Lines.Select(line =>
                new ShopGoodsReceiptLineInput(line.Id, line.Quantity)).ToArray()));
        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.fail_receipt_audit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.EntityType='GoodsReceipt' AND NEW.Action='Post' THEN
                    RAISE EXCEPTION 'fixture after inventory and payable' USING ERRCODE='22003';
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER fail_receipt_audit BEFORE INSERT ON dbo.DocumentAudit
            FOR EACH ROW EXECUTE FUNCTION dbo.fail_receipt_audit();
            """);
        await ErrorAsync(client, HttpMethod.Post, ReceiptPostPath(draft.Id), 409, "inventory_conflict", key: "retry");
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryBalance"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOperationRequest WHERE Operation='GoodsReceiptPost'"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='GoodsReceipt' AND Action='Post'"));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT sum(ReceivedQuantity) FROM dbo.PurchaseOrderLine"));
        Assert.AreEqual(order.RowVersion, await db.ExecuteScalarAsync<long>("SELECT RowVersion FROM dbo.PurchaseOrder WHERE Status=2"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT Status::int FROM dbo.GoodsReceipt"));
        Assert.AreEqual(draft.TotalAmount, await db.ExecuteScalarAsync<decimal>("SELECT sum(LineAmount) FROM dbo.GoodsReceiptLine"));
        await db.ExecuteAsync("DROP TRIGGER fail_receipt_audit ON dbo.DocumentAudit");
        var posted = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(draft.Id), key: "retry");
        Assert.AreEqual(4, posted.PurchaseOrderStatus);
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable"));
        TestContext.WriteLine("Injected failure after inventory and payable writes. Draft, PO, ledgers, payable, audit and idempotency verified; same key retry succeeded.");
    });

    private async Task ApplyThroughAsync(NpgsqlConnection db, int version)
    {
        var assembly = typeof(ShopSchemaMigrator).Assembly;
        var resources = assembly.GetManifestResourceNames().Where(name => name.StartsWith("Shop.Schema.", StringComparison.Ordinal))
            .Where(name => int.Parse(name.AsSpan("Shop.Schema.".Length, 4), System.Globalization.CultureInfo.InvariantCulture) <= version)
            .Order(StringComparer.Ordinal).ToArray();
        await db.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(Version int PRIMARY KEY,Name varchar(200) NOT NULL,Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,AppliedBy varchar(200));
            """);
        for (var index = 0; index < resources.Length; index++)
        {
            using var stream = assembly.GetManifestResourceStream(resources[index])!;
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, Ct);
            var script = bytes.ToArray();
            await db.ExecuteAsync(Encoding.UTF8.GetString(script).TrimStart('\uFEFF'));
            await db.ExecuteAsync("INSERT INTO dbo.SchemaMigration(Version,Name,Checksum) VALUES(@version,@name,@hash)",
                new { version = int.Parse(resources[index].AsSpan("Shop.Schema.".Length, 4), System.Globalization.CultureInfo.InvariantCulture),
                    name = resources[index]["Shop.Schema.".Length..],
                    hash = Convert.ToHexStringLower(SHA256.HashData(script)) });
        }
    }

    private async Task<ShopPurchaseOrder> ApproveReceiptOrderAsync(HttpClient client, ShopPurchaseOrderCreateRequest input)
    {
        var draft = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input);
        var submitted = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, $"{Root}/{draft.Id}/submit",
            new ShopPurchaseOrderTransitionRequest(draft.RowVersion), $"submit-{draft.Id}");
        return await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, $"{Root}/{draft.Id}/approve",
            new ShopPurchaseOrderTransitionRequest(submitted.RowVersion), $"approve-{draft.Id}");
    }

    private static string ReceiptCreatePath(long id) => $"{Root}/{id}/receipts";
    private static string ReceiptPostPath(long id) => $"/api/shop/purchase-receipts/{id}/post";
    private sealed record Migration(int Version, string Name, string Checksum);
    private sealed record ReceiptLedger(decimal Quantity, decimal UnitCost, decimal Amount, Guid SourceId, Guid SourceLineId,
        string IdempotencyKey, Guid OperatorId);
}

