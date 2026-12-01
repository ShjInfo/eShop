using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    private const string Accounting = "/api/shop/accounting";
    private const string AccountingNovember = "?year=2026&month=11";

    [TestMethod]
    public Task AccountingUpgradeTwelveToThirteenPreservesExistingDataAndSeedsDefaultsOnce() => WithDatabaseAsync(async db =>
    {
        const string prefix = "Shop.Schema.";
        var assembly = typeof(ShopSchemaMigrator).Assembly;
        await db.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(Version int PRIMARY KEY,Name varchar(200) NOT NULL,Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,AppliedBy varchar(200))
            """);
        var scripts = assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Take(12).ToArray();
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
        await db.ExecuteAsync("UPDATE dbo.FundAccount SET Name='Legacy cash' WHERE Name='CASH'");
        Assert.IsNull(await db.ExecuteScalarAsync<string?>("SELECT to_regclass('dbo.account')::text"));
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 13).ToArray(),
            (await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        Assert.IsGreaterThanOrEqualTo(28, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Account"));
        Assert.AreEqual(13, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.AccountMapping WHERE PeriodId IS NULL AND BusinessEvent IN
                ('GoodsReceipt','PurchaseReturn','SalesDelivery','SalesDeliveryCost','SalesReturn','SalesReturnCost',
                 'Refund','Settlement','ManualReceipt','ManualPayment','PurchasePayment','Stocktake','StockTransfer')
            """));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundAccount WHERE Name='Legacy cash'"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
    });

    [TestMethod]
    public Task AccountingDefaultsAndPeriodMappingEnforceRolesAndKeepPriorMonths() => WithApiAsync(async (db, client, _) =>
    {
        var accountant = Guid.NewGuid();
        var cashier = Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@accountant,'Accountant'),(@cashier,'Cashier')",
            new { accountant, cashier });
        var accounts = await ReadAsync<ShopAccountingAccount[]>(client, HttpMethod.Get, Accounting + "/accounts", actor: Viewer);
        var tree = await ReadAsync<ShopAccountingAccountNode[]>(client, HttpMethod.Get, Accounting + "/accounts/tree", actor: Viewer);
        var payable = tree.Single(node => node.Account.AccountCode == "2202");
        Assert.IsFalse(payable.Account.IsLeaf);
        CollectionAssert.AreEqual(new[] { "220201", "220202" }, payable.Children.Select(node => node.Account.AccountCode).ToArray());
        Assert.IsTrue(payable.Children.All(node => node.Account.IsLeaf && node.Account.Direction == 2
            && node.Account.ParentId == payable.Account.Id && node.Account.Auxiliary == "Supplier"));
        Assert.AreEqual(2, accounts.Single(account => account.AccountCode == "1602").Direction);
        Assert.AreEqual("Product/Warehouse", accounts.Single(account => account.AccountCode == "1405").Auxiliary);

        await ErrorAsync(client, HttpMethod.Get, Accounting + "/accounts", 403, "forbidden", actor: cashier);
        await ErrorAsync(client, HttpMethod.Get, Accounting + "/mappings?year=2026", 400, "validation_error");
        await ErrorAsync(client, HttpMethod.Get, Accounting + "/periods/2026/11", 404, "period_not_found");
        var mappings = await ReadAsync<ShopAccountMapping[]>(client, HttpMethod.Get, Accounting + "/mappings", actor: Viewer);
        var goods = mappings.Single(mapping => mapping.BusinessEvent == "GoodsReceipt");
        Assert.AreEqual("220201", goods.CreditAccountCode);
        var edit = new ShopAccountMappingUpdate(2026, 11, goods.BusinessEvent, goods.DebitAccountCode,
            "220202", null, goods.Auxiliary, true, goods.Revision);
        await ErrorAsync(client, HttpMethod.Put, Accounting + "/mappings", 403, "forbidden", edit, actor: Viewer);
        await ErrorAsync(client, HttpMethod.Put, Accounting + "/mappings", 403, "forbidden", edit, actor: cashier);
        await ErrorAsync(client, HttpMethod.Put, Accounting + "/mappings", 400, "validation_error",
            edit with { CreditAccountCode = "2202" }, actor: accountant);
        var changed = await ReadAsync<ShopAccountMapping>(client, HttpMethod.Put, Accounting + "/mappings", edit, actor: accountant);
        Assert.AreEqual(goods.Revision + 1, changed.Revision);
        Assert.AreEqual("220202", changed.CreditAccountCode);
        await ErrorAsync(client, HttpMethod.Put, Accounting + "/mappings", 409, "revision_conflict", edit);

        var periods = await ReadAsync<ShopAccountingPeriod[]>(client, HttpMethod.Get, Accounting + "/periods", actor: Viewer);
        var period = periods.Single();
        Assert.AreEqual(period, await ReadAsync<ShopAccountingPeriod>(client, HttpMethod.Get, Accounting + "/periods/2026/11"));
        Assert.AreEqual<long?>(period.Id, changed.PeriodId);
        Assert.AreEqual(changed, (await ReadAsync<ShopAccountMapping[]>(client, HttpMethod.Get,
            Accounting + "/mappings" + AccountingNovember)).Single(mapping => mapping.BusinessEvent == goods.BusinessEvent));
        Assert.AreEqual(goods, (await ReadAsync<ShopAccountMapping[]>(client, HttpMethod.Get,
            Accounting + "/mappings?year=2026&month=10")).Single(mapping => mapping.BusinessEvent == goods.BusinessEvent));

        await db.ExecuteAsync("""
            UPDATE dbo.AccountingPeriod SET Status=1,ClosedOnUtc=now(),ClosedBy=@Owner WHERE Id=@Id
            """, new { Owner, period.Id });
        await ErrorAsync(client, HttpMethod.Put, Accounting + "/mappings", 409, "period_closed",
            edit with { Revision = changed.Revision }, actor: accountant);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT count(*)=1 FROM dbo.DocumentAudit WHERE EntityType='AccountMapping' AND EntityId=@MappingKey
              AND OperatorId=@accountant AND BeforeJson->>'CreditAccountCode'='220201' AND AfterJson->>'CreditAccountCode'='220202'
            """, new { changed.MappingKey, accountant }));
    });

    [TestMethod]
    public Task AccountingOpeningBalancesAreAtomicBalancedAndVersioned() => WithApiAsync(async (db, client, _) =>
    {
        var accounts = await ReadAsync<ShopAccountingAccount[]>(client, HttpMethod.Get, Accounting + "/accounts");
        var cash = accounts.Single(account => account.AccountCode == "1001").Id;
        var stock = accounts.Single(account => account.AccountCode == "1405").Id;
        var equity = accounts.Single(account => account.AccountCode == "3101").Id;
        var balances = Accounting + "/opening-balances";
        var request = new ShopAccountingOpeningUpdate(2026, 11, 0,
            [new(cash, 10.1234m, 0, null, null), new(stock, 20, 0, "Product:1/Warehouse:1", null),
             new(equity, 0, 30.1234m, null, null)]);
        var home=await ReadAsync<ShopOpeningHome>(client,HttpMethod.Get,Accounting+"/opening-status",actor:Viewer);
        Assert.AreEqual("NotStarted",home.State);
        Assert.IsNotEmpty(home.Pending);
        var empty = await ReadAsync<ShopAccountingOpeningBalances>(client, HttpMethod.Get, balances + AccountingNovember, actor: Viewer);
        Assert.IsNull(empty.Period);
        Assert.IsEmpty(empty.Lines);
        await ErrorAsync(client, HttpMethod.Post, balances, 403, "forbidden", request, actor: Viewer);
        await ErrorAsync(client, HttpMethod.Post, balances, 409, "opening_unbalanced", request with { Lines = [request.Lines[0]] });
        await ErrorAsync(client, HttpMethod.Post, balances, 400, "validation_error",
            request with { Lines = [request.Lines[1] with { AuxiliaryKey = null }] });
        await ErrorAsync(client, HttpMethod.Post, balances, 400, "validation_error",
            request with { Lines = [request.Lines[1], request.Lines[1]] });
        await ErrorAsync(client, HttpMethod.Post, balances, 400, "validation_error",
            request with { Lines = [request.Lines[0] with { Debit = 10.12345m }] });
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountingPeriod"));

        var responses = await Task.WhenAll(
            SendAsync(client, HttpMethod.Post, balances, request, null, Owner),
            SendAsync(client, HttpMethod.Post, balances, request, null, Owner));
        try
        {
            CollectionAssert.AreEquivalent(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict },
                responses.Select(response => response.StatusCode).ToArray());
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }

        var saved = await ReadAsync<ShopAccountingOpeningBalances>(client, HttpMethod.Get, balances + AccountingNovember, actor: Viewer);
        Assert.AreEqual(1L, saved.Period!.OpeningRevision);
        CollectionAssert.AreEqual(request.Lines, saved.Lines);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT count(*)=1 FROM dbo.DocumentAudit WHERE EntityType='AccountingPeriod' AND EntityId=@PeriodKey
              AND Action='Open' AND BeforeJson IS NULL AND AfterJson->>'Status'='0'
            """, new { saved.Period.PeriodKey }));
        var edit = request with { Revision = saved.Period.OpeningRevision,
            Lines = [request.Lines[0] with { Debit = 11.1234m }, request.Lines[1], request.Lines[2] with { Credit = 31.1234m }] };

        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.reject_opening_audit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'test audit rejection'; END $$;
            CREATE TRIGGER reject_opening_audit BEFORE INSERT ON dbo.DocumentAudit
            FOR EACH ROW WHEN (NEW.EntityType='OpeningBalance') EXECUTE FUNCTION dbo.reject_opening_audit()
            """);
        await Assert.ThrowsExactlyAsync<Npgsql.PostgresException>(async () =>
        {
            using var response = await SendAsync(client, HttpMethod.Post, balances, edit, null, Owner);
        });
        await db.ExecuteAsync("DROP TRIGGER reject_opening_audit ON dbo.DocumentAudit");
        Assert.AreEqual(1L, await db.ExecuteScalarAsync<long>("SELECT OpeningRevision FROM dbo.AccountingPeriod"));
        Assert.AreEqual(10.1234m, await db.ExecuteScalarAsync<decimal>("SELECT Debit FROM dbo.OpeningBalance WHERE AccountId=@cash", new { cash }));
        var revised = await ReadAsync<ShopAccountingOpeningBalances>(client, HttpMethod.Post, balances, edit);
        Assert.AreEqual(2L, revised.Period!.OpeningRevision);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT count(*)=1 FROM dbo.DocumentAudit WHERE EntityType='OpeningBalance' AND EntityId=@PeriodKey
              AND BeforeJson #>> '{Lines,0,Debit}' = '10.1234' AND AfterJson #>> '{Lines,0,Debit}' = '11.1234'
            """, new { revised.Period.PeriodKey }));

        foreach (var mode in new[] { 1, 2 })
        {
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=@mode WHERE Id=1", new { mode });
            await ErrorAsync(client, HttpMethod.Post, balances, 423, "shop_write_paused", edit);
            Assert.HasCount(3, (await ReadAsync<ShopAccountingOpeningBalances>(client, HttpMethod.Get,
                balances + AccountingNovember, actor: Viewer)).Lines);
        }
        await db.ExecuteAsync("""
            UPDATE dbo.ShopInstance SET WriteMode=0 WHERE Id=1;
            UPDATE dbo.AccountingPeriod SET Status=1,ClosedOnUtc=now(),ClosedBy=@Owner;
            """, new { Owner });
        await ErrorAsync(client, HttpMethod.Post, balances, 409, "period_closed", edit);
    });
}
