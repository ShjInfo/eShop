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
    public Task PosMemberScanLookupIsShopScopedAndReadOnly(bool hosted)=>WithShopsAsync(async fixture=>
    {
        await using var hostedApp=hosted?await OpenHostedAsync(fixture):null;
        using var localApp=hosted?null:OpenDirect("ShopHost.Runtime",fixture.FirstShop);
        using var client=hosted?hostedApp!.GetTestClient():localApp!.CreateClient();
        var root=(hosted?"/api/hosted-shops/1":"")+"/api/shop/pos/members/";
        var first="M-"+Guid.NewGuid().ToString("N")[..30].ToUpperInvariant();
        var second="M-"+Guid.NewGuid().ToString("N")[..30].ToUpperInvariant();
        await using var db=new NpgsqlConnection(fixture.FirstShop);await db.OpenAsync(Ct);
        await db.ExecuteAsync("INSERT INTO dbo.MemberPointAccount(MemberCode,PersonId) VALUES(@code,gen_random_uuid())",new{code=first});
        var otherConnection=new NpgsqlConnectionStringBuilder(fixture.FirstShop){Database=fixture.Prefix+"_0000000002"}.ConnectionString;
        await using var other=new NpgsqlConnection(otherConnection);await other.OpenAsync(Ct);
        await other.ExecuteAsync("INSERT INTO dbo.MemberPointAccount(MemberCode,PersonId) VALUES(@code,gen_random_uuid())",new{code=second});
        using var response=await SendAsync(client,HttpMethod.Get,root+first.ToLowerInvariant(),Owner);
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
        var member=await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.AreEqual(first,member.GetProperty("code").GetString());
        Assert.AreEqual(0L,member.GetProperty("balance").GetInt64());
        await ExpectAsync(client,HttpMethod.Get,root+second,Owner,HttpStatusCode.NotFound);
        await ExpectAsync(client,HttpMethod.Get,root+"UNKNOWN-MEMBER",Owner,HttpStatusCode.NotFound);
        await ExpectAsync(client,HttpMethod.Get,root+first,Viewer,HttpStatusCode.Forbidden);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointAccount"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointTransaction"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PosLoyaltyAndChannelReportsReconcile(bool hosted) => WithShopsAsync(async fixture =>
    {
        await using var hostedApp = hosted ? await OpenHostedAsync(fixture) : null;
        using var localApp = hosted ? null : OpenDirect("ShopHost.Runtime", fixture.FirstShop);
        using var client = hosted ? hostedApp!.GetTestClient() : localApp!.CreateClient();
        var root = (hosted ? "/api/hosted-shops/1" : "") + "/api/shop";
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price,Gtin,TrackInventory) VALUES('G9 retail',10,'99000001',true) RETURNING Id");
        await db.ExecuteAsync("""
            INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,
                extract(month FROM now() AT TIME ZONE 'UTC')::int) ON CONFLICT DO NOTHING;
            SELECT * FROM dbo.inventory_post(@product,@warehouse,5,3,'Initial',gen_random_uuid(),NULL,'pos-loyalty',NULL,NULL)
            """, new { product, warehouse });

        await Read(HttpMethod.Get, "/pos/products?query=99000001");
        var terminal = (await Write("/pos/terminals", new { terminalKey = Guid.NewGuid(), name = "G9", warehouseId = warehouse, taxRate = 0.25m }, "terminal"))
            .GetProperty("id").GetInt64();
        var shift = (await Write("/pos/shifts", new { shiftKey = Guid.NewGuid(), terminalId = terminal, openingCash = 50 }, "shift"))
            .GetProperty("id").GetInt64();
        await ExpectAsync(client,HttpMethod.Post,root+"/pos/members",Owner,HttpStatusCode.BadRequest,new{code="MEMBER-G9"},"member-denied");
        await db.ExecuteAsync("INSERT INTO dbo.MemberPointAccount(MemberCode,PersonId) VALUES('MEMBER-G9',@Owner)",new{Owner});
        await Write("/pos/coupons", new { code = "COUPON-G9", discount = 4, expiresOnUtc = DateTimeOffset.UtcNow.AddDays(1) }, "coupon");
        var saleKey = Guid.NewGuid();
        var sale = new { saleKey, shiftId = shift, memberCode = "MEMBER-G9", couponCode = "COUPON-G9", expectedAmount = 16,
            lines = new[] { new { productId = product, quantity = 2 } }, tender = new { provider = "Manual", method = "Cash", received = 20 } };
        var receipt = await Write("/pos/sales", sale, "sale");
        var orderId = receipt.GetProperty("orderId").GetInt64();
        Assert.AreEqual(16m, receipt.GetProperty("amount").GetDecimal());
        Assert.AreEqual(3.2m, receipt.GetProperty("tax").GetDecimal());
        Assert.AreEqual(16L, receipt.GetProperty("pointsEarned").GetInt64());
        Assert.AreEqual(orderId, (await Write("/pos/sales", sale, "sale")).GetProperty("orderId").GetInt64());
        await ExpectAsync(client, HttpMethod.Post, root + "/pos/sales", Owner, HttpStatusCode.Conflict,
            sale with { saleKey = Guid.NewGuid() }, "coupon-reuse");
        using var pdf = await SendAsync(client, HttpMethod.Get, root + $"/pos/sales/{orderId}/receipt.pdf", Owner);
        Assert.AreEqual("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        CollectionAssert.AreEqual("%PDF-"u8.ToArray(), (await pdf.Content.ReadAsByteArrayAsync(Ct))[..5]);
        var line = receipt.GetProperty("lines")[0].GetProperty("deliveryItemId").GetInt64();
        var returned = await Write($"/pos/sales/{orderId}/returns",
            new { shiftId = shift, lines = new[] { new { deliveryItemId = line, quantity = 1 } }, reason = "G9" }, "return");
        Assert.AreEqual(8m, returned.GetProperty("amount").GetDecimal());
        Assert.AreEqual(8L, (await Read(HttpMethod.Get, "/pos/members/MEMBER-G9")).GetProperty("balance").GetInt64());
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.CouponRedemption"));
        Assert.AreEqual(4m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product", new { product }));
        Assert.AreEqual(12m, await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance WHERE ProductId=@product", new { product }));
        var summaries = await Read(HttpMethod.Get, "/accounting/sales-channels");
        var retail = summaries.EnumerateArray().Single(row => row.GetProperty("channel").GetString() == "InStore");
        Assert.AreEqual(8m, retail.GetProperty("revenue").GetDecimal());
        Assert.AreEqual(3m, retail.GetProperty("cost").GetDecimal());
        Assert.AreEqual(5m, retail.GetProperty("grossProfit").GetDecimal());
        Assert.AreEqual(16m, retail.GetProperty("inflows").GetDecimal());
        Assert.AreEqual(8m, retail.GetProperty("outflows").GetDecimal());
        Assert.AreEqual(33m, retail.GetProperty("voucherDebit").GetDecimal());
        Assert.AreEqual(33m, retail.GetProperty("voucherCredit").GetDecimal());
        Assert.AreEqual(0L, (await Read(HttpMethod.Get, "/reports/gross-profit/orders?channel=Platform")).GetProperty("total").GetInt64());
        Assert.AreEqual(1L, (await Read(HttpMethod.Get, "/reports/gross-profit/orders?channel=InStore")).GetProperty("total").GetInt64());
        Assert.AreEqual(2L, (await Read(HttpMethod.Get, "/funds/transactions?channel=InStore")).GetProperty("total").GetInt64());
        var reviewed=await Read(HttpMethod.Get,$"/pos/shifts/{shift}/summary");
        Assert.AreEqual(58m,reviewed.GetProperty("expectedCash").GetDecimal());
        await Write($"/pos/shifts/{shift}/close", new { countedCash = 58, countedQr = 0m, countedCard = 0m,expectedRevision=reviewed.GetProperty("revision").GetString() }, "close");
        Assert.AreEqual(58m, (await Read(HttpMethod.Get, $"/pos/shifts/{shift}/summary")).GetProperty("countedCash").GetDecimal());
        var previous = await Read(HttpMethod.Get, $"/pos/terminals/{terminal}/shift");
        Assert.AreEqual(JsonValueKind.Null, previous.GetProperty("shift").ValueKind);
        Assert.AreEqual(shift, previous.GetProperty("lastShiftId").GetInt64());
        var nextShift = (await Write("/pos/shifts", new { shiftKey = Guid.NewGuid(), terminalId = terminal, openingCash = 0 }, "next-shift"))
            .GetProperty("id").GetInt64();
        object Redeem(long points) => new { saleKey = Guid.NewGuid(), shiftId = nextShift, memberCode = "MEMBER-G9", redeemPoints = points,
            lines = new[] { new { productId = product, quantity = 1 } }, tender = new { provider = "Manual", method = "Cash", received = 10 } };
        await ExpectAsync(client, HttpMethod.Post, root + "/pos/sales", Owner, HttpStatusCode.Conflict, Redeem(9), "excess-points");
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
        var redeemed = await Write("/pos/sales", Redeem(5), "redeem");
        Assert.AreEqual(9.95m, redeemed.GetProperty("amount").GetDecimal());
        Assert.AreEqual(12L, redeemed.GetProperty("pointsBalance").GetInt64());
        var redeemedOrder = redeemed.GetProperty("orderId").GetInt64();
        var redeemedLine = redeemed.GetProperty("lines")[0].GetProperty("deliveryItemId").GetInt64();
        await Write($"/pos/sales/{redeemedOrder}/returns", new { shiftId = nextShift,
            lines = new[] { new { deliveryItemId = redeemedLine, quantity = 1 } }, reason = "积分退回" }, "restore-points");
        Assert.AreEqual(8L, (await Read(HttpMethod.Get, "/pos/members/MEMBER-G9")).GetProperty("balance").GetInt64());

        Task<JsonElement> Write(string path, object body, string key) => Read(HttpMethod.Post, path, body, key);

        async Task<JsonElement> Read(HttpMethod method, string path, object? body = null, string? key = null)
        {
            using var response = await SendAsync(client, method, root + path, Owner, body, key);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
    });
}
