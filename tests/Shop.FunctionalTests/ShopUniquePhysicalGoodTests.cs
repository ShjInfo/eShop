using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    private async Task VerifyUniquePhysicalGoodAsync(string scenario,HttpClient api,NpgsqlConnection db,
        long warehouseId,Random random,Func<JsonElement, Guid, Task> pay,Func<Func<Task<bool>>, Task> wait)
    {
        const string root = "/api/hosted-shops/1";
        const string commerce = root + "/commerce";
        var buyer = Guid.NewGuid();
        var competingBuyer = Guid.NewGuid();
        var chair = scenario == "G02";
        var name = chair ? "二手办公椅" : "二手手机";
        var model = chair ? "人体工学椅 HB-11" : "测试型号 M9 128 GB";
        var condition = chair ? "靠背右侧有划痕，升降正常" : "屏幕左下角有划痕，型号及容量已核对";
        var unitNumber = $"{(chair ? "CHAIR" : "M9-DEMO")}-{random.Next(1000, 10000)}";
        var amount = chair ? RandomPrice(random, 5301, 14499) : RandomPrice(random, 31001, 53999);
        var productId = await CreateStockedDraftAsync(api,name,amount,warehouseId,1);
        var photo = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aOvcAAAAASUVORK5CYII=");
        var offer = new { categoryCode = scenario, unitNumber, model, conditionNote = condition, photo };
        var listingUrl = $"{root}/api/unique-goods/{productId}";
        await ExpectAsync(HttpMethod.Put, listingUrl, buyer, HttpStatusCode.Forbidden, offer);
        await ReadAsync(HttpMethod.Put, listingUrl, Owner, offer);
        await ExpectAsync(HttpMethod.Post, root + "/api/bundles", Owner, HttpStatusCode.BadRequest,
            new { name = "隔离测试套餐", totalPrice = amount * 2, lines = new[] { new { productId, quantity = 2 } } });
        await PublishPhysicalDraftAsync(api,scenario,productId,buyer,amount);
        await ExpectAsync(HttpMethod.Put, commerce + "/cart", buyer, HttpStatusCode.Conflict, new { productId, quantity = 2, expectedRevision = 0 });
        var firstCart = await ReadAsync(HttpMethod.Put, commerce + "/cart", buyer, new { productId, quantity = 1, expectedRevision = 0 });
        Assert.AreEqual(amount, firstCart.GetProperty("total").GetDecimal());
        var version = (await ReadAsync(HttpMethod.Put, listingUrl, Owner, offer with { conditionNote = condition + "，已复核" }))
            .GetProperty("versionId").GetInt64();
        await ExpectAsync(HttpMethod.Post, commerce + "/checkout", buyer, HttpStatusCode.Conflict, Checkout(firstCart, Guid.NewGuid()));
        firstCart = await ReadAsync(HttpMethod.Get, commerce + "/cart", buyer);
        var secondCart = await ReadAsync(HttpMethod.Put, commerce + "/cart", competingBuyer, new { productId, quantity = 1, expectedRevision = 0 });
        Assert.AreEqual(version, firstCart.GetProperty("items")[0].GetProperty("physicalGood").GetProperty("versionId").GetInt64());
        var orderKeys = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var results = await Task.WhenAll(
            SendAsync(api, HttpMethod.Post, commerce + "/checkout", buyer, Checkout(firstCart, orderKeys[0])),
            SendAsync(api, HttpMethod.Post, commerce + "/checkout", competingBuyer, Checkout(secondCart, orderKeys[1])));
        using var firstResult = results[0];
        using var secondResult = results[1];
        Assert.AreEqual(1, results.Count(result => result.StatusCode == HttpStatusCode.OK), await firstResult.Content.ReadAsStringAsync(Ct)
            + " / " + await secondResult.Content.ReadAsStringAsync(Ct));
        Assert.AreEqual(1, results.Count(result => result.StatusCode == HttpStatusCode.Conflict));
        var winningIndex = firstResult.IsSuccessStatusCode ? 0 : 1;
        var orderKey = orderKeys[winningIndex];
        var winner = winningIndex == 0 ? buyer : competingBuyer;
        var nonbuyer = winningIndex == 0 ? competingBuyer : buyer;
        var order = await results[winningIndex].Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.AreEqual(amount, order.GetProperty("total").GetDecimal());
        await pay(order, orderKey);
        var original = await db.QuerySingleAsync<PaperOrderLine>("""
            SELECT o.Id AS OrderId,i.Id AS LineId FROM dbo.ShopOrder o JOIN dbo.ShopOrderItem i ON i.ShopOrderId=o.Id
            WHERE o.ShopOrderKey=@orderKey AND i.PhysicalGoodVersionId=@version AND i.Quantity=1
            """, new { orderKey, version });
        var newerVersion = (await ReadAsync(HttpMethod.Put, listingUrl, Owner, offer with { conditionNote = "此后修订的商品说明" }))
            .GetProperty("versionId").GetInt64();
        var orderView = (await ReadAsync(HttpMethod.Get, $"{commerce}/orders", winner)).EnumerateArray()
            .Single(item => item.GetProperty("requestId").GetGuid() == orderKey);
        var snapshot = orderView.GetProperty("items")[0].GetProperty("physicalGood");
        Assert.AreEqual(condition + "，已复核", snapshot.GetProperty("conditionNote").GetString());
        Assert.AreEqual(model, snapshot.GetProperty("model").GetString());
        Assert.AreEqual(unitNumber[^4..], snapshot.GetProperty("unitNumberSuffix").GetString());
        using (var soldPhoto = await SendAsync(api, HttpMethod.Get, $"{commerce}/unique-goods/photos/{version}", winner))
        {
            Assert.AreEqual(HttpStatusCode.OK, soldPhoto.StatusCode);
            CollectionAssert.AreEqual(photo, await soldPhoto.Content.ReadAsByteArrayAsync(Ct));
        }
        await ExpectAsync(HttpMethod.Get, $"{commerce}/unique-goods/photos/{version}", nonbuyer, HttpStatusCode.NotFound);
        Assert.AreEqual(new StockBalance(0, 0, 0, 0), await StockAsync(db, productId));
        var sales = $"{root}/api/shop/orders/{original.OrderId}";
        await ExpectAsync(HttpMethod.Post, sales + "/deliveries", Owner, HttpStatusCode.Conflict, Ship("WRONG-1000"), "bad-unit-ship");
        var delivery = await ReadAsync(HttpMethod.Post, sales + "/deliveries", Owner, Ship(unitNumber), "unique-unit-ship");
        var deliveryItemId = delivery.GetProperty("items")[0].GetProperty("id").GetInt64();
        var disputePath = $"{commerce}/orders/{orderKey}/dispute";
        var caseView = await ReadAsync(HttpMethod.Post, disputePath, winner,
            new { reason = chair ? "实物另有缺陷，与成交照片不符" : "收到后核对型号和容量与成交资料不符" });
        await ReadAsync(HttpMethod.Post, disputePath + "/evidence", winner,
            new { requestId = Guid.NewGuid(), statement = "申请按成交照片、型号与说明核对，退回原编号实物" });
        await ReadAsync(HttpMethod.Post, $"{root}/api/order-disputes/{orderKey}/evidence", Owner,
            new { requestId = Guid.NewGuid(), statement = "同意核对原订单，按实收原编号退货" });
        var review = $"{root}/api/order-dispute-review/{orderKey}";
        await ExpectAsync(HttpMethod.Get, $"{review}/physical-photo/{newerVersion}", Admin, HttpStatusCode.NotFound);
        using (var reviewerPhoto = await SendAsync(api, HttpMethod.Get, $"{review}/physical-photo/{version}", Admin))
        {
            Assert.AreEqual(HttpStatusCode.OK, reviewerPhoto.StatusCode);
            CollectionAssert.AreEqual(photo, await reviewerPhoto.Content.ReadAsByteArrayAsync(Ct));
        }
        await ExpectAsync(HttpMethod.Post, sales + "/returns", Owner, HttpStatusCode.Conflict, Return("WRONG-1000"), "bad-unit-return");
        Assert.AreEqual(new StockBalance(0, 0, 0, 0), await StockAsync(db, productId));
        var returned = await ReadAsync(HttpMethod.Post, sales + "/returns", Owner, Return(unitNumber), "unique-unit-return");
        var returnKey = returned.GetProperty("returnKey").GetGuid();
        var refundQuote = await ReadAsync(HttpMethod.Post, review + "/return/quote", Admin, new { returnKey });
        Assert.AreEqual(amount, refundQuote.GetProperty("amount").GetDecimal());
        var approved = await ReadAsync(HttpMethod.Post, review + "/return", Admin, new { returnKey, expectedAmount = amount, reason = "确认原实物已退回" });
        var refundKey = approved.GetProperty("refundKey").GetGuid();
        await wait(async () => await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey", new { refundKey }) == 1);
        var closed = await ReadAsync(HttpMethod.Post, review + "/refund", Admin, new { refundKey });
        Assert.AreEqual("closed", closed.GetProperty("state").GetString());
        Assert.AreEqual(new StockBalance(1, 0, 1, 3), await StockAsync(db, productId));
        var ledger = await db.QuerySingleAsync<UniqueGoodProof>("""
            SELECT di.VerifiedUnitNumber AS Shipped,ri.VerifiedUnitNumber AS Returned,o.ConfirmedPaidAmount AS Paid,
                r.Amount AS Refund, r.FundTransactionId AS FundId,l.Id AS InventoryId
            FROM dbo.ShopRefund r JOIN dbo.SalesReturn h ON h.Id=r.SalesReturnId JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
            JOIN dbo.SalesReturnItem ri ON ri.SalesReturnId=h.Id JOIN dbo.SalesDeliveryItem di ON di.Id=ri.SalesDeliveryItemId
            JOIN dbo.InventoryLedger l ON l.SourceId=h.ReturnKey
            WHERE r.RefundKey=@refundKey
            """, new { refundKey });
        Assert.AreEqual(new UniqueGoodProof(unitNumber, unitNumber, amount, amount, ledger.FundId, ledger.InventoryId), ledger);
        TestContext.WriteLine($"UNIQUE_GOOD\t{scenario}\t{orderKey}\t{version}\t{delivery.GetProperty("deliveryKey").GetGuid()}\t{caseView.GetProperty("id").GetGuid()}\t{returnKey}\t{refundKey}\t{amount:F2}\t{ledger.FundId}\t{ledger.InventoryId}");

        object Checkout(JsonElement cart, Guid id) => new
        {
            requestId = id,
            revision = cart.GetProperty("revision").GetInt64(),
            expectedTotal = amount,
            expectedQuote = cart.GetProperty("quote").GetString(),
            shipping = new { recipient = "验收客户", phone = "10000000000", address = "隔离验收地址" }
        };
        object Ship(string number) => new { warehouseId, lines = new[] { new { orderItemId = original.LineId, quantity = 1, unitNumber = number } } };
        object Return(string number) => new { reason = "核对实收", lines = new[] { new { deliveryItemId, quantity = 1, unitNumber = number } } };

        async Task<JsonElement> ReadAsync(HttpMethod method, string path, Guid actor, object? value = null, string? key = null)
        {
            using var response = await SendAsync(api, method, path, actor, value, key);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task ExpectAsync(HttpMethod method, string path, Guid actor, HttpStatusCode status, object? value = null, string? key = null)
        {
            using var response = await SendAsync(api, method, path, actor, value, key);
            Assert.AreEqual(status, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }
    }

    private sealed record UniqueGoodProof(string Shipped, string Returned, decimal Paid, decimal Refund, long FundId, long InventoryId);
}
