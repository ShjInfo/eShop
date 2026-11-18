using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    private const string OpenItems = "/api/shop/accounting/open-items";

    [TestMethod]
    public Task OpenItemsUpgradeFourteenToFifteenPreservesProjectionAndLegacySettlement() => WithDatabaseAsync(async db =>
    {
        const string prefix = "Shop.Schema.";
        var assembly = typeof(ShopSchemaMigrator).Assembly;
        await db.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(Version int PRIMARY KEY,Name varchar(200) NOT NULL,Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,AppliedBy varchar(200))
            """);
        var scripts = assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Take(14).ToArray();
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
        await db.ExecuteAsync("""
            INSERT INTO dbo.AccountsReceivable(SourceType,SourceId,ShopOrderId,Amount,SettledAmount,DueDate,Status)
            VALUES('SalesOrder',@Key,@Id,40,33,'2026-10-01',0);
            INSERT INTO dbo.SettlementMirror(SettlementKey,PlatformOrderGroupKey,PlatformShopOrderKey,GrossAmount,PlatformFee,
                RefundAmount,NetAmount,CurrencyCode,PlatformCreatedOnUtc,SettledOnUtc,SettlementStatus,ConfirmedAmount)
            VALUES(gen_random_uuid(),@Key,@Key,30,2,0,28,'CNY',now(),now(),1,28);
            """, order);
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 15).ToArray(),
            (await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT Version FROM dbo.DatabaseVersion"));
        Assert.AreEqual(33m, await db.ExecuteScalarAsync<decimal>("SELECT ProjectedSettledAmount FROM dbo.AccountsReceivable"));
        Assert.AreEqual(30m, await db.ExecuteScalarAsync<decimal>("SELECT SettledAmount FROM dbo.AccountsReceivable"));
        Assert.AreEqual(30m, await db.ExecuteScalarAsync<decimal>("SELECT Amount FROM dbo.PaymentAllocation WHERE SettlementKey IS NOT NULL"));
    });

    [TestMethod]
    public Task OpenItemsPayablePartialReplayOverLimitAndAgingReconcile() => WithApiAsync(async (db, client, seed) =>
    {
        var order = await ApproveReceiptOrderAsync(client, seed with { Lines = [new(seed.Lines[0].ProductId, 10, 10m, 0m)] });
        var now = DateTimeOffset.UtcNow;
        async Task<ShopGoodsReceipt> Receive(decimal quantity, string token)
        {
            var draft = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptCreatePath(order.Id),
                new ShopGoodsReceiptCreateRequest(Guid.NewGuid(), [new(order.Lines.Single().Id, quantity)], now.AddDays(-62)));
            return await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(draft.Id), key: token);
        }

        var first = await Receive(6, "open-receipt-1");
        var second = await Receive(4, "open-receipt-2");
        var payable1 = first.Payable!.PayableKey;
        var payable2 = second.Payable!.PayableKey;
        var account = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        var payment = await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/payments",
            new ShopFundPost(Guid.NewGuid(), account, 50));
        var path = OpenItems + "/payable/allocations";
        var request = new ShopOpenItemAllocationRequest(payment.Id, null, [new(payable1, 20), new(payable2, 15)]);
        await ErrorAsync(client, HttpMethod.Post, path, 403, "forbidden", request, "viewer", Viewer);
        var allocations = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            ReadAsync<ShopOpenItemAllocationResult>(client, HttpMethod.Post, path, request, "open-pay")));
        var applied = allocations[0].Items;
        CollectionAssert.AreEqual(applied, allocations[1].Items);
        CollectionAssert.AreEqual(applied, allocations[2].Items);
        Assert.AreEqual(35m, applied.Sum(row => row.Amount));
        Assert.IsTrue(applied.All(row => row.FundTransactionId == payment.Id && row.VoucherKey.HasValue));
        await ErrorAsync(client, HttpMethod.Post, $"/api/shop/accounting/vouchers/{applied[0].VoucherKey}/reverse",
            409, "voucher_already_allocated", new ShopVoucherReversal("allocated"), "blocked-voucher-reversal");
        await ErrorAsync(client, HttpMethod.Post, path, 409, "duplicate_request", request with { Lines = [new(payable1, 21)] }, "open-pay");
        await ErrorAsync(client, HttpMethod.Post, path, 409, "over_allocation", request with { Lines = [new(payable1, 16)] }, "too-much-fund");
        var largerPayment = await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/payments",
            new ShopFundPost(Guid.NewGuid(), account, 80));
        await ErrorAsync(client, HttpMethod.Post, path, 409, "over_allocation",
            new ShopOpenItemAllocationRequest(largerPayment.Id, null, [new(payable1, 41)]), "too-much-item");
        await ErrorAsync(client, HttpMethod.Post, $"{Funds}/transactions/{payment.Id}/reverse", 409, "fund_already_allocated",
            new ShopFundReverse(Guid.NewGuid()), "blocked-reversal");

        var returned = await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnCreatePath(first.Id),
            new ShopPurchaseReturnCreateRequest(Guid.NewGuid(), [new(first.Lines.Single().Id, 1)], now));
        var credit = (await ReadAsync<ShopPurchaseReturn>(client, HttpMethod.Post, ReturnPostPath(returned.Id), key: "open-credit")).Payable!;
        var offset = await ReadAsync<ShopOpenItemAllocationResult>(client, HttpMethod.Post, path,
            new ShopOpenItemAllocationRequest(null, credit.PayableKey, [new(payable1, 10)]), "use-credit");
        Assert.AreEqual<Guid?>(credit.PayableKey, offset.Items.Single().CreditPayableKey);
        Assert.IsNotNull(offset.Items.Single().VoucherKey);
        var list = await ReadAsync<ShopOpenItemPage>(client, HttpMethod.Get, OpenItems + "/payable?includeClosed=true", actor: Viewer);
        Assert.AreEqual(55m, list.Items.Sum(row => row.Balance));
        Assert.AreEqual(3, list.Items.Single(row => row.ItemKey == credit.PayableKey).Status);
        var aging = await ReadAsync<ShopOpenItemAging>(client, HttpMethod.Get, OpenItems + "/payable/aging", actor: Viewer);
        Assert.AreEqual(55m, aging.Days61To90);
        Assert.AreEqual(list.Items.Sum(row => row.Balance), aging.Total);
        var prior = await ReadAsync<ShopOpenItemAging>(client, HttpMethod.Get,
            OpenItems + $"/payable/aging?asOf={now.AddDays(-1):yyyy-MM-dd}", actor: Viewer);
        Assert.AreEqual(100m, prior.Total);
        var trail = await ReadAsync<ShopOpenItemAllocation[]>(client, HttpMethod.Get, $"{OpenItems}/{payable1}/allocations");
        Assert.AreEqual(30m, trail.Sum(row => row.Amount));
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='PaymentAllocation'"));
    });

    [TestMethod]
    public Task OpenItemsPartialRefundsReverseFullAllocationAndPreserveZeroAging() => WithSettlementApiAsync(async (db, client, shop) =>
    {
        var order = await SeedRefundOrderAsync(db);
        var returnKey = await SeedRefundReturnAsync(db, order.Id);
        var receivableKey = await db.ExecuteScalarAsync<Guid>("""
            INSERT INTO dbo.AccountsReceivable(SourceType,SourceId,ShopOrderId,Amount,SettledAmount,DueDate,Status)
            VALUES('SalesOrder',@Key,@Id,40,0,(CURRENT_TIMESTAMP AT TIME ZONE 'UTC')::date,0) RETURNING ReceivableKey
            """, order);
        var push = SettlementPush(shop, order.Key) with { GrossAmount=40, PlatformFee=2, RefundAmount=0, NetAmount=38 };
        await ReadSettlementAsync(client, push with { PaidAmount=38, SettledOnUtc=push.PlatformCreatedOnUtc.AddMinutes(1) });
        var partial = Refund(shop, order.Key, 4, returnKey);
        Assert.AreEqual(4m, (await ReadRefundAsync(client, partial)).ReceivableAmount);
        var afterPartial = (await ReadAsync<ShopOpenItemPage>(client, HttpMethod.Get,
            OpenItems + "/receivable?includeClosed=true")).Items.Single();
        Assert.AreEqual(36m, afterPartial.SettledAmount);
        Assert.AreEqual(4m, afterPartial.RefundedAmount);
        var last = partial with { RefundKey = Guid.NewGuid(), Amount = 6 };
        var refund = await ReadRefundAsync(client, last);
        Assert.AreEqual(refund, await ReadRefundAsync(client, last));
        Assert.AreEqual(6m, refund.ReceivableAmount);
        var item = (await ReadAsync<ShopOpenItemPage>(client, HttpMethod.Get,
            OpenItems + "/receivable?includeClosed=true")).Items.Single();
        Assert.AreEqual(receivableKey, item.ItemKey);
        Assert.AreEqual(30m, item.SettledAmount);
        Assert.AreEqual(10m, item.RefundedAmount);
        Assert.AreEqual(0m, item.Balance);
        Assert.AreEqual(3, item.Status);
        var aging = await ReadAsync<ShopOpenItemAging>(client, HttpMethod.Get, OpenItems + "/receivable/aging");
        Assert.AreEqual(0m, aging.Total);
        Assert.AreEqual(0m, aging.Credits);
        var trail = await ReadAsync<ShopOpenItemAllocation[]>(client, HttpMethod.Get, $"{OpenItems}/{receivableKey}/allocations");
        var original = trail.Single(row => row.SettlementKey.HasValue);
        Assert.AreEqual(40m, original.Amount);
        Assert.AreEqual(30m, trail.Sum(row => row.Amount));
        var reversals = trail.Where(row => row.ReversesAllocationKey == original.AllocationKey).ToArray();
        CollectionAssert.AreEquivalent(new[] { -4m, -6m }, reversals.Select(row => row.Amount).ToArray());
        Assert.IsTrue(reversals.All(row => row.RefundKey.HasValue && row.FundTransactionId.HasValue && row.VoucherKey.HasValue));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE Action='RefundReverse'"));
        var error = await Assert.ThrowsExactlyAsync<Npgsql.PostgresException>(() => db.ExecuteAsync(
            "UPDATE dbo.AccountsReceivable SET SettledAmount=31 WHERE ReceivableKey=@receivableKey", new { receivableKey }));
        Assert.AreEqual("ck_ar_openitem", error.ConstraintName);
    });

    [TestMethod]
    public Task OpenItemsReceivableManualRefundAndSettlementUseDistinctSources() => WithSettlementApiAsync(async (db, client, shop) =>
    {
        var order = await SeedRefundOrderAsync(db);
        var returnKey = await SeedRefundReturnAsync(db, order.Id);
        var refund = await ReadRefundAsync(client, Refund(shop, order.Key, 10, returnKey));
        Assert.AreEqual(10m, refund.ReceivableAmount);
        var list = await ReadAsync<ShopOpenItemPage>(client, HttpMethod.Get, OpenItems + "/receivable");
        var item = list.Items.Single();
        Assert.AreEqual(30m, item.Balance);
        var cash = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        var receipt = await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/receipts", new ShopFundPost(Guid.NewGuid(), cash, 10));
        var request = new ShopOpenItemAllocationRequest(receipt.Id, null, [new(item.ItemKey, 8)]);
        var manual = await ReadAsync<ShopOpenItemAllocationResult>(client, HttpMethod.Post, OpenItems + "/receivable/allocations", request, "ar-partial");
        Assert.AreEqual(8m, manual.Items.Single().Amount);
        Assert.IsNotNull(manual.Items.Single().VoucherKey);
        var pending = SettlementPush(shop, order.Key) with { GrossAmount=22, PlatformFee=2, RefundAmount=0, NetAmount=20 };
        await ReadSettlementAsync(client, pending);
        var paid = pending with { PaidAmount=19, SettledOnUtc=pending.PlatformCreatedOnUtc.AddMinutes(1) };
        var confirmed = await ReadSettlementAsync(client, paid);
        Assert.AreEqual(confirmed, await ReadSettlementAsync(client, paid));
        var trail = await ReadAsync<ShopOpenItemAllocation[]>(client, HttpMethod.Get, $"{OpenItems}/{item.ItemKey}/allocations");
        Assert.HasCount(2, trail);
        Assert.AreEqual(30m, trail.Sum(row => row.Amount));
        var settlement = trail.Single(row => row.SettlementKey.HasValue);
        Assert.AreEqual<Guid?>(pending.SettlementKey, settlement.SettlementKey);
        Assert.AreEqual(22m, settlement.Amount);
        Assert.IsNotNull(settlement.VoucherKey);
        var closed = (await ReadAsync<ShopOpenItemPage>(client, HttpMethod.Get,
            OpenItems + "/receivable?includeClosed=true")).Items.Single();
        Assert.AreEqual(0m, closed.Balance);
        Assert.AreEqual(30m, closed.SettledAmount);
        Assert.AreEqual(10m, closed.RefundedAmount);
        Assert.AreEqual(0m, (await ReadAsync<ShopOpenItemAging>(client, HttpMethod.Get, OpenItems + "/receivable/aging")).Total);
        Assert.AreEqual(19m, await db.ExecuteScalarAsync<decimal>("SELECT Amount FROM dbo.FundTransaction WHERE Id=@Id", new { Id=confirmed.FundTransactionId }));
    });
}
