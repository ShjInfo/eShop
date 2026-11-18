using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    private const string Funds = "/api/shop/funds";

    [TestMethod]
    public Task FundsUpgradeFromEightKeepsExistingRowsAndSeedsAccountsOnce() => WithDatabaseAsync(async db =>
    {
        const string prefix = "Shop.Schema.";
        var assembly = typeof(ShopSchemaMigrator).Assembly;
        await db.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(Version int PRIMARY KEY,Name varchar(200) NOT NULL,Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,AppliedBy varchar(200));
            """);
        var scripts = assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Take(8).ToArray();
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
        await db.ExecuteAsync("INSERT INTO dbo.CatalogSupplier(Name,Contact,Phone) VALUES('Legacy','Test','000')");
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT to_regclass('dbo.fundaccount') IS NOT NULL"));
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 9).ToArray(),
            (await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        CollectionAssert.AreEqual(new[] { "CASH", "PLATFORM" },
            (await db.QueryAsync<string>("SELECT Name FROM dbo.FundAccount WHERE IsDefault AND IsActive ORDER BY Id")).ToArray());
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.CatalogSupplier WHERE Name='Legacy'"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
    });

    [TestMethod]
    public Task FundsAccountsBalancesAndReversalsAreAudited() => WithApiAsync(async (db, client, _) =>
    {
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false WHERE Id=1");
        var accounts = await ReadAsync<ShopFundAccount[]>(client, HttpMethod.Get, Funds + "/accounts", actor: Viewer);
        Assert.HasCount(2, accounts);
        var create = new ShopFundAccountCreate(Guid.NewGuid(), "Bank", 1, "Example", "SYNTHETIC1234", false);
        var account = await ReadAsync<ShopFundAccount>(client, HttpMethod.Post, Funds + "/accounts", create);
        Assert.AreEqual("1234", account.AccountNoLastFour);
        var edit = new ShopFundAccountUpdate(account.Id, account.RowVersion, "Operating", 1, "Example", null, false);
        var updated = await ReadAsync<ShopFundAccount>(client, HttpMethod.Put, Funds + "/accounts", edit);
        Assert.AreEqual("1234", updated.AccountNoLastFour);
        await ErrorAsync(client, HttpMethod.Put, Funds + "/accounts", 409, "stale_version", edit);

        var start = DateTimeOffset.Parse("2026-10-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var opening = new ShopFundPost(Guid.NewGuid(), account.Id, 10m, "Opening", OccurredOnUtc: start);
        await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/receipts", opening);
        var receipt = new ShopFundPost(Guid.NewGuid(), account.Id, 2.3456m, OccurredOnUtc: start.AddDays(1));
        await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/receipts", receipt);
        var payment = new ShopFundPost(Guid.NewGuid(), account.Id, 15m, OccurredOnUtc: start.AddDays(2));
        var paid = await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/payments", payment);
        Assert.IsTrue(paid.Overdrawn);
        Assert.AreEqual(-2.6544m, paid.BalanceAfter);
        var period = $"?accountId={account.Id}&from=2026-10-02&to=2026-10-04";
        var balances = await ReadAsync<ShopFundBalance[]>(client, HttpMethod.Get, Funds + "/balances" + period, actor: Viewer);
        Assert.AreEqual(new ShopFundBalance(updated, 10m, 2.3456m, 15m, -2.6544m), balances.Single());
        var page = await ReadAsync<ShopFundTransactionPage>(client, HttpMethod.Get,
            Funds + "/transactions" + period + "&sourceType=ManualPayment&pageSize=1");
        Assert.AreEqual(1L, page.Total);
        Assert.AreEqual(paid, page.Items.Single());

        var disable = new ShopFundAccountToggle(updated.RowVersion, false);
        var disabled = await ReadAsync<ShopFundAccount>(client, HttpMethod.Post, $"{Funds}/accounts/{account.Id}/toggle", disable);
        Assert.IsFalse(disabled.IsActive);
        await ErrorAsync(client, HttpMethod.Post, Funds + "/receipts", 409, "invalid_state", receipt with { TransactionKey = Guid.NewGuid() });
        await ErrorAsync(client, HttpMethod.Post, Funds + "/payments", 409, "invalid_state", payment with { TransactionKey = Guid.NewGuid() });

        var reversePath = $"{Funds}/transactions/{paid.Id}/reverse";
        var reverse = new ShopFundReverse(Guid.NewGuid(), start.AddDays(3), "Correction");
        var reversed = await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, reversePath, reverse);
        Assert.AreEqual<long?>(paid.Id, reversed.ReversesTransactionId);
        Assert.AreEqual(12.3456m, reversed.BalanceAfter);
        Assert.AreEqual(reversed, await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, reversePath, reverse));
        await ErrorAsync(client, HttpMethod.Post, reversePath, 409, "invalid_state", reverse with { TransactionKey = Guid.NewGuid() });
        var restored = await ReadAsync<ShopFundBalance[]>(client, HttpMethod.Get, $"{Funds}/balances?accountId={account.Id}");
        Assert.AreEqual(new ShopFundBalance(disabled, 10m, 17.3456m, 15m, 12.3456m), restored.Single());
        var unfiltered = await ReadAsync<ShopFundTransactionPage>(client, HttpMethod.Get, Funds + "/transactions");
        Assert.AreEqual(4L, unfiltered.Total);
        Assert.AreEqual(paid, await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/payments", payment));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='FundTransaction' AND Action='Reverse'"));
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='FundAccount' AND EntityId=@key", new { key = create.AccountKey }));
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>(
            "SELECT EXISTS(SELECT 1 FROM dbo.DocumentAudit WHERE AfterJson::text LIKE '%SYNTHETIC%')"));
        foreach (var sql in new[] { "UPDATE dbo.FundTransaction SET Remark='changed'", "DELETE FROM dbo.FundTransaction" })
        {
            var immutable = await Assert.ThrowsExactlyAsync<PostgresException>(() => db.ExecuteAsync(sql));
            Assert.AreEqual("55000", immutable.SqlState);
        }
    });

    [TestMethod]
    public Task FundsConcurrentIdempotencyAndRoleBoundaries() => WithApiAsync(async (db, client, _) =>
    {
        var cashier = Guid.NewGuid();
        var accountant = Guid.NewGuid();
        var warehouse = Guid.NewGuid();
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES
            (@cashier,'Cashier'),(@accountant,'Accountant'),(@warehouse,'Warehouse')
            """, new { cashier, accountant, warehouse });
        var accountId = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Name='CASH'");
        var accountsPath = Funds + "/accounts";
        var accounts = await ReadAsync<ShopFundAccount[]>(client, HttpMethod.Get, accountsPath, actor: cashier);
        var cash = accounts.Single(account => account.Id == accountId);
        await ErrorAsync(client, HttpMethod.Post, accountsPath, 403, "forbidden",
            new ShopFundAccountCreate(Guid.NewGuid(), "Denied", 1, null, null, true), actor: cashier);
        await ErrorAsync(client, HttpMethod.Put, accountsPath, 403, "forbidden",
            new ShopFundAccountUpdate(cash.Id, cash.RowVersion, cash.Name, cash.Kind, null, null, false), actor: cashier);
        await ErrorAsync(client, HttpMethod.Post, $"{accountsPath}/{cash.Id}/toggle", 403, "forbidden",
            new ShopFundAccountToggle(cash.RowVersion, false), actor: cashier);
        CollectionAssert.AreEqual(accounts,
            await ReadAsync<ShopFundAccount[]>(client, HttpMethod.Get, accountsPath, actor: cashier));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='FundAccount'"));
        var input = new ShopFundPost(Guid.NewGuid(), accountId, 8.125m);
        var path = Funds + "/receipts";
        foreach (var actor in new[] { Viewer, accountant })
        {
            await ReadAsync<ShopFundAccount[]>(client, HttpMethod.Get, Funds + "/accounts", actor: actor);
            await ErrorAsync(client, HttpMethod.Post, path, 403, "forbidden", input, actor: actor);
        }
        await ErrorAsync(client, HttpMethod.Get, Funds + "/accounts", 403, "forbidden", actor: warehouse);
        await ErrorAsync(client, HttpMethod.Get, Funds + "/accounts", 403, "forbidden", actor: Guid.NewGuid());
        await ErrorAsync(client, HttpMethod.Post, path, 400, "validation_error", input with { Amount = 0.00001m });
        await ErrorAsync(client, HttpMethod.Post, Funds + "/payments", 400, "validation_error",
            input with { SourceType = "PurchasePayment" });
        var tasks = Enumerable.Range(0, 8).Select(_ => ReadAsync<ShopFundTransaction>(
            client, HttpMethod.Post, path, input, "cashier-post", cashier));
        var results = await Task.WhenAll(tasks);
        Assert.IsTrue(results.All(result => result == results[0]));
        Assert.AreEqual(cashier, results[0].CreatedBy);
        Assert.AreEqual(results[0], await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, path, input, "alias", cashier));
        await ErrorAsync(client, HttpMethod.Post, path, 409, "duplicate_request", input with { Amount = 9m }, "cashier-post");
        await ErrorAsync(client, HttpMethod.Post, path, 409, "duplicate_request", input with { TransactionKey = Guid.NewGuid() }, "alias");
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='FundTransaction'"));
        var paid = await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/payments",
            new ShopFundPost(Guid.NewGuid(), accountId, 1m), actor: cashier);
        Assert.AreEqual(cashier, paid.CreatedBy);
        var reversed = await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post,
            $"{Funds}/transactions/{paid.Id}/reverse", new ShopFundReverse(Guid.NewGuid()), actor: cashier);
        Assert.AreEqual(8.125m, reversed.BalanceAfter);
    });

    [TestMethod]
    public Task FundsWriteGateAndAuditFailureRollBackPosting() => WithApiAsync(async (db, client, _) =>
    {
        var accountId = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Name='CASH'");
        var input = new ShopFundPost(Guid.NewGuid(), accountId, 5m);
        var path = Funds + "/receipts";
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2 WHERE Id=1");
        await ErrorAsync(client, HttpMethod.Post, path, 423, "shop_write_paused", input, "retry");
        await ReadAsync<ShopFundAccount[]>(client, HttpMethod.Get, Funds + "/accounts");
        await db.ExecuteAsync("""
            UPDATE dbo.ShopInstance SET WriteMode=0 WHERE Id=1;
            ALTER TABLE dbo.DocumentAudit ADD CONSTRAINT RejectFundAudit CHECK (EntityType<>'FundTransaction');
            """);
        var error = await Assert.ThrowsExactlyAsync<PostgresException>(
            () => SendAsync(client, HttpMethod.Post, path, input, "retry", Owner));
        Assert.AreEqual(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransactionRequest"));
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit DROP CONSTRAINT RejectFundAudit");
        Assert.AreEqual(5m, (await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, path, input, "retry")).BalanceAfter);
    });

    private async Task AssertFundsHostAsync(HttpClient client, string prefix, Guid cashier)
    {
        var accounts = await ReadAsync<ShopFundAccount[]>(client, HttpMethod.Get, prefix + Funds + "/accounts", actor: Viewer);
        var cash = accounts.Single(account => account.Kind == 0);
        var request = new ShopFundPost(Guid.NewGuid(), cash.Id, 1m);
        var receiptPath = prefix + Funds + "/receipts";
        await ErrorAsync(client, HttpMethod.Post, receiptPath, 403, "forbidden", request, actor: Viewer);
        await ErrorAsync(client, HttpMethod.Post, prefix + Funds + $"/accounts/{cash.Id}/toggle",
            403, "forbidden", new ShopFundAccountToggle(cash.RowVersion, false),
            actor: cashier);
        Assert.AreEqual(request.TransactionKey,
            (await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, receiptPath, request, actor: cashier)).TransactionKey);
    }
}
