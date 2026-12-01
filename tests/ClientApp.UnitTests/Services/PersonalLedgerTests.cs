using System.IO.Compression;
using System.Text;
using eShop.ClientApp.Services.PersonalLedger;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class PersonalLedgerTests
{
    private static Task<LedgerImportResult> Csv(string text) => LedgerImporter.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), "bill.csv");

    [TestMethod]
    public async Task WechatPreambleQuotedCellsAndTransfersArePreserved()
    {
        var result = await Csv("微信支付账单明细\r\n说明\r\n交易时间,交易类型,交易对方,商品,收/支,金额(元),当前状态,交易单号\r\n2026-11-23 12:30:00,商户消费,超市,\"苹果,梨\n水果\",支出,￥12.30,支付成功,wx123\r\n2026-11-23 13:00:00,转账,张三,转账,/,10.00,转账成功,wx124");
        Assert.HasCount(2, result.Entries);
        Assert.AreEqual("微信", result.Entries[0].Source);
        Assert.AreEqual(12.30m, result.Entries[0].Amount);
        StringAssert.Contains(result.Entries[0].Note, "苹果,梨\n水果");
        Assert.AreEqual("不计收支", result.Entries[1].Direction);
    }

    [TestMethod]
    public async Task AlipayGb18030KeepsLongTransactionIds()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = Encoding.GetEncoding("GB18030").GetBytes("交易时间,交易对方,商品说明,收/支,金额,交易状态,交易订单号\r\n2026-11-23 12:30:00,商店,午饭,支出,20.00,交易成功,\t2026112312345678901234567890\t");
        var result = await LedgerImporter.ReadAsync(new MemoryStream(bytes), "alipay.csv");
        Assert.AreEqual("支付宝", result.Entries.Single().Source);
        Assert.AreEqual("2026112312345678901234567890", result.Entries.Single().Reference);
    }

    [TestMethod]
    public async Task FailedRefundAndMalformedRowsAreExplicitlyAccountedFor()
    {
        var result = await Csv("交易时间,收/支,金额(元),当前状态,交易单号\n2026-11-23,支出,20,支付失败,1\n2026-11-23,支出,20,已全额退款,2\n2026-11-23,收入,5,退款成功,3\n2026-11-23,支出,abc,支付成功,4\n2026-11-23,支出,1.234,支付成功,5");
        Assert.AreEqual(1, result.Skipped);
        Assert.HasCount(3, result.Errors);
        Assert.AreEqual("收入", result.Entries.Single().Direction);
    }

    [TestMethod]
    public async Task ExportRoundTripsIdsAndProtectsFormulaCells()
    {
        var entry = new LedgerEntry { Amount = 10, Counterparty = "=HYPERLINK(\"test\")", Note = "带逗号,和\n换行", Category = "餐饮" };
        string export = LedgerImporter.Export([entry]);
        StringAssert.Contains(export, "\t=HYPERLINK");
        var result = await Csv(export);
        Assert.AreEqual(entry.Id, result.Entries.Single().Id);
        Assert.AreEqual(entry.Note, result.Entries.Single().Note);
        Assert.AreEqual(entry.Counterparty, result.Entries.Single().Counterparty);
    }

    [TestMethod]
    public async Task XlsxSupportsInlineSharedStringsAndNumericDates()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("xl/sharedStrings.xml").Open()))
                writer.Write("<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>支出</t></si></sst>");
            using var sheet = new StreamWriter(zip.CreateEntry("xl/worksheets/sheet1.xml").Open());
            sheet.Write($"<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row><c r=\"A1\" t=\"inlineStr\"><is><t>交易时间</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>收/支</t></is></c><c r=\"C1\" t=\"inlineStr\"><is><t>金额(元)</t></is></c></row><row><c r=\"A2\"><v>{new DateTime(2026, 11, 23).ToOADate()}</v></c><c r=\"B2\" t=\"s\"><v>0</v></c><c r=\"C2\"><v>8.50</v></c></row></sheetData></worksheet>");
        }
        stream.Position = 0;
        var result = await LedgerImporter.ReadAsync(stream, "wechat.xlsx");
        Assert.AreEqual(new DateTime(2026, 11, 23), result.Entries.Single().OccurredAt);
        Assert.AreEqual(8.5m, result.Entries.Single().Amount);
    }

    [TestMethod]
    public async Task StoreIsIdempotentIsolatesOwnersAndRetainsEdits()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "ledger-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LedgerStore(directory);
            var entry = new LedgerEntry { Id = LedgerEntry.Key("微信", "123"), Amount = 15 };
            var counts = await Task.WhenAll(store.AddAsync("backend1:user1", [entry]), store.AddAsync("backend1:user1", [entry]));
            Assert.AreEqual(1, counts.Sum());
            Assert.HasCount(0, await store.ReadAsync("backend1:user2"));
            Assert.HasCount(0, await store.ReadAsync("backend2:user1"));
            await store.SaveAsync("backend1:user1", entry with { Category = "餐饮" });
            Assert.AreEqual("餐饮", (await store.ReadAsync("backend1:user1")).Single().Category);
            Assert.AreEqual(0, await store.AddAsync("backend1:user1", [entry]));
            Assert.AreEqual(1, await store.DeleteAsync("backend1:user1", entry.Id));
            Assert.HasCount(0, await store.ReadAsync("backend1:user1"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [TestMethod]
    public async Task InvalidFilesAreRejectedWithoutCreatingEntries()
    {
        await Assert.ThrowsExactlyAsync<FormatException>(() => Csv("不是账单"));
        await Assert.ThrowsExactlyAsync<FormatException>(() => Csv("\"未闭合"));
        await Assert.ThrowsExactlyAsync<FormatException>(() => LedgerImporter.ReadAsync(new MemoryStream(new byte[LedgerImporter.MaxBytes + 1]), "bill.csv"));
        await Assert.ThrowsExactlyAsync<FormatException>(() => LedgerImporter.ReadAsync(new MemoryStream(), "bill.zip"));
    }

    [TestMethod]
    public async Task BomQuotedHeadersAndPendingPaymentsAreHandled()
    {
        var result = await Csv("\uFEFF\"交易时间\",\"收/支\",\"金额(元)\",当前状态,交易单号\n2026-11-23,支出,10,待付款,1\n2026-11-23,支出,10,支付成功,2");
        Assert.AreEqual(1, result.Skipped);
        Assert.HasCount(1, result.Entries);
        Assert.AreEqual("2", result.Entries.Single().Reference);
    }

    [TestMethod]
    public void DuplicateCandidatesRequireSameDateAmountCurrencyAndDirection()
    {
        var entry = new LedgerEntry { Amount = 10, OccurredAt = new DateTime(2026, 11, 23) };
        var other = entry with { Id = "other", Source = "支付宝" };
        Assert.IsTrue(LedgerEntry.PossibleDuplicate(entry, other));
        Assert.IsFalse(LedgerEntry.PossibleDuplicate(entry, other with { Currency = "USD" }));
        Assert.IsFalse(LedgerEntry.PossibleDuplicate(entry, other with { Direction = "收入" }));
        Assert.IsFalse(LedgerEntry.PossibleDuplicate(entry, other with { OccurredAt = entry.OccurredAt.AddDays(1) }));
    }

    [TestMethod]
    public async Task StorePersistsDeduplicatesAndIsolatesAccountsAndEnvironments()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "eshop-ledger-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LedgerStore(directory);
            var entry = new LedgerEntry { Amount = 10 };
            Assert.AreEqual(1, await store.AddAsync("backend-a:user-a", [entry, entry]));
            Assert.AreEqual(0, await store.AddAsync("backend-a:user-a", [entry]));
            Assert.HasCount(1, await new LedgerStore(directory).ReadAsync("backend-a:user-a"));
            Assert.IsEmpty(await store.ReadAsync("backend-a:user-b"));
            Assert.IsEmpty(await store.ReadAsync("backend-b:user-a"));
            await store.SaveAsync("backend-a:user-a", entry with { Amount = 12 });
            Assert.AreEqual(12m, (await store.ReadAsync("backend-a:user-a")).Single().Amount);
            await store.DeleteAsync("backend-a:user-a", entry.Id);
            Assert.IsEmpty(await store.ReadAsync("backend-a:user-a"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [TestMethod]
    public async Task ConcurrentImportsDoNotLoseEntriesAndCorruptionDoesNotOverwriteOriginal()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "eshop-ledger-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LedgerStore(directory);
            await Task.WhenAll(Enumerable.Range(1, 10).Select(n => store.AddAsync("owner", [new LedgerEntry { Amount = n }])));
            Assert.HasCount(10, await store.ReadAsync("owner"));
            string file = Directory.GetFiles(directory).Single();
            await File.WriteAllTextAsync(file, "broken-json");
            await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => store.AddAsync("owner", [new LedgerEntry { Amount = 10 }]));
            Assert.AreEqual("broken-json", await File.ReadAllTextAsync(file));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
