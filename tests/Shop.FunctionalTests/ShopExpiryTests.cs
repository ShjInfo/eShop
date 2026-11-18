using System.Net;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task ExpiryRulesReportExportsAndRoles() => WithApiAsync(async (db, client, input) =>
    {
        const string reportPath = "/api/shop/inventory/expiry";
        var product = input.Lines[0].ProductId;
        var settingsPath = $"{reportPath}/products/{product}";
        var settings = new ShopProductExpirySettings(true, 10, 30, 7);
        await db.ExecuteAsync("UPDATE dbo.Product SET TrackInventory=true WHERE Id=@product", new { product });
        Assert.AreEqual(new ShopProductExpirySettings(false, null),
            await ReadAsync<ShopProductExpirySettings>(client, HttpMethod.Get, settingsPath));
        Assert.AreEqual(settings, await ReadAsync<ShopProductExpirySettings>(client, HttpMethod.Put, settingsPath, settings));

        await ErrorAsync(client, HttpMethod.Put, settingsPath, 400, "validation_error", settings with { ExpiryCriticalDays = 31 });

        var order = await ApproveReceiptOrderAsync(client, input with { Lines = [new(product, 10, 11.3m, 0.13m)] });
        var lineId = order.Lines.Single().Id;
        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        var today = DateOnly.FromDateTime(now.DateTime);
        var path = ReceiptCreatePath(order.Id);
        ShopGoodsReceiptCreateRequest Receipt(DateOnly? production = null, DateOnly? expiry = null) =>
            new(Guid.NewGuid(), [new(lineId, 2, "EXPIRY-FIXTURE", production, expiry)], now);

        await ErrorAsync(client, HttpMethod.Post, path, 400, "expiry_required", Receipt());
        await ErrorAsync(client, HttpMethod.Post, path, 400, "expired_receipt", Receipt(expiry: today.AddDays(-1)));
        await ErrorAsync(client, HttpMethod.Post, path, 400, "expiry_too_near", Receipt(expiry: today));

        await ErrorAsync(client, HttpMethod.Post, path, 400, "validation_error", Receipt(today.AddDays(3), today.AddDays(2)));

        var request = Receipt(production: today.AddDays(-4));
        var draft = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, path, request);
        Assert.AreEqual(today.AddDays(6), draft.Lines.Single().ExpiryDate);
        Assert.AreEqual(10, draft.Lines.Single().ShelfLifeDays);
        Assert.AreEqual(draft.Id, (await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, path, request)).Id);
        await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(draft.Id), key: "expiry-post");

        var manual = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, path,
            Receipt(today.AddDays(-4), today.AddDays(8)));
        Assert.AreEqual(today.AddDays(8), manual.Lines.Single().ExpiryDate);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='GoodsReceipt' AND Action='OverrideExpiry'"));

        var staff = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@person,@role)",
            staff.Zip(new[] { "Warehouse", "Purchaser", "Cashier" }, (person, role) => new { person, role }));
        foreach (var actor in new[] { Owner, staff[0], staff[1] })
        {
            var result = await ReadAsync<ShopInventoryReportPage<ShopExpiryRow>>(client, HttpMethod.Get, reportPath, actor: actor);
            var row = result.Data.Single();
            Assert.AreEqual(product, row.ProductId);
            Assert.AreEqual("EXPIRY-FIXTURE", row.BatchNo);
            Assert.AreEqual(2m, row.RemainingQuantity);
            Assert.AreEqual(6, row.DaysToExpiry);
            Assert.AreEqual("Critical", row.Level);
        }
        var filtered = await ReadAsync<ShopInventoryReportPage<ShopExpiryRow>>(client, HttpMethod.Get, reportPath + "?days=5");
        Assert.IsEmpty(filtered.Data);
        using (var denied = await SendAsync(client, HttpMethod.Get, reportPath, null, null, staff[2]))
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var denied = await SendAsync(client, HttpMethod.Put, settingsPath, settings, null, staff[0]))
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        foreach (var format in new[] { "csv", "xlsx" })
        {
            using var export = await SendAsync(client, HttpMethod.Get, $"{reportPath}/export?format={format}", null, null, staff[0]);
            Assert.AreEqual(HttpStatusCode.OK, export.StatusCode, await export.Content.ReadAsStringAsync(Ct));
            Assert.EndsWith("." + format, export.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
            Assert.IsNotEmpty(await export.Content.ReadAsByteArrayAsync(Ct));
        }
    });
}
