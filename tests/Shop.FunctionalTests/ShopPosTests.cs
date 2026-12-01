using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PosQuickProductsStayInsideShopAndExposeCategories(bool hosted) => WithShopsAsync(async fixture =>
    {
        await using var hostedApp=hosted?await OpenHostedAsync(fixture):null;
        using var localApp=hosted?null:OpenDirect("ShopHost.Runtime",fixture.FirstShop);
        using var client=hosted?hostedApp!.GetTestClient():localApp!.CreateClient();
        var path=(hosted?"/api/hosted-shops/1":"")+"/api/shop/pos/products?query=*";
        await using var db=new NpgsqlConnection(fixture.FirstShop);await db.OpenAsync(Ct);
        await db.ExecuteAsync("""
            INSERT INTO dbo.Product(Name,Price,CatalogTypeName) VALUES('POS quick hat',12.5,'帽子');
            INSERT INTO dbo.Product(Name,Price,CatalogTypeName,Deleted) VALUES('POS hidden hat',1,'帽子',true);
            """);
        var otherConnection=new NpgsqlConnectionStringBuilder(fixture.FirstShop){Database=fixture.Prefix+"_0000000002"}.ConnectionString;
        await using var other=new NpgsqlConnection(otherConnection);await other.OpenAsync(Ct);
        await other.ExecuteAsync("INSERT INTO dbo.Product(Name,Price) VALUES('POS other shop',9)");
        using var response=await SendAsync(client,HttpMethod.Get,path,Owner);
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
        var rows=(await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().ToArray();
        Assert.IsTrue(rows.Length<=30);
        var hat=rows.Single(x=>x.GetProperty("name").GetString()=="POS quick hat");
        Assert.AreEqual("帽子",hat.GetProperty("category").GetString());
        Assert.AreEqual(12.5m,hat.GetProperty("price").GetDecimal());
        Assert.IsFalse(rows.Any(x=>x.GetProperty("name").GetString() is "POS hidden hat" or "POS other shop"));
        await ExpectAsync(client,HttpMethod.Get,path,Viewer,HttpStatusCode.Forbidden);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PosSaleReturnAndShiftReconcile(bool hosted) => WithShopsAsync(async fixture =>
    {
        await using var hostedApp = hosted ? await OpenHostedAsync(fixture) : null;
        using var localApp = hosted ? null : OpenDirect("ShopHost.Runtime", fixture.FirstShop);
        using var client = hosted ? hostedApp!.GetTestClient() : localApp!.CreateClient();
        var path = (hosted ? "/api/hosted-shops/1" : "") + "/api/shop/pos";
        var cashier = Guid.NewGuid();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>(
            "INSERT INTO dbo.Product(Name,Price,TrackInventory) VALUES('POS test',10,true) RETURNING Id");
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@cashier,'Cashier');
            INSERT INTO shop.staff_permission(shop_id,user_id,permission,granted_by)
            SELECT GlobalShopId,@cashier,permission,@cashier FROM dbo.ShopInstance CROSS JOIN unnest(ARRAY['pos.refund','pos.close']) permission;
            INSERT INTO dbo.FundAccount(AccountKey,Name,Kind) VALUES
                (gen_random_uuid(),'Test bank',1);
            INSERT INTO dbo.AccountingPeriod(Year,Month)
            VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,extract(month FROM now() AT TIME ZONE 'UTC')::int)
            ON CONFLICT DO NOTHING;
            SELECT * FROM dbo.inventory_post(@product,@warehouse,5,3,'Initial',gen_random_uuid(),NULL,'pos-fixture',NULL,NULL);
            """, new { cashier, product, warehouse });

        var registration = new { terminalKey = Guid.NewGuid(), name = "POS fixture", warehouseId = warehouse, taxRate = 0.25m };
        await ExpectAsync(client, HttpMethod.Post, path + "/terminals", cashier, HttpStatusCode.Forbidden, registration, "denied");
        await ExpectAsync(client, HttpMethod.Get, path + "/terminals", Viewer, HttpStatusCode.Forbidden);
        var terminalId = (await Post("/terminals", Owner, registration, "terminal")).GetProperty("id").GetInt64();
        var shiftId = (await Post("/shifts", cashier, new { shiftKey = Guid.NewGuid(), terminalId, openingCash = 50m }, "shift"))
            .GetProperty("id").GetInt64();

        object Sale(string method, int quantity, decimal received, string provider = "Manual") => new
        {
            saleKey = Guid.NewGuid(), shiftId, lines = new[] { new { productId = product, quantity } },
            tender = new { provider, method, received }
        };

        await ExpectAsync(client, HttpMethod.Post, path + "/sales", cashier, HttpStatusCode.Conflict,
            Sale("Cash", 8, 100), "insufficient");
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOperationRequest WHERE RequestKey='insufficient'"));

        var request = Sale("Cash", 2, 25);
        var sale = await Post("/sales", cashier, request, "sale");
        Assert.AreEqual(20m, sale.GetProperty("amount").GetDecimal());
        Assert.AreEqual(4m, sale.GetProperty("tax").GetDecimal());
        Assert.AreEqual(5m, sale.GetProperty("changeDue").GetDecimal());
        Assert.AreEqual(cashier, sale.GetProperty("cashier").GetGuid());
        var orderId = sale.GetProperty("orderId").GetInt64();
        Assert.AreEqual(orderId, (await Post("/sales", cashier, request, "sale")).GetProperty("orderId").GetInt64());
        await ExpectAsync(client, HttpMethod.Post, path + "/sales", cashier, HttpStatusCode.Conflict, Sale("Cash", 1, 10), "sale");
        await ExpectAsync(client, HttpMethod.Get, path + $"/sales/{orderId}/receipt", cashier, HttpStatusCode.OK);

        var deliveryItemId = sale.GetProperty("lines")[0].GetProperty("deliveryItemId").GetInt64();
        var refund = new { shiftId, lines = new[] { new { deliveryItemId, quantity = 1 } }, reason = "fixture" };
        var refundPath = $"/sales/{orderId}/returns";
        var returned = await Post(refundPath, cashier, refund, "refund");
        Assert.AreEqual(10m, returned.GetProperty("amount").GetDecimal());
        Assert.AreEqual("PartiallyRefunded", returned.GetProperty("paymentStatus").GetString());
        Assert.AreEqual(10m, (await Post(refundPath, cashier, refund, "refund")).GetProperty("amount").GetDecimal());
        await ExpectAsync(client, HttpMethod.Post, path + refundPath, cashier, HttpStatusCode.Conflict,
            new { shiftId, lines = new[] { new { deliveryItemId, quantity = 2 } }, reason = "too many" }, "over-refund");

        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.ShopOrder WHERE Channel='InStore' AND PlatformShopOrderKey IS NULL AND PlatformOrderGroupKey IS NULL
            """));
        Assert.AreEqual(4m, await db.ExecuteScalarAsync<decimal>(
            "SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product AND WarehouseId=@warehouse", new { product, warehouse }));
        Assert.AreEqual(12m, await db.ExecuteScalarAsync<decimal>(
            "SELECT InventoryAmount FROM dbo.InventoryBalance WHERE ProductId=@product AND WarehouseId=@warehouse", new { product, warehouse }));
        Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("""
            SELECT sum(CASE Direction WHEN 1 THEN Amount ELSE -Amount END) FROM dbo.FundTransaction WHERE SourceType IN ('PosSale','PosRefund')
            """));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.Voucher WHERE SourceType IN ('SalesDelivery','SalesReturn') AND TotalDebit=TotalCredit
            """));
        Assert.AreEqual(7m, await db.ExecuteScalarAsync<decimal>(
            "SELECT sum(Revenue-Cost) FROM dbo.shop_gross_profit_events(@orderId)", new { orderId }));

        if (hosted)
        {
            await ExpectAsync(client, HttpMethod.Get, "/api/hosted-shops/2/api/shop/pos/terminals", cashier, HttpStatusCode.Forbidden);
            Assert.AreEqual("BankCard", (await Post("/sales", cashier, Sale("BankCard", 1, 10, "Sandbox"), "card")).GetProperty("method").GetString());
            Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundAccount WHERE Kind=3"));
            var qr = await Post("/sales", cashier, Sale("AggregateQr", 1, 10, "Sandbox"), "qr");
            Assert.AreEqual("AggregateQr", qr.GetProperty("method").GetString());
            var qrOrderId = qr.GetProperty("orderId").GetInt64();
            var qrItemId = qr.GetProperty("lines")[0].GetProperty("deliveryItemId").GetInt64();
            var qrKey = qr.GetProperty("paymentKey").GetGuid();
            var wallet = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=2 AND IsDefault");
            Assert.AreEqual(wallet, await db.ExecuteScalarAsync<long>(
                "SELECT FundAccountId FROM dbo.FundTransaction WHERE TransactionKey=@qrKey", new { qrKey }));
            Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("""
                SELECT e.Debit FROM dbo.VoucherEntry e JOIN dbo.Account a ON a.Id=e.AccountId
                JOIN dbo.Voucher v ON v.Id=e.VoucherId JOIN dbo.SalesDelivery d ON d.DeliveryKey=v.SourceId
                WHERE d.ShopOrderId=@qrOrderId AND v.SourceType='SalesDelivery' AND a.AccountCode='1012'
                """, new { qrOrderId }));
            var dedicated = await db.ExecuteScalarAsync<long>("""
                INSERT INTO dbo.FundAccount(AccountKey,Name,Kind) VALUES(gen_random_uuid(),'Dedicated QR',3) RETURNING Id
                """);
            var qrReturn = await Post($"/sales/{qrOrderId}/returns", cashier,
                new { shiftId, lines = new[] { new { deliveryItemId = qrItemId, quantity = 1 } }, reason = "QR refund" }, "qr-return");
            Assert.AreEqual("Refunded", qrReturn.GetProperty("paymentStatus").GetString());
            Assert.AreEqual(wallet, await db.ExecuteScalarAsync<long>(
                "SELECT FundAccountId FROM dbo.FundTransaction WHERE SourceType='PosRefund' AND FundAccountId=@wallet", new { wallet }));
            var dedicatedKey = (await Post("/sales", cashier, Sale("AggregateQr", 1, 10, "Sandbox"), "qr-dedicated"))
                .GetProperty("paymentKey").GetGuid();
            Assert.AreEqual(dedicated, await db.ExecuteScalarAsync<long>(
                "SELECT FundAccountId FROM dbo.FundTransaction WHERE TransactionKey=@dedicatedKey", new { dedicatedKey }));
        }
        else
        {
            await ExpectAsync(client, HttpMethod.Post, path + "/sales", cashier, HttpStatusCode.Conflict,
                Sale("BankCard", 1, 10), "offline-card");
            await ExpectAsync(client, HttpMethod.Post, path + "/sales", cashier, HttpStatusCode.BadRequest,
                Sale("AggregateQr", 1, 10, "External"), "unconfirmed-external-qr");
        }

        using var reviewResponse=await SendAsync(client,HttpMethod.Get,path+$"/shifts/{shiftId}/summary",cashier);
        var reviewed=(await reviewResponse.Content.ReadFromJsonAsync<PosShiftSummary>(Ct))!;
        var closed = await Post($"/shifts/{shiftId}/close", cashier, new { countedCash = 60m, countedQr = hosted ? 10m : 0m, countedCard = hosted ? 10m : 0m,expectedRevision=reviewed.Revision }, "close");
        Assert.AreEqual(60m, closed.GetProperty("expectedCash").GetDecimal());
        await ExpectAsync(client, HttpMethod.Post, path + "/sales", cashier, HttpStatusCode.Conflict, Sale("Cash", 1, 10), "closed");

        async Task<JsonElement> Post(string route, Guid actor, object body, string key)
        {
            using var response = await SendAsync(client, HttpMethod.Post, path + route, actor, body, key);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
    });
}
