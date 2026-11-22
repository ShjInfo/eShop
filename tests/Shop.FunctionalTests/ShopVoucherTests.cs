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
    private const string VoucherPath = "/api/shop/accounting/vouchers";

    [TestMethod]
    public Task VouchersUpgradeThirteenToFourteenPreservesAccountingDataWithoutBackfill() => WithDatabaseAsync(async db =>
    {
        const string prefix = "Shop.Schema.";
        var assembly = typeof(ShopSchemaMigrator).Assembly;
        await db.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(Version int PRIMARY KEY,Name varchar(200) NOT NULL,Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,AppliedBy varchar(200))
            """);
        var scripts = assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Take(13).ToArray();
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
        await db.ExecuteAsync("INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(2025,12)");
        await db.ExecuteAsync("""
            INSERT INTO dbo.OpeningBalance(PeriodId,AccountId,Debit,Credit)
            SELECT p.Id,a.Id,CASE WHEN a.AccountCode='1001' THEN 20 ELSE 0 END,
                CASE WHEN a.AccountCode='3101' THEN 20 ELSE 0 END
            FROM dbo.AccountingPeriod p CROSS JOIN dbo.Account a WHERE a.AccountCode IN ('1001','3101')
            """);
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 14).ToArray(),
            (await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT Version FROM dbo.DatabaseVersion"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreEqual(20m, await db.ExecuteScalarAsync<decimal>("SELECT sum(Debit) FROM dbo.OpeningBalance"));
    });

    [TestMethod]
    public Task VoucherDocumentsAreScopedValidatedAndNeverPostAccountingEntries() => WithApiAsync(async (db, client, _) =>
    {
        var draft = new ShopVoucherDraft(Guid.NewGuid(), DateOnly.FromDateTime(DateTime.UtcNow),
            [new("1001", 10, 0), new("3101", 0, 10)], "附件隔离测试");
        var original = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath, draft);
        var other = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath, draft with { VoucherKey = Guid.NewGuid() });
        var path = $"{VoucherPath}/{original.Header.VoucherKey}";
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
        var file = new ShopVoucherDocumentUpload(Guid.NewGuid(), "原始收据.png", "image/png", bytes);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=1");
        await ErrorAsync(client, HttpMethod.Post, path + "/documents", 403, "forbidden", file, actor: Viewer);
        await ErrorAsync(client, HttpMethod.Post, path + "/documents", 400, "validation_error", file with { FileName = "../receipt.png" });
        await ErrorAsync(client, HttpMethod.Post, path + "/documents", 400, "validation_error", file with { Data = [1, 2, 3] });
        await ErrorAsync(client, HttpMethod.Post, path + "/documents", 400, "validation_error", file with { Data = new byte[2097153] });
        var attached = await ReadAsync<ShopVoucherDocument>(client, HttpMethod.Post, path + "/documents", file);
        Assert.AreEqual(attached, await ReadAsync<ShopVoucherDocument>(client, HttpMethod.Post, path + "/documents", file));
        var loaded = await ReadAsync<ShopVoucherDocumentUpload>(client, HttpMethod.Get,
            path + $"/documents/{file.DocumentKey}", actor: Viewer);
        CollectionAssert.AreEqual(bytes, loaded.Data);
        await ErrorAsync(client, HttpMethod.Get, $"{VoucherPath}/{other.Header.VoucherKey}/documents/{file.DocumentKey}", 404, "voucher_document_not_found");
        await ErrorAsync(client, HttpMethod.Post, path + "/documents", 409, "duplicate_request", file with { FileName = "changed.png" });
        var after = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Get, path);
        Assert.AreEqual(1, after.Documents!.Length);
        Assert.AreEqual(original.Header, after.Header);
        CollectionAssert.AreEqual(original.Lines, after.Lines);
        Assert.AreEqual(0L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(1L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='VoucherDocument' AND Action='Attach'"));
        for (var i = 1; i < 5; i++)
            await ReadAsync<ShopVoucherDocument>(client, HttpMethod.Post, path + "/documents", file with { DocumentKey = Guid.NewGuid() });
        await ErrorAsync(client, HttpMethod.Post, path + "/documents", 400, "validation_error", file with { DocumentKey = Guid.NewGuid() });
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2");
        await ErrorAsync(client, HttpMethod.Post, $"{VoucherPath}/{other.Header.VoucherKey}/documents", 423, "shop_write_paused", file with { DocumentKey = Guid.NewGuid() });
    });

    [TestMethod]
    public Task VoucherFindingsReadReceiptEvidenceWithoutFlaggingOrdinaryCollections() => WithApiAsync(async (db, client, _) =>
    {
        var account = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        var capital = await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/receipts",
            new ShopFundPost(Guid.NewGuid(), account, 100000, Remark: "投入本金"));
        var ordinary = await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/receipts",
            new ShopFundPost(Guid.NewGuid(), account, 50, Remark: "收回客户欠款"));
        var vouchers = await ReadAsync<ShopVoucherPage>(client, HttpMethod.Get, VoucherPath);
        var capitalVoucher = vouchers.Items.Single(v => v.SourceId == capital.TransactionKey);
        var detail = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Get, $"{VoucherPath}/{capitalVoucher.VoucherKey}");
        Assert.IsNotNull(detail.Finding);
        Assert.IsNotNull(detail.FundSource);
        Assert.AreEqual("投入本金", detail.FundSource.Remark);
        Assert.AreEqual(capital.OccurredOnUtc, detail.FundSource.OccurredOnUtc);
        Assert.AreEqual(capital.CreatedOnUtc, detail.FundSource.CreatedOnUtc);
        Assert.AreEqual(account, detail.FundSource.AccountId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(detail.FundSource.AccountName));
        Assert.IsNotNull(detail.Header.PostedOnUtc);
        Assert.Contains("投入本金", detail.Finding.Evidence);
        Assert.Contains("1122", detail.Finding.Evidence);
        Assert.Contains("100,000.00", detail.Finding.Evidence);
        Assert.Contains("收回客户欠款", detail.Finding.Explanation);
        Assert.IsTrue(detail.Lines.All(line => !string.IsNullOrWhiteSpace(line.AccountName)));
        var ordinaryVoucher = vouchers.Items.Single(v => v.SourceId == ordinary.TransactionKey);
        Assert.IsNull((await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Get,
            $"{VoucherPath}/{ordinaryVoucher.VoucherKey}")).Finding);
        // Inspecting a finding must not post adjustments or alter the underlying receipt.
        Assert.AreEqual(2L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreEqual(100000m, await db.ExecuteScalarAsync<decimal>(
            "SELECT Amount FROM dbo.FundTransaction WHERE TransactionKey=@TransactionKey", capital));
    });

    [TestMethod]
    public Task VouchersValidateDraftReplayPeriodAndCrossPeriodReversal() => WithApiAsync(async (db, client, _) =>
    {
        await db.ExecuteAsync("UPDATE dbo.Account SET Name='自定义现金科目' WHERE AccountCode='1001'");
        var current = DateOnly.FromDateTime(DateTime.UtcNow);
        var previous = new DateOnly(current.Year,current.Month,1).AddMonths(-1);
        var request = new ShopVoucherDraft(Guid.NewGuid(), previous,
            [new("1001", 21.1234m, 0), new("3101", 0, 21.1234m)], "synthetic");
        await ErrorAsync(client, HttpMethod.Post, VoucherPath, 409, "voucher_unbalanced",
            request with { Lines = [request.Lines[0], request.Lines[1] with { Credit = 10 }] });
        await ErrorAsync(client, HttpMethod.Post, VoucherPath, 403, "forbidden", request, actor: Viewer);
        var draft = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath, request);
        Assert.AreEqual(0, draft.Header.Status);
        Assert.IsNull(draft.Header.VoucherNumber);
        Assert.AreEqual("自定义现金科目",draft.Lines.Single(line=>line.AccountCode=="1001").AccountName);
        Assert.IsTrue(draft.Lines.All(line=>!string.IsNullOrWhiteSpace(line.AccountName)));
        Assert.AreEqual(draft.Header, (await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath, request)).Header);
        await ErrorAsync(client, HttpMethod.Post, VoucherPath, 409, "duplicate_request", request with { Memo = "different" });
        var path = $"{VoucherPath}/{request.VoucherKey}";
        await ErrorAsync(client, HttpMethod.Post, path + "/post", 400, "validation_error");
        var posted = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, path + "/post", key: "voucher-post")));
        Assert.IsTrue(posted.All(row => row.Header == posted[0].Header));
        Assert.AreEqual(1, posted[0].Header.Status);
        Assert.AreEqual("自定义现金科目",posted[0].Lines.Single(line=>line.AccountCode=="1001").AccountName);
        Assert.IsTrue(posted[0].Header.VoucherNumber!.StartsWith("VC", StringComparison.Ordinal));
        var unposted = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath, request with { VoucherKey = Guid.NewGuid() });
        await db.ExecuteAsync("""
            UPDATE dbo.AccountingPeriod SET Status=1,ClosedOnUtc=now(),ClosedBy=@Owner WHERE Id=@PeriodId
            """, new { Owner, posted[0].Header.PeriodId });
        await ErrorAsync(client, HttpMethod.Post, $"{VoucherPath}/{unposted.Header.VoucherKey}/post", 409, "period_closed", key: "closed-post");

        var reversal = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, path + "/reverse", new ShopVoucherReversal("test"),
            "voucher-reverse");
        Assert.IsTrue(reversal.Header.IsReversal);
        Assert.AreEqual("自定义现金科目",reversal.Lines.Single(line=>line.AccountCode=="1001").AccountName);
        Assert.AreEqual<long?>(draft.Header.Id, reversal.Header.ReversalOfVoucherId);
        Assert.AreNotEqual(draft.Header.PeriodId, reversal.Header.PeriodId);
        Assert.AreEqual(posted[0].Lines[0].Debit, reversal.Lines[0].Credit);
        Assert.AreEqual(posted[0].Lines[1].Credit, reversal.Lines[1].Debit);
        Assert.AreEqual(reversal.Header, (await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, path + "/reverse",
            new ShopVoucherReversal("test"), "voucher-reverse")).Header);
        await ErrorAsync(client, HttpMethod.Post, path + "/reverse", 409, "duplicate_request", new ShopVoucherReversal("changed"), "voucher-reverse");
        await ErrorAsync(client, HttpMethod.Post, path + "/reverse", 409, "invalid_state", new ShopVoucherReversal("test"), "second-reverse");
        Assert.AreEqual(2, (await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Get, path, actor: Viewer)).Header.Status);
        Assert.AreEqual(1L, (await ReadAsync<ShopVoucherPage>(client, HttpMethod.Get,
            VoucherPath + "?status=2&sourceType=Manual&pageSize=1", actor: Viewer)).Total);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='Voucher' AND EntityId=@VoucherKey AND Action='Reverse'
                AND BeforeJson#>>'{Header,Status}'='1' AND AfterJson#>>'{Original,Header,Status}'='2'
            """, request));
        await Assert.ThrowsExactlyAsync<PostgresException>(() => db.ExecuteAsync(
            "UPDATE dbo.VoucherEntry SET Debit=22 WHERE VoucherId=@Id AND LineNo=1", draft.Header));

        var closed = await Assert.ThrowsExactlyAsync<PostgresException>(() => db.ExecuteAsync(
            "UPDATE dbo.Voucher SET Memo='direct write' WHERE Id=@Id", unposted.Header));
        Assert.AreEqual("voucher_period_invalid_or_closed", closed.MessageText);

        var openDraft = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath,
            request with { VoucherKey = Guid.NewGuid(), VoucherDate = current });
        await using var tx = await db.BeginTransactionAsync(Ct);
        await db.ExecuteAsync("UPDATE dbo.Voucher SET TotalDebit=55 WHERE Id=@Id", openDraft.Header, tx);
        var violation = await Assert.ThrowsExactlyAsync<PostgresException>(() => tx.CommitAsync(Ct));
        Assert.AreEqual("23514", violation.SqlState);
    });

    [TestMethod]
    public Task VoucherBusinessFundsReplayAndClosedPeriodRollBackSource() => WithApiAsync(async (db, client, _) =>
    {
        var date = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
        var account = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        var source = new ShopFundPost(Guid.NewGuid(), account, 20, OccurredOnUtc: date);
        var receipt = await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/receipts", source);
        Assert.AreEqual(receipt, await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/receipts", source));
        await ErrorAsync(client, HttpMethod.Post, Funds + "/receipts", 409, "duplicate_request", source with { Amount = 21 });
        var paid = source with { TransactionKey = Guid.NewGuid(), Amount = 3 };
        await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/payments", paid);
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.Voucher WHERE SourceType IN ('ManualReceipt','ManualPayment') AND TotalDebit=TotalCredit
            """));
        await db.ExecuteAsync("UPDATE dbo.AccountingPeriod SET Status=1,ClosedOnUtc=now(),ClosedBy=@Owner", new { Owner });
        await ErrorAsync(client, HttpMethod.Post, Funds + "/receipts", 409, "period_closed", source with { TransactionKey = Guid.NewGuid() });
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
    });

    [TestMethod]
    public Task VoucherPurchaseRoundingUsesProvisionalPayableAndPeriodTaxMapping() => WithApiAsync(async (db, client, input) =>
    {
        var today = DateTimeOffset.UtcNow;
        var order = await ApproveReceiptOrderAsync(client, input with
        {
            Lines = [new(input.Lines[0].ProductId, 6, 0.3333m, 0.13m)]
        });
        var line = order.Lines.Single();
        async Task<ShopGoodsReceipt> PostReceipt(string key)
        {
            var draft = await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptCreatePath(order.Id),
                new ShopGoodsReceiptCreateRequest(Guid.NewGuid(), [new(line.Id, 3)], today));
            return await ReadAsync<ShopGoodsReceipt>(client, HttpMethod.Post, ReceiptPostPath(draft.Id), key: key);
        }

        var original = await PostReceipt("rounding-original");
        const string mappingPath = "/api/shop/accounting/mappings";
        var mapping = (await ReadAsync<ShopAccountMapping[]>(client, HttpMethod.Get, mappingPath))
            .Single(row => row.BusinessEvent == "PurchaseTax");
        await ReadAsync<ShopAccountMapping>(client, HttpMethod.Put, mappingPath,
            new ShopAccountMappingUpdate(today.Year, today.Month, mapping.BusinessEvent, "222101",
                mapping.CreditAccountCode, mapping.TaxAccountCode, mapping.Auxiliary, true, mapping.Revision));
        var changed = await PostReceipt("rounding-changed");

        async Task AssertReceipt(ShopGoodsReceipt receipt, string taxAccount, decimal expectedResidual)
        {
            var inventory = await db.ExecuteScalarAsync<decimal>("""
                SELECT Amount FROM dbo.InventoryLedger WHERE SourceType='PurchaseReceipt' AND SourceId=@GoodsReceiptKey
                """, receipt);
            var residual = receipt.TotalAmount - inventory - receipt.TaxAmount;
            Assert.AreEqual(expectedResidual, residual);
            await AssertBusinessVoucherAsync(db, client, "GoodsReceipt", receipt.GoodsReceiptKey,
                [new("1405", inventory, receipt.SupplierId, ProductId: line.ProductId, WarehouseId: receipt.WarehouseId),
                 new(taxAccount, receipt.TaxAmount, receipt.SupplierId), new("220201", residual, receipt.SupplierId),
                 new("220201", -receipt.TotalAmount, receipt.SupplierId)]);
        }

        await AssertReceipt(original, "222102", 0.0001m);
        await AssertReceipt(changed, "222101", -0.0001m);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.VoucherEntry e JOIN dbo.Account a ON a.Id=e.AccountId WHERE a.AccountCode='1901'
            """));
    });

    private async Task AssertBusinessVoucherAsync(NpgsqlConnection db, HttpClient client, string sourceType, Guid sourceId,
        ExpectedLeg[] expected)
    {
        var key = await db.QuerySingleAsync<Guid>("""
            SELECT VoucherKey FROM dbo.Voucher WHERE SourceType=@sourceType AND SourceId=@sourceId AND NOT IsReversal
            """, new { sourceType, sourceId });
        var path = $"{VoucherPath}/{key}";
        var voucher = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Get, path, actor: Viewer);
        Assert.AreEqual(sourceType, voucher.Header.SourceType);
        Assert.AreEqual(sourceId, voucher.Header.SourceId);
        Assert.AreEqual(1, voucher.Header.Status);
        Assert.AreEqual(expected.Where(line => line.Amount > 0).Sum(line => line.Amount), voucher.Header.TotalDebit);
        Assert.AreEqual(voucher.Header.TotalDebit, voucher.Header.TotalCredit);
        CollectionAssert.AreEquivalent(expected, voucher.Lines.Select(line =>
            new ExpectedLeg(line.AccountCode, line.Debit-line.Credit, line.SupplierId, line.CustomerId,
                line.ProductId, line.WarehouseId, line.AuxiliaryKey)).ToArray());
        Assert.IsTrue(voucher.Lines.All(line => line.CurrencyCode == "CNY"));

        var body = new ShopVoucherReversal("Synthetic voucher review");
        var reversalKey = $"review:{key:D}";
        var reversal = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, path + "/reverse", body, reversalKey);
        var replay = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, path + "/reverse", body, reversalKey);
        Assert.AreEqual(reversal.Header, replay.Header);
        Assert.IsTrue(reversal.Header.IsReversal);
        Assert.AreEqual<long?>(voucher.Header.Id, reversal.Header.ReversalOfVoucherId);
        CollectionAssert.AreEqual(voucher.Lines.Select(line => line with { Debit = line.Credit, Credit = line.Debit }).ToArray(), reversal.Lines);
        Assert.AreEqual(2, (await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Get, path)).Header.Status);
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.Voucher WHERE SourceType=@sourceType AND SourceId=@sourceId
            """, new { sourceType, sourceId }));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='Voucher' AND EntityId=@key AND Action='Reverse'
            """, new { key }));
    }

    private sealed record ExpectedLeg(string Account, decimal Amount, long? SupplierId = null, long? CustomerId = null,
        long? ProductId = null, long? WarehouseId = null, string? AuxiliaryKey = null);
}

