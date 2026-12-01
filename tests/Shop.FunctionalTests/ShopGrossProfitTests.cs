using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopSalesApiTests
{
    private const string GrossProfitRoot = "/reports/gross-profit";

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task GrossProfitUsesDiscountedSnapshotsAndPostsReturnsInTheirPeriod(bool alreadyDiscounted) => WithShopAsync(async (db, client, warehouse) =>
    {
        var order = await OrderAsync(db);
        var product = await ProductAsync(db, warehouse, 5, 5);
        var item = await ItemAsync(db, order, product, 5, true);
        await db.ExecuteAsync("""
            UPDATE dbo.ShopOrder SET Subtotal=50,DiscountAmount=5,PayableAmount=45 WHERE Id=@order;
            UPDATE dbo.ShopOrderItem SET LineTotal=@total,DiscountAmount=@discount WHERE Id=@item;
            """, new { order, item, total = alreadyDiscounted ? 45 : 50, discount = alreadyDiscounted ? 5 : 0 });
        await ReserveAsync(db, order, product, warehouse, 5);
        var first = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "profit-ship-1", Delivery(warehouse, item, 2));
        Assert.AreEqual(8m, await db.ExecuteScalarAsync<decimal>("SELECT GrossProfit FROM dbo.ShopOrderItem WHERE Id=@item", new { item }));
        await StockAsync(db, product, warehouse, 3, 9);
        var second = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "profit-ship-2", Delivery(warehouse, item, 1));
        Assert.AreEqual(7m, second.Items.Single().CostAmount);
        var returned = await PostAsync<ShopSalesReturn>(client, $"{Orders(order)}/returns", "profit-return", Return(first.Items.Single().Id, 1));
        Assert.AreEqual(5m, returned.CostAmount);
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.Voucher WHERE SourceType IN ('SalesDelivery','SalesReturn')
                AND Status=1 AND TotalDebit=TotalCredit
            """));
        Assert.AreEqual(5m, await db.ExecuteScalarAsync<decimal>("""
            SELECT sum(e.Debit) FROM dbo.Voucher v JOIN dbo.VoucherEntry e ON e.VoucherId=v.Id
            JOIN dbo.Account a ON a.Id=e.AccountId WHERE v.SourceType='SalesReturn' AND a.AccountCode='1405'
              AND e.ProductId=@product AND e.WarehouseId=@warehouse
            """, new { product, warehouse }));
        await db.ExecuteAsync("""
            UPDATE dbo.SalesDelivery SET DeliveredOnUtc='2026-10-15T00:00:00Z' WHERE Id=@first;
            UPDATE dbo.SalesDelivery SET DeliveredOnUtc='2026-11-15T00:00:00Z' WHERE Id=@second;
            UPDATE dbo.SalesReturn SET CreatedOnUtc='2026-12-01T00:00:00Z' WHERE Id=@returned;
            UPDATE dbo.ShopOrder SET OrderStatus=8 WHERE Id=@order;
            """, new { first = first.Id, second = second.Id, returned = returned.Id, order });
        await ErrorAsync(client, $"{Orders(order)}/returns", "profit-closed-return", Return(first.Items.Single().Id, 1), 409, "invalid_state");

        var daily=await GetAsync<ShopBusinessDay[]>(client,
            GrossProfitRoot+"/daily?from=2026-10-15&to=2026-12-01",Viewer);
        Assert.AreEqual(48,daily.Length);
        Assert.AreEqual(18m,daily.Sum(x=>x.NetRevenue));
        Assert.AreEqual(12m,daily.Sum(x=>x.NetCost));
        Assert.AreEqual(6m,daily.Sum(x=>x.GrossProfit));
        Assert.AreEqual(9m,daily.Single(x=>x.Day==new DateTime(2026,12,1)).Returns);
        using var invalidDaily=await SendAsync(client,HttpMethod.Get,GrossProfitRoot+"/daily?from=2026-12-01&to=2026-01-01",Owner);
        Assert.AreEqual(HttpStatusCode.BadRequest,invalidDaily.StatusCode);
        var detail = await GetAsync<ShopGrossProfitDetail>(client, $"{GrossProfitRoot}/order/{order}", Viewer);
        Assert.AreEqual(2m, detail.Order.NetQuantity);
        Assert.AreEqual(18m, detail.Order.NetRevenue);
        Assert.AreEqual(12m, detail.Order.NetCost);
        Assert.AreEqual(6m, detail.Order.GrossProfit);
        Assert.AreEqual(6m, detail.Lines.Single().GrossProfit);
        Assert.AreEqual(6m, await db.ExecuteScalarAsync<decimal>("SELECT GrossProfit FROM dbo.ShopOrderItem WHERE Id=@item", new { item }));
        Assert.AreEqual(17m, await db.ExecuteScalarAsync<decimal>("SELECT CostAmount FROM dbo.ShopOrderItem WHERE Id=@item", new { item }));
        Assert.AreEqual(12m, await db.ExecuteScalarAsync<decimal>("""
            SELECT -sum(Amount) FROM dbo.InventoryLedger WHERE ProductId=@product AND SourceType IN ('SalesDelivery','SalesReturn')
            """, new { product }));
        CollectionAssert.AreEqual(new[] { 18m, 9m, -9m }, detail.Events.Select(row => row.Revenue).ToArray());
        CollectionAssert.AreEqual(new decimal?[] { 10m, 7m, -5m }, detail.Events.Select(row => row.Cost).ToArray());
        var firstComponent = detail.Components.Single(row => row.EventItemId == first.Items.Single().Id && row.EventKind == "Delivery");
        var returnComponent = detail.Components.Single(row => row.EventKind == "Return");
        Assert.AreEqual(firstComponent.OriginDeliveryLineId, returnComponent.OriginDeliveryLineId);
        Assert.AreEqual(-5m, returnComponent.CostAmount);

        var october = await GetAsync<ShopGrossProfitPage<ShopGrossProfitOrder>>(client,
            GrossProfitRoot + "/orders?from=2026-10-01&to=2026-11-01&status=8&pageSize=1", Owner);
        Assert.AreEqual(1L, october.Total);
        Assert.AreEqual(8m, october.Items.Single().GrossProfit);
        var nextPage = await GetAsync<ShopGrossProfitPage<ShopGrossProfitOrder>>(client,
            GrossProfitRoot + "/orders?status=8&pageIndex=1&pageSize=1", Owner);
        Assert.AreEqual(1L, nextPage.Total);
        Assert.IsEmpty(nextPage.Items);
        var returnsOnly = await GetAsync<ShopGrossProfitPage<ShopGrossProfitProduct>>(client,
            GrossProfitRoot + $"/products?from=2026-12-01&to=2027-01-01&warehouseId={warehouse}", Viewer);
        Assert.AreEqual(-9m, returnsOnly.Items.Single().NetRevenue);
        Assert.AreEqual(-5m, returnsOnly.Items.Single().NetCost);
        Assert.AreEqual(-4m, returnsOnly.Items.Single().GrossProfit);
        var unrelated = await GetAsync<ShopGrossProfitPage<ShopGrossProfitProduct>>(client,
            GrossProfitRoot + $"/products?warehouseId={warehouse + 999}", Viewer);
        Assert.IsEmpty(unrelated.Items);
        using var invalidRange = await SendAsync(client, HttpMethod.Get, GrossProfitRoot + "/orders?from=2026-12-01&to=2026-11-01", Owner);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalidRange.StatusCode);
        using var denied = await SendAsync(client, HttpMethod.Get, GrossProfitRoot + "/orders", Guid.NewGuid());
        Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        var accountant = Guid.NewGuid();
        var cashier = Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@accountant,'Accountant'),(@cashier,'Cashier')",
            new { accountant, cashier });
        Assert.AreEqual(6m, (await GetAsync<ShopGrossProfitDetail>(client, $"{GrossProfitRoot}/order/{order}", accountant)).Order.GrossProfit);
        using var deniedCashier = await SendAsync(client, HttpMethod.Get, GrossProfitRoot + "/orders", cashier);
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedCashier.StatusCode);
        using var deniedDaily=await SendAsync(client,HttpMethod.Get,GrossProfitRoot+"/daily",cashier);
        Assert.AreEqual(HttpStatusCode.Forbidden,deniedDaily.StatusCode);
    });
}

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task GrossProfitUpgradeElevenToTwelvePreservesHistoricalCosts() => WithDatabaseAsync(async db =>
    {
        const string prefix = "Shop.Schema.";
        var assembly = typeof(ShopSchemaMigrator).Assembly;
        await db.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(Version int PRIMARY KEY,Name varchar(200) NOT NULL,Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,AppliedBy varchar(200))
            """);
        var scripts = assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Take(11).ToArray();
        for (var i = 0; i < scripts.Length; i++)
        {
            using var stream = assembly.GetManifestResourceStream(scripts[i])!;
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, Ct);
            var script = bytes.ToArray();
            await db.ExecuteAsync(Encoding.UTF8.GetString(script).TrimStart('\uFEFF'));
            await db.ExecuteAsync("INSERT INTO dbo.SchemaMigration(Version,Name,Checksum) VALUES(@Version,@Name,@Checksum)",
                new { Version = i + 1, Name = scripts[i][prefix.Length..], Checksum = Convert.ToHexStringLower(SHA256.HashData(script)) });
        }

        await SeedShopAsync(db, 1, Guid.NewGuid(), Owner);
        var order = await SeedRefundOrderAsync(db);
        await SeedRefundReturnAsync(db, order.Id);
        await db.ExecuteAsync("UPDATE dbo.ShopOrderItem SET UnitCost=5,CostAmount=20 WHERE ShopOrderId=@Id", order);
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 12).ToArray(),
            (await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT UnitCost=5 AND CostAmount=20 AND GrossProfit IS NULL FROM dbo.ShopOrderItem WHERE ShopOrderId=@Id
            """, order));
        Assert.AreEqual(30m, await db.ExecuteScalarAsync<decimal>("SELECT sum(Revenue) FROM dbo.shop_gross_profit_events(@Id)", order));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
    });
}
