using System.Globalization;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using PdfSharp.Pdf.IO;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task PdfExportsReconcileClosedReportsAndPaginateLedger() => WithApiAsync(async (db, client, _) =>
    {
        const string shopName = "合成店铺：财务样例";
        const string longAuxiliary = "order:合成辅助核算用于跨行显示和复核分页，编号ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789结束";
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var month = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var query = $"?period={month}";
        var accountant = Guid.NewGuid();
        var cashier = Guid.NewGuid();
        await db.ExecuteAsync("""
            UPDATE dbo.ShopInstance SET Name=@shopName WHERE Id=1;
            INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@accountant,'Accountant'),(@cashier,'Cashier');
            """, new { shopName, accountant, cashier });

        var fund = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/receipts",
            new ShopFundPost(Guid.NewGuid(), fund, 125.1234m, "Opening"));
        await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/payments",
            new ShopFundPost(Guid.NewGuid(), fund, 15.4567m));

        var lines = Enumerable.Range(1, 78)
            .Select(index => new ShopVoucherLineInput("1122", index + 0.0001m, 0,
                AuxiliaryKey: index == 1 ? longAuxiliary : "order:合成"))
            .ToList();
        lines.Add(new("6001", 0, lines.Sum(line => line.Debit)));
        var draft = new ShopVoucherDraft(Guid.NewGuid(), today, lines.ToArray());
        await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, ReportsPath + "/vouchers", draft);
        await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, $"{ReportsPath}/vouchers/{draft.VoucherKey}/post", key: "pdf-fixture-post");
        var closed = await ReadAsync<ShopAccountingPeriod>(client, HttpMethod.Post,
            $"{ReportsPath}/periods/{today.Year}/{today.Month}/close");
        Assert.AreEqual(1, closed.Status);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2 WHERE Id=1");
        var before = await BusinessCounts();

        var trial = await ReadAsync<ShopTrialBalance>(client, HttpMethod.Get, ReportsPath + "/trial-balance" + query);
        var income = await ReadAsync<ShopIncomeStatement>(client, HttpMethod.Get, ReportsPath + "/income-statement" + query);
        var balance = await ReadAsync<ShopBalanceSheet>(client, HttpMethod.Get, ReportsPath + "/balance-sheet" + query);
        var flow = await ReadAsync<ShopCashFlowStatement>(client, HttpMethod.Get, ReportsPath + "/cash-flow" + query);
        var funds = await ReadAsync<ShopFundBalance[]>(client, HttpMethod.Get, Funds + "/balances");
        Assert.AreEqual(funds.Sum(row => row.Closing), flow.Closing);
        Assert.AreEqual(income.NetIncome, balance.AccumulatedProfit);
        Assert.AreEqual(trial.Debit, trial.Credit);
        var account = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Account WHERE AccountCode='1122'");
        var from = new DateOnly(today.Year, today.Month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        var ledgerQuery = FormattableString.Invariant($"?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&accountId={account}");
        var ledger = await ReadAsync<ShopLedgerPage>(client, HttpMethod.Get, ReportsPath + "/ledger" + ledgerQuery + "&pageSize=100");
        var ledgerExportQuery = query + $"&accountId={account}";

        await Save("trial-balance", "试算平衡表", trial.Total, true, Owner, query,
            [("期初借方", trial.OpeningDebit), ("期初贷方", trial.OpeningCredit), ("本期借方", trial.Debit),
             ("本期贷方", trial.Credit), ("期末借方", trial.ClosingDebit), ("期末贷方", trial.ClosingCredit)]);
        await Save("income-statement", "利润表", income.Total, false, accountant, query,
            [("收入", income.Revenue), ("成本", income.Cost), ("费用", income.Expenses), ("净利润", income.NetIncome)]);
        await Save("balance-sheet", "资产负债表", balance.Total, false, Viewer, query,
            [("资产", balance.Assets), ("负债", balance.Liabilities), ("未计利润的权益", balance.EquityBeforeProfit),
             ("累计利润", balance.AccumulatedProfit), ("所有者权益", balance.Equity)]);
        await Save("cash-flow", "现金流量表", flow.Total, false, Viewer, query,
            [("期初", flow.Opening), ("流入", flow.Inflows), ("流出", flow.Outflows), ("净额", flow.NetFlow),
             ("期末", flow.Closing), ("经营净额", flow.OperatingNet), ("投资净额", flow.InvestingNet),
             ("筹资净额", flow.FinancingNet), ("未分类净额", flow.UnclassifiedNet)]);
        await Save("ledger", "明细账", (int)ledger.Total, true, Viewer, ledgerExportQuery,
            [("期初", ledger.Opening), ("借方", ledger.Debit), ("贷方", ledger.Credit), ("期末", ledger.Closing)]);

        using var empty = await Download(client, "ledger", query + "&auxiliary=absent", "pdf", Viewer, 0);
        using var emptyPdf = PdfReader.Open(new MemoryStream(await empty.Content.ReadAsByteArrayAsync(Ct)), PdfDocumentOpenMode.Import);
        Assert.AreEqual(1, emptyPdf.PageCount);
        await ErrorAsync(client, HttpMethod.Get, ExportPath("ledger", query, "pdf"), 403, "forbidden", actor: cashier);
        await ErrorAsync(client, HttpMethod.Get, ExportPath("trial-balance", "?period=1900-01", "pdf"), 404, "period_not_found");
        Assert.AreEqual(before, await BusinessCounts());
        Assert.AreEqual(6, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.DocumentAudit
            WHERE EntityType='AccountingReportExport' AND Action='Export' AND AfterJson->>'Format'='pdf'
              AND (SELECT count(*) FROM jsonb_object_keys(AfterJson))=5
              AND AfterJson ?& ARRAY['Report','Period','Format','RowCount','GeneratedAtUtc'] AND BeforeJson IS NULL
            """));

        Task<string?> BusinessCounts() => db.ExecuteScalarAsync<string>("""
            SELECT concat_ws(':', (SELECT count(*) FROM dbo.Voucher), (SELECT count(*) FROM dbo.VoucherEntry),
                (SELECT count(*) FROM dbo.FundTransaction), (SELECT count(*) FROM dbo.InventoryLedger))
            """);

        async Task Save(string report, string title, int rows, bool landscape, Guid actor, string filter,
            (string Label, decimal Amount)[] totals)
        {
            using var response = await Download(client, report, filter, "pdf", actor, rows);
            var bytes = await response.Content.ReadAsByteArrayAsync(Ct);
            var directory = Environment.GetEnvironmentVariable("ESHOP_REPORT_PDF_SAMPLES");
            if (directory is not null)
                await File.WriteAllBytesAsync(Path.Combine(directory, report + ".pdf"), bytes, Ct);
            var structure = Encoding.Latin1.GetString(bytes);
            Assert.Contains("/FontFile2", structure);
            Assert.Contains("/ToUnicode", structure);
            var fontNames = System.Text.RegularExpressions.Regex.Matches(structure, @"/BaseFont\s*/([^\s]+)")
                .Select(match => match.Groups[1].Value.Replace("#20", "", StringComparison.Ordinal)).ToArray();
            Assert.IsNotEmpty(fontNames);
            foreach (var name in fontNames)
                Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Z]{6}\+NotoSansSC"), name);
            using var pdf = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
            Assert.AreEqual(title, pdf.Info.Title);
            Assert.AreEqual("eShop", pdf.Info.Creator);
            Assert.IsFalse(structure.Contains(shopName, StringComparison.Ordinal));
            Assert.IsTrue(string.IsNullOrEmpty(pdf.Info.Author));
            Assert.IsGreaterThanOrEqualTo(report == "ledger" ? 3 : 1, pdf.PageCount);
            foreach (var page in pdf.Pages)
            {
                Assert.AreEqual(landscape ? 842 : 595, page.Width.Point, 1);
                Assert.AreEqual(landscape ? 595 : 842, page.Height.Point, 1);
            }

            if (directory is not null)
            {
                var expected = new
                {
                    title, month, shopName, pages = pdf.PageCount, rows,
                    totals = totals.ToDictionary(total => total.Label,
                        total => total.Amount.ToString("#,##0.0000", CultureInfo.InvariantCulture)),
                    ledger = report == "ledger" ? ledger.Items.Select(item => new
                    {
                        item.AuxiliaryKey, debit = item.Debit.ToString("#,##0.0000", CultureInfo.InvariantCulture),
                        balance = item.Balance.ToString("#,##0.0000", CultureInfo.InvariantCulture)
                    }).ToArray() : null
                };
                await File.WriteAllTextAsync(Path.Combine(directory, report + ".json"), JsonSerializer.Serialize(expected), Ct);
            }
        }
    });
}
