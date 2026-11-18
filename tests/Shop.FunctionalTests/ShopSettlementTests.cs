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
    private const string SettlementRoot = "/api/shop/settlements";
    private const string SettlementCallback = SettlementRoot + "/callback";
    private const string SettlementTestSecret = "isolated-settlement-test-key-not-for-production";

    [TestMethod]
    public Task SettlementsUpgradeTenToElevenPreservesLegacyMirror() => WithDatabaseAsync(async db =>
    {
        const string prefix = "Shop.Schema.";
        var assembly = typeof(ShopSchemaMigrator).Assembly;
        await db.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(Version int PRIMARY KEY,Name varchar(200) NOT NULL,Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,AppliedBy varchar(200))
            """);
        var scripts = assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Take(10).ToArray();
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

        var shop = Guid.NewGuid();
        await SeedShopAsync(db, 1, shop, Owner);
        var order = await SeedRefundOrderAsync(db);
        var push = SettlementPush(shop, order.Key);
        await db.ExecuteAsync("""
            INSERT INTO dbo.SettlementMirror(SettlementKey,PlatformOrderGroupKey,PlatformShopOrderKey,GrossAmount,
                PlatformFee,RefundAmount,NetAmount,CurrencyCode,PlatformCreatedOnUtc)
            VALUES(@SettlementKey,@PlatformOrderGroupKey,@PlatformShopOrderKey,100,5,20,75,'CNY',@created)
            """, new { push.SettlementKey, push.PlatformOrderGroupKey, push.PlatformShopOrderKey, created = push.PlatformCreatedOnUtc.UtcDateTime });
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 11).ToArray(),
            (await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        Assert.AreEqual(75m, await db.ExecuteScalarAsync<decimal>("SELECT NetAmount FROM dbo.SettlementMirror"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
    });

    [TestMethod]
    public Task SettlementsReconcileNetAgainstActualWithoutPostingFeesOrRefundTwice() => WithSettlementApiAsync(async (db, client, shop) =>
    {
        var order = await SeedRefundOrderAsync(db);
        await db.ExecuteAsync("""
            UPDATE dbo.ShopOrder SET PayableAmount=100,Subtotal=100 WHERE Id=@Id;
            INSERT INTO dbo.PaymentAllocationMirror(AllocationKey,PlatformPaymentKey,PlatformOrderGroupKey,PlatformShopOrderKey,
                PaymentMethod,Amount,CurrencyCode,PaymentStatus,PlatformCreatedOnUtc)
            VALUES(gen_random_uuid(),gen_random_uuid(),@key,@key,'Fixture',100,'CNY',30,now())
            """, order);
        await ReadRefundAsync(client, Refund(shop, order.Key, 20) with { PaidAmount = 100 });
        var push = SettlementPush(shop, order.Key);
        using (var unsigned = await client.PostAsJsonAsync(SettlementCallback, push, Ct))
            Assert.AreEqual(HttpStatusCode.Unauthorized, unsigned.StatusCode);
        using (var crossShop = await SendSettlementAsync(client, push with { ShopKey = Guid.NewGuid() }))
            Assert.AreEqual(HttpStatusCode.Conflict, crossShop.StatusCode);
        using (var wrongOrderGroup = await SendSettlementAsync(client, push with { PlatformOrderGroupKey = Guid.NewGuid() }))
            Assert.AreEqual(HttpStatusCode.Conflict, wrongOrderGroup.StatusCode);
        using (var invalid = await SendSettlementAsync(client, push with { NetAmount = 76 }))
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);

        var pending = await ReadSettlementAsync(client, push);
        Assert.AreEqual(75m, pending.ExpectedAmount);
        Assert.AreEqual(0m, pending.ActualAmount);
        Assert.IsNull(pending.DifferenceStatus);
        Assert.IsNull(pending.FundTransactionId);
        var paid = push with { PaidAmount = 74, SettledOnUtc = push.PlatformCreatedOnUtc.AddMinutes(1) };
        var replies = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ReadSettlementAsync(client, paid)));
        Assert.IsTrue(replies.All(reply => reply == replies[0]));
        var final = replies[0];
        Assert.AreEqual(74m, final.ActualAmount);
        Assert.AreEqual(1m, final.DifferenceAmount);
        Assert.AreEqual(0, final.DifferenceStatus);
        Assert.IsNotNull(final.FundTransactionId);
        Assert.AreEqual(final, await ReadSettlementAsync(client, push));
        using (var changed = await SendSettlementAsync(client, paid with { PlatformFee = 6, NetAmount = 74 }))
            Assert.AreEqual(HttpStatusCode.Conflict, changed.StatusCode);
        using (var changed = await SendSettlementAsync(client, paid with { PaidAmount = 75 }))
            Assert.AreEqual(HttpStatusCode.Conflict, changed.StatusCode);

        var detail = await ReadAsync<ShopSettlementDetail>(client, HttpMethod.Get, SettlementRoot + "/" + push.SettlementKey);
        Assert.AreEqual(100m, detail.ConfirmedOrderPayment);
        Assert.AreEqual(20m, detail.PostedOrderRefunds);
        Assert.AreEqual(5m, detail.Settlement.PlatformFee);
        Assert.AreEqual(20m, detail.Settlement.RefundAmount);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SettlementMirror"));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.Voucher WHERE SourceType IN ('Refund','Settlement') AND Status=1 AND TotalDebit=TotalCredit
            """));
        Assert.AreEqual(74m, await db.ExecuteScalarAsync<decimal>("""
            SELECT e.Debit FROM dbo.Voucher v JOIN dbo.VoucherEntry e ON e.VoucherId=v.Id
            JOIN dbo.Account a ON a.Id=e.AccountId WHERE v.SourceType='Settlement' AND a.AccountCode='1012'
            """));
        Assert.AreEqual(74m, await db.ExecuteScalarAsync<decimal>(
            "SELECT Amount FROM dbo.FundTransaction WHERE SourceType='Settlement' AND SourceId=@SettlementKey AND Direction=1", push));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='SettlementMirror' AND Action='Settle'"));

        var matchedOrder = await SeedRefundOrderAsync(db);
        var matched = SettlementPush(shop, matchedOrder.Key);
        var exact = await ReadSettlementAsync(client, matched with
            { PaidAmount = 75, SettledOnUtc = matched.PlatformCreatedOnUtc.AddMinutes(1) });
        Assert.AreEqual(0m, exact.DifferenceAmount);
        Assert.IsNull(exact.DifferenceStatus);

        var zeroOrder = await SeedRefundOrderAsync(db);
        var zero = SettlementPush(shop, zeroOrder.Key);
        var settledZero = await ReadSettlementAsync(client, zero with
            { RefundAmount = 95, NetAmount = 0, PaidAmount = 0, SettledOnUtc = zero.PlatformCreatedOnUtc.AddMinutes(1) });
        Assert.AreEqual(1, settledZero.SettlementStatus);
        Assert.AreEqual(0m, settledZero.DifferenceAmount);
        Assert.IsNull(settledZero.FundTransactionId);
        var voucherOrder = $"order:{order.Id}";
        await AssertBusinessVoucherAsync(db, client, "Settlement", push.SettlementKey,
            [new("1012", 74m, AuxiliaryKey: voucherOrder), new("6601", 5m, AuxiliaryKey: voucherOrder),
             new("1221", 1m, AuxiliaryKey: voucherOrder), new("1122", -80m, AuxiliaryKey: voucherOrder)]);
    });

    [TestMethod]
    public Task SettlementsDifferenceAndCashConfirmationEnforceRolesAndAudit() => WithSettlementApiAsync(async (db, client, shop) =>
    {
        var order = await SeedRefundOrderAsync(db);
        var push = SettlementPush(shop, order.Key);
        var paid = push with { PaidAmount = 70, SettledOnUtc = push.PlatformCreatedOnUtc.AddMinutes(1) };
        var cashier = Guid.NewGuid();
        var accountant = Guid.NewGuid();
        var collection = Guid.NewGuid();
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@cashier,'Cashier'),(@accountant,'Accountant');
            INSERT INTO dbo.CashCollection(CollectionKey,PlatformOrderGroupKey,PlatformShopOrderKey,Amount,
                CurrencyCode,CollectedByGlobalPersonId,CollectedOnUtc)
            VALUES(@collection,@key,@key,30,'CNY',@cashier,now())
            """, new { cashier, accountant, collection, order.Key });
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit ADD CONSTRAINT RejectSettlementAudit CHECK (EntityType<>'SettlementMirror')");
        var failure = await Assert.ThrowsExactlyAsync<PostgresException>(() => SendSettlementAsync(client, paid));
        Assert.AreEqual(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SettlementMirror"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SettlementDifference"));
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit DROP CONSTRAINT RejectSettlementAudit");
        await ReadSettlementAsync(client, paid);

        var resolution = new ShopSettlementResolution("OnHold", "Awaiting evidence");
        var path = $"{SettlementRoot}/{push.SettlementKey}/difference/resolve";
        Assert.AreEqual(1L, (await ReadAsync<ShopSettlementPage>(client, HttpMethod.Get,
            SettlementRoot + "?differenceStatus=0", actor: cashier)).Total);
        await ErrorAsync(client, HttpMethod.Post, path, 403, "forbidden", resolution, actor: cashier);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2 WHERE Id=1");
        await ErrorAsync(client, HttpMethod.Post, path, 423, "shop_write_paused", resolution, actor: accountant);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0 WHERE Id=1");

        var confirmed = await ReadAsync<ShopSettlementSummary>(client, HttpMethod.Post, path, resolution, actor: accountant);
        Assert.AreEqual(1, confirmed.DifferenceStatus);
        Assert.AreEqual(accountant, confirmed.ResolvedBy);
        Assert.IsNotNull(confirmed.ResolvedOnUtc);
        Assert.AreEqual(5m, confirmed.DifferenceAmount);
        Assert.AreEqual(confirmed, await ReadAsync<ShopSettlementSummary>(client, HttpMethod.Post, path, resolution, actor: accountant));
        await ErrorAsync(client, HttpMethod.Post, path, 409, "settlement_difference_resolved", resolution with { DifferenceType = "Deduction" });
        Assert.AreEqual(1L, (await ReadAsync<ShopSettlementPage>(client, HttpMethod.Get,
            SettlementRoot + "?differenceStatus=1", actor: cashier)).Total);

        var cash = await ReadAsync<ShopSettlementCollection[]>(client, HttpMethod.Get,
            $"{SettlementRoot}/orders/{order.Id}/cash-collections", actor: cashier);
        Assert.AreEqual(0, cash.Single().ReconciliationStatus);
        var cashPath = $"{SettlementRoot}/cash-collections/{collection}/reconcile";
        var cashResolution = new ShopSettlementCollectionResolution(2, "Cash matched");
        await ErrorAsync(client, HttpMethod.Post, cashPath, 403, "forbidden", cashResolution, actor: cashier);
        Assert.AreEqual(2, (await ReadAsync<ShopSettlementCollection>(
            client, HttpMethod.Post, cashPath, cashResolution, actor: accountant)).ReconciliationStatus);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.DocumentAudit WHERE OperatorId=@accountant AND
                ((EntityType='SettlementDifference' AND AfterJson->>'Note'='Awaiting evidence')
                 OR (EntityType='CashCollection' AND AfterJson->>'Note'='Cash matched'))
            """, new { accountant }));
    });

    private Task WithSettlementApiAsync(Func<NpgsqlConnection, HttpClient, Guid, Task> test) => WithDatabaseAsync(async db =>
    {
        await ShopSchemaMigrator.EnsureAsync(db, Ct);
        var shop = Guid.NewGuid();
        await SeedShopAsync(db, 1, shop, Owner);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["SettlementCallbacks:ShopSecret"] = SettlementTestSecret;
        builder.Configuration["RefundCallbacks:ShopSecret"] = RefundTestSecret;
        AddAuthentication(builder.Services);
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        var repository = new ShopOperationsRepository(db.ConnectionString);
        app.MapGroup("").MapHostedShopOperations(_ => repository);
        app.MapShopRefundCallback((_, _) => Task.FromResult(repository));
        app.MapShopSettlementCallback((_, _) => Task.FromResult(repository));
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        await test(db, client, shop);
    });

    private static ShopSettlementPush SettlementPush(Guid shop, Guid order) => new(
        Guid.NewGuid(), shop, order, order, 100, 5, 20, 75, "CNY",
        new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), DateTimeOffset.UtcNow.AddMinutes(-2));

    private async Task<ShopSettlementSummary> ReadSettlementAsync(HttpClient client, ShopSettlementPush push,
        string path = SettlementCallback)
    {
        using var response = await SendSettlementAsync(client, push, path);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ShopSettlementSummary>(Ct))!;
    }

    private async Task<HttpResponseMessage> SendSettlementAsync(HttpClient client, ShopSettlementPush push,
        string path = SettlementCallback)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var body = JsonSerializer.SerializeToUtf8Bytes(push, ShopRefundSignature.Json);
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add(ShopSettlementSignature.TimestampHeader, timestamp);
        request.Headers.Add(ShopSettlementSignature.SignatureHeader,
            Convert.ToHexString(ShopSettlementSignature.Sign(SettlementTestSecret, timestamp, path, body)));
        return await client.SendAsync(request, Ct);
    }
}
