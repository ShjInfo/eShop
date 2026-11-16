using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PosStaffGrantsAreShopScopedAndAudited(bool hosted) => WithShopsAsync(async fixture =>
    {
        await using var host = hosted ? await OpenHostedAsync(fixture) : null;
        using var local = hosted ? null : OpenDirect("ShopHost.Runtime", fixture.FirstShop);
        using var client = hosted ? host!.GetTestClient() : local!.CreateClient();
        var prefix = hosted ? "/api/hosted-shops/1" : "";
        var pos = prefix + "/api/shop/pos";
        var staff = prefix + "/api/shops/1/staff";
        var cashier = Guid.NewGuid();
        var update = staff + $"/{cashier}/permissions";
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@cashier,'Cashier')", new { cashier });
        CollectionAssert.AreEquivalent(new[] { "pos.cashier", "pos.refund", "pos.price_override", "pos.close" },
            await Permissions(Owner));
        CollectionAssert.AreEqual(new[] { "pos.cashier" }, await Permissions(cashier));
        await ExpectAsync(client, HttpMethod.Get, pos + "/permissions", Viewer, HttpStatusCode.Forbidden);
        await ExpectAsync(client, HttpMethod.Put, update, cashier, HttpStatusCode.Forbidden, new { permissions = new[] { "pos.refund" } });
        await ExpectAsync(client, HttpMethod.Put, staff + $"/{Viewer}/permissions", Owner, HttpStatusCode.Forbidden, new { permissions = new[] { "pos.refund" } });
        await ExpectAsync(client, HttpMethod.Put, prefix + $"/api/shops/2/staff/{cashier}/permissions", Owner, HttpStatusCode.Forbidden,
            new { permissions = new[] { "pos.refund" } });
        if (hosted)
            await ExpectAsync(client, HttpMethod.Post, "/api/hosted-shops/2/api/shop/pos/sales/1/returns", cashier, HttpStatusCode.Forbidden, new { }, "cross");
        await ExpectAsync(client, HttpMethod.Post, pos + "/sales/1/returns", cashier, HttpStatusCode.Forbidden, new { }, "deny-return");
        await ExpectAsync(client, HttpMethod.Post, pos + "/shifts/1/close", cashier, HttpStatusCode.Forbidden, new { }, "deny-close");
        await ExpectAsync(client, HttpMethod.Post, pos + "/sales", cashier, HttpStatusCode.Forbidden,
            new { saleKey = Guid.NewGuid(), lines = new[] { new { productId = 1, quantity = 1, overridePrice = 7 } } }, "deny-price");

        var list = await Read(HttpMethod.Get, staff + "/permissions", Owner);
        var viewer = list.EnumerateArray().Single(item => item.GetProperty("userId").GetGuid() == Viewer);
        Assert.IsEmpty(viewer.GetProperty("permissions").EnumerateArray());
        await Read(HttpMethod.Put, update, Owner, new { permissions = new[] { "pos.refund", "pos.price_override", "pos.close" } });
        Assert.HasCount(4, await Permissions(cashier));

        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price,TrackInventory) VALUES('F1 fixture',10,true) RETURNING Id");
        await db.ExecuteAsync("""
            INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,
                extract(month FROM now() AT TIME ZONE 'UTC')::int) ON CONFLICT DO NOTHING;
            SELECT dbo.inventory_post(@product,@warehouse,5,3,'Initial',gen_random_uuid(),NULL,'f1-fixture',NULL,NULL);
            """, new { product, warehouse });
        var terminal = await Read(HttpMethod.Post, pos + "/terminals", Owner, new { terminalKey = Guid.NewGuid(), name = "F1", warehouseId = warehouse }, "terminal");
        var shift = await Read(HttpMethod.Post, pos + "/shifts", cashier,
            new { shiftKey = Guid.NewGuid(), terminalId = terminal.GetProperty("id").GetInt64(), openingCash = 0 }, "shift");
        var shiftId = shift.GetProperty("id").GetInt64();
        var saleKey = Guid.NewGuid();
        var sale = await Read(HttpMethod.Post, pos + "/sales", cashier, new
        {
            saleKey, shiftId, lines = new[] { new { productId = product, quantity = 1, overridePrice = 7 } },
            tender = new { provider = "Manual", method = "Cash", received = 7 }
        }, "sale");
        Assert.AreEqual(7m, sale.GetProperty("amount").GetDecimal());
        Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("SELECT Price FROM dbo.Product WHERE Id=@product", new { product }));
        var orderId = sale.GetProperty("orderId").GetInt64();
        var returnPath = pos + $"/sales/{orderId}/returns";
        var refund = new { shiftId, lines = new[] { new { deliveryItemId = sale.GetProperty("lines")[0].GetProperty("deliveryItemId").GetInt64(), quantity = 1 } } };
        await Read(HttpMethod.Post, returnPath, cashier, refund, "refund");
        await Read(HttpMethod.Post, pos + $"/shifts/{shiftId}/close", cashier, new { countedCash = 0, countedQr = 0, countedCard = 0 }, "close");
        await Read(HttpMethod.Put, update, Owner, new { permissions = Array.Empty<string>() });
        CollectionAssert.AreEqual(new[] { "pos.cashier" }, await Permissions(cashier));
        await ExpectAsync(client, HttpMethod.Post, returnPath, cashier, HttpStatusCode.Forbidden, refund, "refund");
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='StaffPermission' AND Action='Grant' AND EntityId=@cashier", new { cashier }));
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='StaffPermission' AND Action='Revoke' AND EntityId=@cashier", new { cashier }));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE Action='Denied' AND OperatorId=@cashier AND AfterJson->>'permission'='pos.refund'", new { cashier }));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE Action='PriceOverride' AND EntityId=@saleKey", new { saleKey }));

        async Task<string[]> Permissions(Guid actor) => (await Read(HttpMethod.Get, pos + "/permissions", actor))
            .Deserialize<string[]>()!;

        async Task<JsonElement> Read(HttpMethod method, string path, Guid actor, object? body = null, string? key = null)
        {
            using var response = await SendAsync(client, method, path, actor, body, key);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
    });
}
