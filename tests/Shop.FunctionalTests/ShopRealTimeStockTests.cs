using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PosLastItemOnlySellsOnceAndRefundRestoresStock(bool hosted) => WithShopsAsync(async fixture =>
    {
        await using var host = hosted ? await OpenHostedAsync(fixture) : null;
        using var direct = hosted ? null : OpenDirect("ShopHost.Runtime", fixture.FirstShop);
        using var client = hosted ? host!.GetTestClient() : direct!.CreateClient();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var (product, warehouse) = await SeedRealTimeProductAsync(db, 1);
        var pos = (hosted ? "/api/hosted-shops/1" : "") + "/api/shop/pos";
        var terminal = await Read<PosTerminal>(HttpMethod.Post, pos + "/terminals", Owner, new PosTerminalInput(Guid.NewGuid(), "F4", warehouse), "new");
        var shift = await Read<PosShift>(HttpMethod.Post, pos + "/shifts", Owner, new PosOpenShift(Guid.NewGuid(), terminal.Id, 0), "open");
        var threshold = pos + $"/terminals/{terminal.Id}/products/{product}/reorder-point";
        await Read<PosLowStock>(HttpMethod.Put, threshold, Owner, new PosReorderPoint(1), "threshold");
        Assert.IsEmpty(await LowStock());
        var sales = Enumerable.Range(0, 10).Select(_ =>
            new PosSaleInput(Guid.NewGuid(), shift.Id, [new(product, 1)], new("Manual", "Cash", 10m))).ToArray();
        var results = await Task.WhenAll(sales.Select(sale => SendAsync(client, HttpMethod.Post, pos + "/sales", Owner,
            sale, sale.SaleKey.ToString("N"))));
        try
        {
            var winner = results.Single(r => r.StatusCode == HttpStatusCode.OK);
            var receipt = (await winner.Content.ReadFromJsonAsync<PosReceipt>(Ct))!;
            foreach (var loser in results.Where(r => r != winner))
            {
                Assert.AreEqual(HttpStatusCode.Conflict, loser.StatusCode, await loser.Content.ReadAsStringAsync(Ct));
                using var problem = JsonDocument.Parse(await loser.Content.ReadAsStringAsync(Ct));
                Assert.AreEqual("insufficient_stock", problem.RootElement.GetProperty("type").GetString());
            }
            Assert.AreEqual(0m, (await StockAsync(db, product)).Available);
            Assert.AreEqual(0m, (await LowStock()).Single().Available);
            Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryReservation"));
            var same = sales.Single(sale => sale.SaleKey == receipt.SaleKey);
            var replay = await Read<PosReceipt>(HttpMethod.Post, pos + "/sales", Owner, same, same.SaleKey.ToString("N"));
            Assert.AreEqual(receipt.OrderId, replay.OrderId);
            Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE SourceType='SalesDelivery'"));
            var body = new PosRefundInput(shift.Id, [new(receipt.Lines.Single().DeliveryItemId, 1)], "可售");
            await Read<PosRefundResult>(HttpMethod.Post, pos + $"/sales/{receipt.OrderId}/returns", Owner, body, "return");
            await Read<PosRefundResult>(HttpMethod.Post, pos + $"/sales/{receipt.OrderId}/returns", Owner, body, "return");
            Assert.AreEqual(new StockBalance(1, 0, 1, 3), await StockAsync(db, product));
            Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE SourceType='SalesReturn'"));
            Assert.IsEmpty(await LowStock());
        }
        finally { foreach (var response in results) response.Dispose(); }

        Task<PosLowStock[]> LowStock() => Read<PosLowStock[]>(HttpMethod.Get, pos + $"/terminals/{terminal.Id}/low-stock", Owner);
        async Task<T> Read<T>(HttpMethod method, string path, Guid actor, object? body = null, string? key = null)
        {
            using var response = await SendAsync(client, method, path, actor, body, key);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });

    [TestMethod]
    public Task HostedPaymentConsumesReservationOnceAndExpiredPaymentRequiresRefund() => WithShopsAsync(async fixture =>
    {
        await using var host = await OpenHostedAsync(fixture);
        using var client = host.GetTestClient();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        var (product, warehouse) = await SeedRealTimeProductAsync(db, 3);
        var secret = Guid.NewGuid().ToString("N");
        host.Services.GetRequiredService<IConfiguration>()["StockPayments:ShopSecret"] = secret;
        var shopKey = await db.ExecuteScalarAsync<Guid>("SELECT ShopInstanceKey FROM dbo.ShopInstance");
        const string prefix = "/api/hosted-shops/1";
        const string callback = prefix + "/api/shop/stock-payments/callback";
        const string cartPath = prefix + "/commerce/cart";
        var customer = Guid.NewGuid();
        var paid = await Checkout();
        Assert.IsNotNull(paid.StockPaymentDeadline);
        Assert.AreEqual(new StockBalance(3, 1, 2, 9), await StockAsync(db, product));
        var paidInput = new OnlineStockPaymentInput(Guid.NewGuid(), shopKey, paid.RequestId, paid.CurrencyCode, paid.Total,
            DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var id = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.ShopOrder WHERE ShopOrderKey=@RequestId", paid);
        var item = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.ShopOrderItem WHERE ShopOrderId=@id", new { id });
        var deliveryPath = prefix + $"/api/shop/orders/{id}/deliveries";
        var delivery = new ShopSalesDeliveryRequest(warehouse, null, null, [new(item,1)]);
        await ExpectAsync(client, HttpMethod.Post, deliveryPath, Owner, HttpStatusCode.Conflict, delivery, "before-paid");
        await ExpectAsync(client, HttpMethod.Post, callback, Owner, HttpStatusCode.Unauthorized, paidInput);
        Assert.AreEqual("Applied", (await Confirm(paidInput)).Status);
        Assert.AreEqual("Applied", (await Confirm(paidInput)).Status);
        Assert.AreEqual(10L, await db.ExecuteScalarAsync<long>("SELECT Balance FROM dbo.MemberPointAccount WHERE PersonId IS NOT NULL"));
        Assert.AreEqual(new StockBalance(2, 0, 2, 6), await StockAsync(db, product));
        await Read<ShopSalesDeliveryResult>(HttpMethod.Post, deliveryPath, Owner, delivery, "shipped");
        Assert.AreEqual(new StockBalance(2, 0, 2, 6), await StockAsync(db, product));
        Assert.AreEqual(3m, await db.ExecuteScalarAsync<decimal>("SELECT CostAmount FROM dbo.ShopOrderItem WHERE Id=@item", new { item }));

        var canceled = await Checkout();
        Assert.AreEqual(1m, (await StockAsync(db, product)).Reserved);
        var cancel = await Read<StockCheckout>(HttpMethod.Post, prefix + $"/commerce/orders/{canceled.RequestId}/cancel", customer);
        Assert.AreEqual(4, cancel.OrderStatus);
        Assert.AreEqual(new StockBalance(2, 0, 2, 6), await StockAsync(db, product));
        var expired = await Checkout();
        await db.ExecuteAsync("UPDATE dbo.ShopOrder SET StockPaymentDeadline=now()-interval '1 second' WHERE ShopOrderKey=@RequestId", expired);
        await ShopOnlineStock.ExpireOrdersAsync(db, 10, Ct);
        Assert.AreEqual(new StockBalance(2, 0, 2, 6), await StockAsync(db, product));
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>("""
            SELECT r.Status::int FROM dbo.InventoryReservation r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@RequestId
            """, expired));
        var late = paidInput with { PaymentKey = Guid.NewGuid(), OrderKey = expired.RequestId };
        Assert.AreEqual("RefundRequired", (await Confirm(late)).Status);
        Assert.AreEqual("RefundRequired", (await Confirm(late)).Status);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.OnlineStockPayment WHERE Status='RefundRequired'"));

        var refundable = await Checkout();
        var refundPayment = paidInput with { PaymentKey = Guid.NewGuid(), OrderKey = refundable.RequestId };
        Assert.AreEqual("Applied", (await Confirm(refundPayment)).Status);
        Assert.AreEqual(new StockBalance(1, 0, 1, 3), await StockAsync(db, product));
        var refund = new ShopRefundConfirmation(Guid.NewGuid(), shopKey, refundable.RequestId, null, refundable.Total,
            refundable.Total, "CNY", "Succeeded", paidInput.PaidAt, paidInput.PaidAt);
        await ShopRefunds.ApplyAsync(db, refund, Ct);
        await ShopRefunds.ApplyAsync(db, refund, Ct);
        Assert.AreEqual(10L, await db.ExecuteScalarAsync<long>("SELECT Balance FROM dbo.MemberPointAccount WHERE PersonId IS NOT NULL"));
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointTransaction"));
        Assert.AreEqual(new StockBalance(2, 0, 2, 6), await StockAsync(db, product));

        var pointOrder = await Checkout(10);
        Assert.AreEqual(9.90m, pointOrder.Total);
        Assert.AreEqual(0L, await db.ExecuteScalarAsync<long>("SELECT Balance FROM dbo.MemberPointAccount WHERE PersonId IS NOT NULL"));
        await Read<StockCheckout>(HttpMethod.Post, prefix + $"/commerce/orders/{pointOrder.RequestId}/cancel", customer);
        Assert.AreEqual(10L, await db.ExecuteScalarAsync<long>("SELECT Balance FROM dbo.MemberPointAccount WHERE PersonId IS NOT NULL"));

        async Task<StockCheckout> Checkout(long points = 0)
        {
            var cart = await Read<StockCart>(HttpMethod.Get, cartPath, customer);
            var changed = await Read<StockCart>(HttpMethod.Put, cartPath, customer, new { productId = (int)product, quantity = 1, expectedRevision = cart.Revision });
            return await Read<StockCheckout>(HttpMethod.Post, prefix + "/commerce/checkout", customer,
                new { requestId = Guid.NewGuid(), revision = changed.Revision, expectedTotal = 10 - points / 100m, redeemPoints = points,
                    shipping = new { recipient = "F4 fixture", phone = "13000000000", address = "fixture" } });
        }

        async Task<OnlineStockPaymentResult> Confirm(OnlineStockPaymentInput input)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(input, ShopRefundSignature.Json);
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            using var request = new HttpRequestMessage(HttpMethod.Post, callback) { Content = new ByteArrayContent(payload) };
            request.Headers.Add(OnlineStockPaymentSignature.TimestampHeader, timestamp);
            request.Headers.Add(OnlineStockPaymentSignature.SignatureHeader,
                Convert.ToHexString(OnlineStockPaymentSignature.Sign(secret, timestamp, callback, payload)));
            using var response = await client.SendAsync(request, Ct);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<OnlineStockPaymentResult>(Ct))!;
        }

        async Task<T> Read<T>(HttpMethod method, string path, Guid actor, object? body = null, string? key = null)
        {
            using var response = await SendAsync(client, method, path, actor, body, key);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });

    private async Task<(long Product, long Warehouse)> SeedRealTimeProductAsync(NpgsqlConnection db, int quantity)
    {
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.Product(Name,Price,TrackInventory,Published) VALUES('F4 fixture',10,true,true) RETURNING Id
            """);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,
                extract(month FROM now() AT TIME ZONE 'UTC')::int) ON CONFLICT DO NOTHING;
            SELECT dbo.inventory_post(@product,@warehouse,@quantity,3,'Initial',gen_random_uuid(),NULL,@seedKey,NULL,NULL);
            """, new { warehouse, product, quantity, seedKey = $"f4-fixture-{product}" }, cancellationToken: Ct));
        return (product, warehouse);
    }

    private static Task<StockBalance> StockAsync(NpgsqlConnection db, long product) => db.QuerySingleAsync<StockBalance>("""
        SELECT QuantityOnHand OnHand,QuantityReserved Reserved,QuantityAvailable Available,InventoryAmount Cost
        FROM dbo.InventoryBalance WHERE ProductId=@product
        """, new { product });

    private sealed record StockCart(long Revision);
    private sealed record StockCheckout(Guid RequestId, decimal Total, string CurrencyCode, int OrderStatus, DateTime? StockPaymentDeadline);
    private sealed record StockBalance(decimal OnHand, decimal Reserved, decimal Available, decimal Cost);
}
