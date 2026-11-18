using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    private async Task AssertPurchaseFieldsAsync(NpgsqlConnection db, HttpClient client, string prefix,
        string catalogPath, int id, long warehouse)
    {
        var supplier = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.CatalogSupplier(Name,Contact,Phone) VALUES('Purchase fixture','Fixture','123') RETURNING Id
            """);
        var path = $"{prefix}/api/shop/products/{id}";
        var fields = new ShopProductPurchaseFields(" 箱 ", 0.13m, false, warehouse, " F-123 ", 9.1m, 2, 3);
        await ExpectAsync(client, HttpMethod.Put, $"{catalogPath}/{id}", Owner, HttpStatusCode.OK,
            new { Name = "Draft again", Price = 2, Published = false, SupplierId = supplier, PurchaseFields = fields });

        using var detailsResponse = await SendAsync(client, HttpMethod.Get, path + "/purchase-details", Owner);
        Assert.AreEqual(HttpStatusCode.OK, detailsResponse.StatusCode, await detailsResponse.Content.ReadAsStringAsync(Ct));
        var details = (await detailsResponse.Content.ReadFromJsonAsync<ShopProductPurchaseDetails>(Ct))!;
        Assert.AreEqual(fields with { PurchaseUnit = "箱", SupplierSku = "F-123" }, details.Fields);
        Assert.IsTrue(details.InventoryEnabled);
        var balance = details.Warehouses.Single();
        Assert.AreEqual(3.125m, balance.OnHand);
        Assert.AreEqual(1m, balance.Reserved);
        Assert.AreEqual(2.125m, balance.Available);

        using var response = await SendAsync(client, HttpMethod.Get, path + "/purchase-readiness", Owner);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue((await response.Content.ReadFromJsonAsync<ShopProductPurchaseReadiness>(Ct))!.Ready);
        await ExpectAsync(client, HttpMethod.Get, path + "/purchase-readiness", null, HttpStatusCode.Unauthorized);
        var viewer = Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@viewer,'Viewer')", new { viewer });
        await ExpectAsync(client, HttpMethod.Get, path + "/purchase-readiness", viewer, HttpStatusCode.OK);
        await ExpectAsync(client, HttpMethod.Get, path + "/purchase-details", viewer, HttpStatusCode.Forbidden);
        await ExpectAsync(client, HttpMethod.Get, prefix + "/api/shop/products/purchase-warehouses", Owner, HttpStatusCode.OK);

        var disabled = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.Warehouse(Code,Name,IsActive)
            VALUES(@code,'Disabled fixture',false) RETURNING Id
            """, new { code = Guid.NewGuid().ToString("N")[..12] });
        foreach (var invalid in new[]
        {
            fields with { DefaultWarehouseId = disabled }, fields with { PurchaseTaxRate = 1.01m },
            fields with { MinOrderQuantity = 0 }, fields with { LeadTimeDays = 3651 },
            fields with { PurchaseUnit = new string('x', 21) }
        })
        {
            await ExpectAsync(client, HttpMethod.Put, $"{catalogPath}/{id}", Owner, HttpStatusCode.BadRequest,
                new { Name = "Rejected", Price = 2, Published = false, SupplierId = supplier, PurchaseFields = invalid });
        }

        await db.ExecuteAsync("UPDATE dbo.Product SET IsPerishable=true WHERE Id=@id", new { id });
        using var incomplete = await SendAsync(client, HttpMethod.Get, path + "/purchase-readiness", Owner);
        var readiness = (await incomplete.Content.ReadFromJsonAsync<ShopProductPurchaseReadiness>(Ct))!;
        Assert.IsFalse(readiness.Ready);
        CollectionAssert.AreEqual(new[] { "shelfLife" }, readiness.Missing);
        await db.ExecuteAsync("UPDATE dbo.CatalogSupplier SET IsActive=false WHERE Id=@supplier", new { supplier });
        await ExpectAsync(client, HttpMethod.Put, $"{catalogPath}/{id}", Owner, HttpStatusCode.BadRequest,
            new { Name = "Rejected", Price = 2, Published = false, SupplierId = supplier, PurchaseFields = fields });
        Assert.AreEqual("Draft again", await db.ExecuteScalarAsync<string>("SELECT Name FROM dbo.Product WHERE Id=@id", new { id }));
    }
}

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task PurchaseProductFieldsUpgradePreservesHistoricalStockAndSupplier() => WithDatabaseAsync(async db =>
    {
        await ApplyThroughAsync(db, 24);
        var baseline = await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.SchemaMigration");
        var product = await db.ExecuteScalarAsync<int>("""
            INSERT INTO dbo.Product(Name,Price,StockQuantity) VALUES('Historical fixture',1,12) RETURNING Id
            """);
        await db.ExecuteAsync("""
            WITH s AS (
                INSERT INTO dbo.CatalogSupplier(Name,Contact,Phone) VALUES('Historical supplier','','') RETURNING Id
            )
            INSERT INTO dbo.CatalogSupplierProduct(ProductId,SupplierId,IsPrimary) SELECT @product,Id,true FROM s
            """, new { product });
        var result = await ShopSchemaMigrator.EnsureAsync(db, Ct);
        CollectionAssert.AreEqual(new[] { 25 }, result.AppliedVersions.ToArray());
        Assert.IsTrue(baseline is 21 or 22 or 23 or 24);
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        Assert.AreEqual(12m, await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@product", new { product }));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT p.PurchaseUnit IS NULL AND p.PurchaseTaxRate=0 AND p.PriceIncludesTax
                AND sp.IsPrimary AND sp.SupplierSku IS NULL
            FROM dbo.Product p JOIN dbo.CatalogSupplierProduct sp ON sp.ProductId=p.Id WHERE p.Id=@product
            """, new { product }));
    });
}
