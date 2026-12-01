using System.Net;
using System.Net.Http.Json;
using System.Text;
using Dapper;
using eShop.Shop.API;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task VoucherDraftSavesOriginalDocumentsAtomically() => WithApiAsync(async (db, client, _) =>
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var document = new ShopVoucherDocumentUpload(Guid.NewGuid(), "隔离回单.pdf", "application/pdf", "%PDF-test"u8.ToArray(), LineNo: 1);
        var common = document with { DocumentKey = Guid.NewGuid(), FileName = "整张凭证.pdf", LineNo = null };
        var draft = new ShopVoucherDraft(Guid.NewGuid(), date,
            [new("1001", 10, 0, Summary: "隔离回单"), new("3101", 0, 10)], Documents: [document, common]);
        await ErrorAsync(client, HttpMethod.Post, VoucherPath, 400, "validation_error",
            draft with { Documents = [document with { LineNo = 3 }] });
        var saved = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath, draft);
        Assert.AreEqual(0, saved.Header.Status);
        Assert.AreEqual(1, saved.Documents!.Single(item => item.DocumentKey == document.DocumentKey).LineNo);
        Assert.IsNull(saved.Documents!.Single(item => item.DocumentKey == common.DocumentKey).LineNo);
        var reopened = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Get, $"{VoucherPath}/{draft.VoucherKey}");
        CollectionAssert.AreEquivalent(saved.Documents, reopened.Documents);
        var replay = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath, draft);
        Assert.AreEqual(saved.Header.Id, replay.Header.Id);
        var stored = await ReadAsync<ShopVoucherDocumentUpload>(client, HttpMethod.Get,
            $"{VoucherPath}/{draft.VoucherKey}/documents/{document.DocumentKey}");
        CollectionAssert.AreEqual(document.Data, stored.Data);
        Assert.AreEqual(1, stored.LineNo);
        var conflict = draft with { VoucherKey = Guid.NewGuid() };
        await ErrorAsync(client, HttpMethod.Post, VoucherPath, 409, "duplicate_request", conflict);
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>(
            "SELECT EXISTS(SELECT 1 FROM dbo.Voucher WHERE VoucherKey=@VoucherKey)", conflict));
    });

    [TestMethod]
    public Task PackALedgerDateRangeAndExportsUseTheSameRowsAcrossMonths() => WithApiAsync(async (db, client, _) =>
    {
        var now = DateTime.UtcNow;
        var second = new DateOnly(now.Year, now.Month, 1);
        var first = second.AddMonths(-1);
        var last = second.AddDays(2);
        var cash = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Account WHERE AccountCode='1001'");
        var cashier = Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@cashier,'Cashier')", new { cashier });

        async Task PostVoucher(DateOnly date, decimal amount)
        {
            var draft = new ShopVoucherDraft(Guid.NewGuid(), date,
                [new("1001", amount, 0, Summary: "跨月明细账样本"), new("3101", 0, amount)]);
            await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath, draft);
            await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, $"{VoucherPath}/{draft.VoucherKey}/post",
                key: draft.VoucherKey.ToString("N"));
        }

        await PostVoucher(first, 5m);
        await PostVoucher(first.AddDays(8), 10.25m);
        await PostVoucher(second, 21.52m);
        await db.ExecuteAsync("UPDATE dbo.Account SET IsActive=false WHERE Id=@cash", new { cash });
        var accounts = await ReadAsync<ShopAccountingAccount[]>(client, HttpMethod.Get, ReportsPath + "/accounts", actor: Viewer);
        Assert.IsFalse(accounts.Single(account => account.Id == cash).IsActive);

        var start = first.AddDays(1);
        var range = FormattableString.Invariant($"?from={start:yyyy-MM-dd}&to={last:yyyy-MM-dd}");
        var query = range + FormattableString.Invariant($"&accountId={cash}");
        var all = await ReadAsync<ShopLedgerPage>(client, HttpMethod.Get, ReportsPath + "/ledger" + range, actor: Viewer);
        Assert.AreEqual(4L, all.Total);
        var ledger = await ReadAsync<ShopLedgerPage>(client, HttpMethod.Get, ReportsPath + "/ledger" + query, actor: Viewer);
        Assert.AreEqual(2L, ledger.Total);
        Assert.AreEqual(5m, ledger.Opening);
        Assert.AreEqual(31.77m, ledger.Debit);
        Assert.AreEqual(0m, ledger.Credit);
        Assert.AreEqual(36.77m, ledger.Closing);
        Assert.IsTrue(ledger.Items.All(line => line.AccountId == cash));
        var page = await ReadAsync<ShopLedgerPage>(client, HttpMethod.Get, ReportsPath + "/ledger" + query + "&pageSize=1&pageIndex=1", actor: Viewer);
        Assert.AreEqual(ledger.Items[1], page.Items.Single());
        Assert.AreEqual(ledger.Total, page.Total);

        using var csvResponse = await Download(client, "ledger", query, "csv", Viewer, (int)ledger.Total);
        using var pdfResponse = await Download(client, "ledger", query, "pdf", Viewer, (int)ledger.Total);
        var periodToken = $"{ledger.From}_{ledger.To}";
        Assert.Contains(periodToken, csvResponse.Content.Headers.ContentDisposition!.FileName!);
        Assert.Contains(periodToken, pdfResponse.Content.Headers.ContentDisposition!.FileName!);
        var csv = await csvResponse.Content.ReadAsByteArrayAsync(Ct);
        var csvText = Encoding.UTF8.GetString(csv);
        Assert.StartsWith("\uFEFF日期,凭证编号,科目编码,科目名称,", csvText);
        foreach (var line in ledger.Items)
            Assert.Contains(FormattableString.Invariant($"{line.VoucherDate},{line.VoucherNumber},{line.AccountCode},{line.AccountName},,{line.Debit:0.0000},{line.Credit:0.0000},{line.Balance:0.0000}"), csvText);
        var pdf = await pdfResponse.Content.ReadAsByteArrayAsync(Ct);
        Assert.IsTrue(pdf.AsSpan().StartsWith("%PDF-"u8));
        if (Environment.GetEnvironmentVariable("ESHOP_PACK_A_EVIDENCE") is { Length: > 0 } evidence)
        {
            await File.WriteAllBytesAsync(Path.Combine(evidence, "ledger-date-range.csv"), csv, Ct);
            await File.WriteAllBytesAsync(Path.Combine(evidence, "ledger-date-range.pdf"), pdf, Ct);
        }

        var reversed = FormattableString.Invariant($"?from={last:yyyy-MM-dd}&to={start:yyyy-MM-dd}");
        await ErrorAsync(client, HttpMethod.Get, ReportsPath + "/ledger" + reversed, 400, "validation_error", actor: Viewer);
        await ErrorAsync(client, HttpMethod.Get, ExportPath("ledger", reversed, "csv"), 400, "validation_error", actor: Viewer);
        await ErrorAsync(client, HttpMethod.Get, ExportPath("ledger", query, "pdf"), 403, "forbidden", actor: cashier);
        await db.ExecuteAsync("UPDATE dbo.AccountingPeriod SET OpeningRevision=1 WHERE Year=@year AND Month=@month",
            new { year = second.Year, month = second.Month });
        foreach (var path in new[] { ReportsPath + "/ledger" + query, ExportPath("ledger", query, "pdf") })
        {
            using var response = await SendAsync(client, HttpMethod.Get, path, null, null, Viewer);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct);
            Assert.AreEqual("明细账日期范围跨过期初切换，请按期初日期分段查询。", problem.GetProperty("detail").GetString());
        }
    });
}