public sealed partial class ShopSalesApiTests
{
    [TestMethod]
    public Task VoucherSalesAllocateRecordedAdvanceAndFrozenTaxAcrossShipmentAndReturn() => WithShopAsync(async (db, client, warehouse) =>
    {
        var order = await OrderAsync(db);
        var product = await ProductAsync(db, warehouse, 4, 3);
        var item = await ItemAsync(db, order, product, 4, true);
        var orderKey = await db.ExecuteScalarAsync<Guid>("SELECT ShopOrderKey FROM dbo.ShopOrder WHERE Id=@order", new { order });
        await db.ExecuteAsync("""
            UPDATE dbo.ShopOrder SET Subtotal=40,PayableAmount=40,TaxAmount=4 WHERE Id=@order;
            UPDATE dbo.ShopOrderItem SET LineTotal=40,TaxAmount=4 WHERE Id=@item;
            """, new { order, item });
        var fund = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        var receipt = await PostAsync<ShopFundTransaction>(client, "/funds/receipts", "voucher-advance",
            new ShopFundPost(Guid.NewGuid(), fund, 12, SourceId: orderKey));
        await ReserveAsync(db, order, product, warehouse, 4);
        var delivery = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries",
            "voucher-tax-delivery", Delivery(warehouse, item, 2));
        await PostAsync<ShopSalesReturn>(client, $"{Orders(order)}/returns", "voucher-tax-return", Return(delivery.Items.Single().Id, 1));
        var amounts = (await db.QueryAsync<JournalAmounts>("""
            SELECT v.SourceType,a.AccountCode,sum(e.Debit-e.Credit) Amount FROM dbo.Voucher v
            JOIN dbo.VoucherEntry e ON e.VoucherId=v.Id JOIN dbo.Account a ON a.Id=e.AccountId
            GROUP BY v.SourceType,a.AccountCode
            """)).ToDictionary(row => (row.SourceType,row.AccountCode), row => row.Amount);
        Assert.AreEqual(-12m, amounts[("ManualReceipt", "2203")]);
        Assert.AreEqual(12m, amounts[("SalesDelivery", "2203")]);
        Assert.AreEqual(8m, amounts[("SalesDelivery", "1122")]);
        Assert.AreEqual(-18m, amounts[("SalesDelivery", "6001")]);
        Assert.AreEqual(-2m, amounts[("SalesDelivery", "222101")]);
        Assert.AreEqual(9m, amounts[("SalesReturn", "6001")]);
        Assert.AreEqual(1m, amounts[("SalesReturn", "222101")]);
        Assert.AreEqual(-10m, amounts[("SalesReturn", "1122")]);
        var receivable = (await GetAsync<ShopOpenItemPage>(client, "/accounting/open-items/receivable", Owner)).Items.Single();
        Assert.AreEqual(12m, receivable.SettledAmount);
        Assert.AreEqual(8m, receivable.Balance);
        var allocation = (await GetAsync<ShopOpenItemAllocation[]>(client,
            $"/accounting/open-items/{receivable.ItemKey}/allocations", Owner)).Single();
        Assert.AreEqual<long?>(receipt.Id, allocation.FundTransactionId);
        Assert.AreEqual(12m, allocation.Amount);
        var deliveryVoucher = await db.ExecuteScalarAsync<Guid>("SELECT VoucherKey FROM dbo.Voucher WHERE SourceType='SalesDelivery'");
        Assert.AreEqual<Guid?>(deliveryVoucher, allocation.VoucherKey);
    });

    [TestMethod]
    public Task OpenItemsAdvanceSkipsReversedReceiptsAndOnlyUsesAmountShipped() => WithShopAsync(async (db, client, warehouse) =>
    {
        var order = await OrderAsync(db);
        var product = await ProductAsync(db, warehouse, 4, 3);
        var item = await ItemAsync(db, order, product, 4, true);
        var orderKey = await db.ExecuteScalarAsync<Guid>("SELECT ShopOrderKey FROM dbo.ShopOrder WHERE Id=@order", new { order });
        await db.ExecuteAsync("""
            UPDATE dbo.ShopOrder SET Subtotal=40,PayableAmount=40 WHERE Id=@order;
            UPDATE dbo.ShopOrderItem SET LineTotal=40 WHERE Id=@item;
            """, new { order, item });
        var account = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        var reversed = await PostAsync<ShopFundTransaction>(client, "/funds/receipts", "advance-before-reversal",
            new ShopFundPost(Guid.NewGuid(), account, 15, SourceId: orderKey));
        var originalVoucher = await db.ExecuteScalarAsync<Guid>("SELECT VoucherKey FROM dbo.Voucher WHERE SourceId=@TransactionKey", reversed);
        await PostAsync<ShopVoucherDetail>(client, $"/accounting/vouchers/{originalVoucher}/reverse", "reverse-advance",
            new ShopVoucherReversal("Recheck fixture"));
        var receipt = await PostAsync<ShopFundTransaction>(client, "/funds/receipts", "advance-active",
            new ShopFundPost(Guid.NewGuid(), account, 30, SourceId: orderKey));
        await ReserveAsync(db, order, product, warehouse, 4);
        var first = Delivery(warehouse, item, 2);
        var delivery = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "advance-first", first);
        Assert.AreEqual(delivery.Id, (await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "advance-first", first)).Id);
        var receivable = (await GetAsync<ShopOpenItemPage>(client, "/accounting/open-items/receivable?includeClosed=true", Owner)).Items.Single();
        Assert.AreEqual(20m, receivable.SettledAmount);
        Assert.AreEqual(20m, await db.ExecuteScalarAsync<decimal>("SELECT sum(Amount) FROM dbo.PaymentAllocation WHERE FundTransactionId=@Id", receipt));
        await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "advance-second", Delivery(warehouse, item, 1));
        var trail = await GetAsync<ShopOpenItemAllocation[]>(client, $"/accounting/open-items/{receivable.ItemKey}/allocations", Owner);
        Assert.HasCount(2, trail);
        Assert.AreEqual(30m, trail.Sum(row => row.Amount));
        Assert.IsTrue(trail.All(row => row.FundTransactionId == receipt.Id && row.VoucherKey.HasValue));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("""
            SELECT count(DISTINCT x.AdvanceVoucherId) FROM dbo.PaymentAllocation x
            JOIN dbo.Voucher v ON v.Id=x.AdvanceVoucherId AND v.SourceType='SalesDelivery'
            WHERE x.FundTransactionId=@Id
            """, receipt));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PaymentAllocation WHERE FundTransactionId=@Id", reversed));
    });

    private sealed record JournalAmounts(string SourceType, string AccountCode, decimal Amount);
}
