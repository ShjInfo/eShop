using Dapper;
using eShop.Shop.API;
using eShop.Suppliers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task PurchasingWorkspaceExecutesRoleSeparatedG9AndReconcilesPayablesAndInventory() => WithApiAsync(async (db, client, seed) =>
    {
        var purchaser = Guid.NewGuid();
        var warehouse = Guid.NewGuid();
        var accountant = Guid.NewGuid();
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@purchaser,'Purchaser'),(@warehouse,'Warehouse'),(@accountant,'Accountant');
            UPDATE dbo.Product SET TrackInventory=true;
            """, new { purchaser, warehouse, accountant });
        var input = seed with { Lines = [new(seed.Lines[0].ProductId, 10, 11.3m, 0.13m)] };
        var order = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input, actor: purchaser);
        var path = $"{Root}/{order.Id}";
        var submitted = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, path + "/submit",
            new ShopPurchaseOrderTransitionRequest(order.RowVersion), "submit", purchaser);
        var approve = new ShopPurchaseOrderTransitionRequest(submitted.RowVersion);
        await ErrorAsync(client, HttpMethod.Post, path + "/approve", 403, "forbidden", approve, "approve", purchaser);
        await ErrorAsync(client, HttpMethod.Post, path + "/approve", 403, "forbidden", approve, "approve", warehouse);
        var approved = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, path + "/approve", approve, "approve");
        var lineId = approved.Lines.Single().Id;
        await ErrorAsync(client, HttpMethod.Post, ReceiptCreatePath(order.Id), 409, "over_receipt",
            new ShopGoodsReceiptCreateRequest(Guid.NewGuid(), [new(lineId, 11)]), actor: warehouse);
        var firstInput = new ShopGoodsReceiptCreateRequest(Guid.NewGuid(), [new(lineId, 4)]);
        await ErrorAsync(client, HttpMethod.Post, ReceiptCreatePath(order.Id), 403, "forbidden", firstInput, actor: accountant);
        var first = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptCreatePath(order.Id), firstInput, actor: warehouse);
        var partial = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(first.Id), key: "first", actor: warehouse);
        Assert.AreEqual(3, partial.PurchaseOrderStatus);
        var last = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptCreatePath(order.Id),
            firstInput with { GoodsReceiptKey = Guid.NewGuid(), Lines = [new(lineId, 6)] }, actor: warehouse);
        var full = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(last.Id), key: "last", actor: warehouse);
        Assert.AreEqual(4, full.PurchaseOrderStatus);
        var receipts = await ReadAsync<ShopInventoryReportPage<ShopPurchasingDocument>>(client, HttpMethod.Get,
            ReceiptCreatePath(order.Id) + "?pageSize=1", actor: Viewer);
        Assert.IsTrue(receipts.HasMore);
        Assert.AreEqual(full.Id, receipts.Data.Single().Id);

        var draft = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnCreatePath(partial.Id),
            new ShopPurchaseReturnCreateRequest(Guid.NewGuid(), [new(partial.Lines.Single().Id, 1)]), actor: warehouse);
        var returned = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnPostPath(draft.Id), key: "return", actor: warehouse);
        var returnDetails = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Get, $"/api/shop/purchase-returns/{returned.Id}", actor: Viewer);
        Assert.AreEqual(partial.Payable!.PayableKey, returnDetails.OriginalPayableKey);
        var ap = await ReadAsync<ShopInventoryReportPage<ShopPayableRow>>(client, HttpMethod.Get,
            $"/api/shop/payables?search={approved.OrderNumber}&supplierId={input.SupplierId}", actor: accountant);
        CollectionAssert.AreEquivalent(new[] { 45.2m, 67.8m, -11.3m }, ap.Data.Select(row => row.Amount).ToArray());
        Assert.Contains(101.7m.ToString("N2"), ap.Basis);
        Assert.AreEqual(partial.Payable.PayableKey, ap.Data.Single(row => row.Amount < 0).OriginalPayableKey);
        var stock = await ReadAsync<ShopInventoryReportPage<ShopStockSummaryRow>>(client, HttpMethod.Get,
            Reports + "/stock-summary", actor: accountant);
        Assert.AreEqual(9m, stock.Data.Single().ClosingQuantity);
        Assert.AreEqual(90m, stock.Data.Single().ClosingAmount);

        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2");
        await ErrorAsync(client, HttpMethod.Post, ReceiptPostPath(last.Id), 423, "shop_write_paused", key: "last", actor: warehouse);
        Assert.HasCount(3, (await ReadAsync<ShopInventoryReportPage<ShopPayableRow>>(client,
            HttpMethod.Get, "/api/shop/payables", actor: accountant)).Data);
    });

    [TestMethod]
    public Task SupplierFinancePatchPreservesOmittedFieldsAndUsesRevision() => WithApiAsync(async (_, client, seed) =>
    {
        var path = $"/api/catalog/suppliers/{seed.SupplierId}";
        var current = await ReadAsync<ShopSupplier>(client, HttpMethod.Get, path);
        var request = new SaveSupplier(current.Name, current.Contact, current.Phone, "", "", "", "", "", [], current.Revision)
        {
            Finance = new(TaxId: "SYNTHETIC", PaymentTermsDays: 15, CreditLimit: 100m)
        };
        var updated = await ReadAsync<ShopSupplier>(client, HttpMethod.Put, path, request);
        Assert.AreEqual(15, updated.PaymentTermsDays);
        Assert.AreEqual("SYNTHETIC", updated.TaxId);
        var patched = await ReadAsync<ShopSupplier>(client, HttpMethod.Put, path, request with
        {
            Revision = updated.Revision, Finance = new(CreditLimit: 90m)
        });
        Assert.AreEqual(90m, patched.CreditLimit);
        Assert.AreEqual(15, patched.PaymentTermsDays);
        Assert.AreEqual("SYNTHETIC", patched.TaxId);
    });
}

