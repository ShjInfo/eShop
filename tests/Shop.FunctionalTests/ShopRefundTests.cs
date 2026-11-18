using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    private const string RefundPath = "/api/shop/refunds/callback";
    private const string RefundTestSecret = "isolated-refund-test-signing-key-not-for-production";

    [TestMethod]
    public Task RefundsUpgradeNineToTenPreservesFunds() => WithDatabaseAsync(async db =>
    {
        const string prefix = "Shop.Schema.";
        var assembly = typeof(ShopSchemaMigrator).Assembly;
        await db.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(Version int PRIMARY KEY,Name varchar(200) NOT NULL,Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,AppliedBy varchar(200))
            """);
        var scripts = assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Take(9).ToArray();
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
        await db.ExecuteAsync("""
            INSERT INTO dbo.FundTransaction(TransactionKey,FundAccountId,Direction,Amount,SourceType,SourceId,
                OccurredOnUtc,IdempotencyKey,CreatedBy,BalanceAfter)
            SELECT gen_random_uuid(),Id,1,10,'Opening',gen_random_uuid(),now(),'legacy',@owner,10
            FROM dbo.FundAccount WHERE Kind=2
            """, new { owner = Owner });
        var order = await SeedRefundOrderAsync(db);
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT to_regclass('dbo.shoprefund') IS NOT NULL"));
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 10).ToArray(),
            (await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("SELECT BalanceAfter FROM dbo.FundTransaction WHERE IdempotencyKey='legacy'"));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT RefundedAmount FROM dbo.ShopOrder WHERE Id=@Id", order));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
    });

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public Task RefundsUnshippedReleaseAndConcurrentReplay(int orderStatus) => WithRefundApiAsync(async (db, client, shop) =>
    {
        var order = await SeedRefundOrderAsync(db, orderStatus);
        var product = await db.ExecuteScalarAsync<int>("INSERT INTO dbo.Product(Name,Price,StockQuantity) VALUES('Refund stock',10,0) RETURNING Id");
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var line = await SeedRefundLineAsync(db, order.Id, product);
        await db.ExecuteAsync("""
            INSERT INTO dbo.InventoryBalance(ProductId,WarehouseId,QuantityOnHand,AverageCost,InventoryAmount)
            VALUES(@product,@warehouse,10,5,50);
            SELECT * FROM dbo.inventory_reserve(@id,@line,@product::bigint,@warehouse,4,now()+interval '1 day');
            """, new { order.Id, line, product, warehouse });
        var input = Refund(shop, order.Key, 40);
        using (var unsigned = await client.PostAsJsonAsync(RefundPath, input, Ct))
            Assert.AreEqual(HttpStatusCode.Unauthorized, unsigned.StatusCode);
        using (var wrongShop = await SendRefundAsync(client, input with { ShopKey = Guid.NewGuid() }))
            Assert.AreEqual(HttpStatusCode.Conflict, wrongShop.StatusCode);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false WHERE Id=1");
        using (var unopened = await SendRefundAsync(client, input))
            Assert.AreEqual(HttpStatusCode.Conflict, unopened.StatusCode);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=true WHERE Id=1");
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit ADD CONSTRAINT RefundAuditFailure CHECK (EntityType<>'ShopRefund')");
        await Assert.ThrowsExactlyAsync<PostgresException>(() => SendRefundAsync(client, input));
        Assert.AreEqual(4m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityReserved FROM dbo.InventoryBalance WHERE ProductId=@product", new { product }));
        Assert.AreEqual(orderStatus, await db.ExecuteScalarAsync<int>("SELECT OrderStatus FROM dbo.ShopOrder WHERE Id=@Id", order));
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit DROP CONSTRAINT RefundAuditFailure");
        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ReadRefundAsync(client, input)));
        Assert.IsTrue(responses.All(response => response == responses[0]));
        Assert.AreEqual(40m, responses[0].PrepaidAmount);
        Assert.AreEqual(0m, responses[0].ReceivableAmount);
        using (var conflict = await SendRefundAsync(client, input with { Amount = 39 }))
            Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.AreEqual(4, await db.ExecuteScalarAsync<int>("SELECT OrderStatus FROM dbo.ShopOrder WHERE Id=@Id", order));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT RefundStatus FROM dbo.ShopOrder WHERE Id=@Id", order));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityReserved FROM dbo.InventoryBalance WHERE ProductId=@product", new { product }));
        Assert.AreEqual(10m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product", new { product }));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction WHERE SourceType='Refund'"));
        var systemActor = new Guid("63ce4f5b-ec64-47d5-a313-b58e53f31b9d");
        Assert.AreEqual(systemActor, await db.ExecuteScalarAsync<Guid>(
            "SELECT CreatedBy FROM dbo.FundTransaction WHERE SourceType='Refund' AND SourceId=@RefundKey", input));
        CollectionAssert.AreEqual(new Guid?[] { systemActor, systemActor },
            (await db.QueryAsync<Guid?>("""
                SELECT OperatorId FROM dbo.DocumentAudit WHERE EntityId=@RefundKey
                    AND EntityType IN ('FundTransaction','ShopRefund')
                """, input)).ToArray());
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsReceivable"));
        var voucherOrder = $"order:{order.Id}";
        await AssertBusinessVoucherAsync(db, client, "Refund", input.RefundKey,
            [new("2203", 40m, AuxiliaryKey: voucherOrder), new("1012", -40m, AuxiliaryKey: voucherOrder)]);
    });

    [TestMethod]
    public Task RefundsReturnedGoodsSettleReceivableAndRejectOverRefund() => WithRefundApiAsync(async (db, client, shop) =>
    {
        var order = await SeedRefundOrderAsync(db);
        var other = await SeedRefundOrderAsync(db);
        var returnKey = await SeedRefundReturnAsync(db, order.Id);
        var input = Refund(shop, order.Key, 10, returnKey);
        using (var missingReturn = await SendRefundAsync(client, input with { ReturnKey = null, Amount = 40 }))
            Assert.AreEqual(HttpStatusCode.Conflict, missingReturn.StatusCode);
        using (var wrongOrder = await SendRefundAsync(client, input with { PlatformShopOrderKey = other.Key }))
            Assert.AreEqual(HttpStatusCode.Conflict, wrongOrder.StatusCode);
        using (var tooMuch = await SendRefundAsync(client, input with { Amount = 10.01m }))
            Assert.AreEqual(HttpStatusCode.Conflict, tooMuch.StatusCode);
        var posted = await ReadRefundAsync(client, input);
        Assert.AreEqual(10m, posted.ReceivableAmount);
        Assert.AreEqual(posted, await ReadRefundAsync(client, input));
        var voucherOrder = $"order:{order.Id}";
        await AssertBusinessVoucherAsync(db, client, "Refund", input.RefundKey,
            [new("1122", 10m, AuxiliaryKey: voucherOrder), new("1012", -10m, AuxiliaryKey: voucherOrder)]);
        var endpoint = $"/api/shop/refunds/orders/{order.Id}";
        var account = await ReadAsync<ShopRefundAccount>(client, HttpMethod.Get, endpoint);
        Assert.AreEqual(40m, account.ReceivableAmount);
        Assert.AreEqual(30m, account.ReceivableSettled);
        Assert.AreEqual(10m, account.ReceivableRefunded);
        Assert.AreEqual(0m, account.PrepaidAmount);
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT RefundStatus FROM dbo.SalesReturn WHERE ReturnKey=@returnKey", new { returnKey }));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        var accountant = Guid.NewGuid();
        var cashier = Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@accountant,'Accountant'),(@cashier,'Cashier')",
            new { accountant, cashier });
        Assert.AreEqual(10m, (await ReadAsync<ShopRefundAccount>(client, HttpMethod.Get, endpoint, actor: accountant)).RefundedAmount);
        using var denied = await SendAsync(client, HttpMethod.Get, endpoint, null, null, cashier);
        Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
    });

    [TestMethod]
    public Task RefundsCumulativeOverRefundAndAuditFailureRollback() => WithRefundApiAsync(async (db, client, shop) =>
    {
        var order = await SeedRefundOrderAsync(db);
        var input = Refund(shop, order.Key, 25);
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit ADD CONSTRAINT RefundAuditFailure CHECK (EntityType<>'ShopRefund')");
        var error = await Assert.ThrowsExactlyAsync<PostgresException>(() => SendRefundAsync(client, input));
        Assert.AreEqual(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopRefund"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOperationRequest WHERE Operation='PlatformRefund'"));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT RefundedAmount FROM dbo.ShopOrder WHERE Id=@Id", order));
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit DROP CONSTRAINT RefundAuditFailure");
        var posted = await ReadRefundAsync(client, input);
        Assert.AreEqual(25m, posted.PrepaidAmount);
        var competing = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            SendRefundAsync(client, input with { RefundKey = Guid.NewGuid(), Amount = 10 })));
        try
        {
            CollectionAssert.AreEquivalent(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict },
                competing.Select(response => response.StatusCode).ToArray());
        }
        finally { foreach (var response in competing) response.Dispose(); }
        var totals = await ReadAsync<ShopRefundAccount>(client, HttpMethod.Get, $"/api/shop/refunds/orders/{order.Id}");
        Assert.AreEqual(35m, totals.RefundedAmount);
        Assert.AreEqual(5m, totals.PrepaidAmount);
    });

    private Task WithRefundApiAsync(Func<NpgsqlConnection, HttpClient, Guid, Task> test) => WithDatabaseAsync(async db =>
    {
        await ShopSchemaMigrator.EnsureAsync(db, Ct);
        var shop = Guid.NewGuid();
        await SeedShopAsync(db, 1, shop, Owner);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["RefundCallbacks:ShopSecret"] = RefundTestSecret;
        AddAuthentication(builder.Services);
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        var repository = new ShopOperationsRepository(db.ConnectionString);
        app.MapGroup("").MapHostedShopOperations(_ => repository);
        app.MapShopRefundCallback((_, _) => Task.FromResult(repository));
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        await test(db, client, shop);
    });

    private static async Task<RefundOrderFixture> SeedRefundOrderAsync(NpgsqlConnection db, int orderStatus = 1)
    {
        var key = Guid.NewGuid();
        var id = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey,PlatformShopOrderKey,OrderNumber,CurrencyCode,Subtotal,PayableAmount,OrderStatus)
            VALUES(@key,@key,@number,'CNY',40,40,@orderStatus) RETURNING Id
            """, new { key, number = "RF" + key.ToString("N"), orderStatus });
        return new(id, key);
    }

    private static Task<long> SeedRefundLineAsync(NpgsqlConnection db, long orderId, int? product = null) =>
        db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal)
            VALUES(@orderId,@product,gen_random_uuid(),'Fixture',10,4,40) RETURNING Id
            """, new { orderId, product });

    private static async Task<Guid> SeedRefundReturnAsync(NpgsqlConnection db, long orderId)
    {
        var line = await SeedRefundLineAsync(db, orderId);
        var key = Guid.NewGuid();
        await db.ExecuteAsync("""
            WITH delivery AS (
                INSERT INTO dbo.SalesDelivery(DeliveryKey,DeliveryNumber,ShopOrderId,WarehouseId,Status,DeliveredOnUtc,IdempotencyKey)
                SELECT gen_random_uuid(),@number,@orderId,Id,1,now(),@number FROM dbo.Warehouse WHERE IsDefault RETURNING Id,WarehouseId
            ), detail AS (
                INSERT INTO dbo.SalesDeliveryItem(DeliveryItemKey,SalesDeliveryId,ShopOrderItemId,Quantity)
                SELECT gen_random_uuid(),Id,@line,4 FROM delivery RETURNING Id
            ), sale_return AS (
                INSERT INTO dbo.SalesReturn(ReturnKey,ReturnNumber,ShopOrderId,WarehouseId,Status,RefundStatus,IdempotencyKey)
                SELECT @key,@number,@orderId,WarehouseId,1,1,@number FROM delivery RETURNING Id
            )
            INSERT INTO dbo.SalesReturnItem(ReturnItemKey,SalesReturnId,SalesDeliveryItemId,ShopOrderItemId,Quantity)
            SELECT gen_random_uuid(),sale_return.Id,detail.Id,@line,1 FROM sale_return CROSS JOIN detail
            """, new { orderId, line, key, number = key.ToString("N") });
        return key;
    }

    private static ShopRefundConfirmation Refund(Guid shop, Guid order, decimal amount, Guid? returnKey = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), shop, order, returnKey, amount, 40, "CNY", "Succeeded", now.AddMinutes(-1), now);
    }

    private async Task<ShopRefundResult> ReadRefundAsync(HttpClient client, ShopRefundConfirmation input, string path = RefundPath)
    {
        using var response = await SendRefundAsync(client, input, path);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ShopRefundResult>(Ct))!;
    }

    private async Task<HttpResponseMessage> SendRefundAsync(HttpClient client, ShopRefundConfirmation input, string path = RefundPath)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var body = JsonSerializer.SerializeToUtf8Bytes(input, ShopRefundSignature.Json);
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add(ShopRefundSignature.TimestampHeader, timestamp);
        request.Headers.Add(ShopRefundSignature.SignatureHeader,
            Convert.ToHexString(ShopRefundSignature.Sign(RefundTestSecret, timestamp, path, body)));
        return await client.SendAsync(request, Ct);
    }

    private sealed record RefundOrderFixture(long Id, Guid Key);
}
