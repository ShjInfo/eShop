using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml;
using ClosedXML.Excel;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualBasic.FileIO;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task ExportFormatsMatchReportRowsAndTotalsOnClosedPeriod() => WithApiAsync(async (db, client, _) =>
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var month = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var period = $"?period={month}";
        var accountant = Guid.NewGuid();
        var cashier = Guid.NewGuid();
        const string chinese = "中文，带\"引号\",科目";
        const string formula = "=合成科目";
        string[] formulaLike = [formula, "+合成科目", "-合成科目", "@合成科目"];
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@accountant,'Accountant'),(@cashier,'Cashier');
            UPDATE dbo.Account SET Name=@chinese WHERE AccountCode='1001';
            UPDATE dbo.Account SET Name=@formula WHERE AccountCode='3101';
            UPDATE dbo.Account SET Name='+合成科目' WHERE AccountCode='1122';
            UPDATE dbo.Account SET Name='-合成科目' WHERE AccountCode='6001';
            UPDATE dbo.Account SET Name='@合成科目' WHERE AccountCode='6601';
            """, new { accountant, cashier, chinese, formula });

        var cash = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Account WHERE AccountCode='1001'");
        var wallet = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/receipts",
            new ShopFundPost(Guid.NewGuid(), wallet, 13.1234m, "Opening"));
        await ReadAsync<ShopFundTransaction>(client, HttpMethod.Post, Funds + "/receipts",
            new ShopFundPost(Guid.NewGuid(), wallet, 10.0101m));
        var sale = new ShopVoucherDraft(Guid.NewGuid(), today,
            [new("1122", 25.4321m, 0, AuxiliaryKey: "order:synthetic"), new("6001", 0, 25.4321m)]);
        await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, ReportsPath + "/vouchers", sale);
        await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, $"{ReportsPath}/vouchers/{sale.VoucherKey}/post", key: "export-fixture-sale");
        const decimal largeAmount = 123456789012.1234m;
        var large = new ShopVoucherDraft(Guid.NewGuid(), today,
            [new("1002", largeAmount, 0), new("3101", 0, largeAmount)]);
        await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, ReportsPath + "/vouchers", large);
        await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, $"{ReportsPath}/vouchers/{large.VoucherKey}/post", key: "export-fixture-large");
        var closed = await ReadAsync<ShopAccountingPeriod>(client, HttpMethod.Post,
            $"{ReportsPath}/periods/{today.Year}/{today.Month}/close");
        Assert.AreEqual(1, closed.Status);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2 WHERE Id=1");
        var before = await Counts();
        var trial = await ReadAsync<ShopTrialBalance>(client, HttpMethod.Get, ReportsPath + "/trial-balance" + period, actor: Viewer);
        var income = await ReadAsync<ShopIncomeStatement>(client, HttpMethod.Get, ReportsPath + "/income-statement" + period, actor: Viewer);
        var balance = await ReadAsync<ShopBalanceSheet>(client, HttpMethod.Get, ReportsPath + "/balance-sheet" + period, actor: Viewer);
        var flow = await ReadAsync<ShopCashFlowStatement>(client, HttpMethod.Get, ReportsPath + "/cash-flow" + period, actor: Viewer);
        var from = new DateOnly(today.Year, today.Month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        var dateRange = FormattableString.Invariant($"?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&accountId={cash}");
        var ledger = await ReadAsync<ShopLedgerPage>(client, HttpMethod.Get, ReportsPath + "/ledger" + dateRange, actor: Viewer);

        await Compare("trial-balance", period, trial.Total, "本期借方", trial.Debit, Owner, "期间");
        await Compare("income-statement", period, income.Total, "净利润", income.NetIncome, accountant, "期间");
        await Compare("balance-sheet", period, balance.Total, "累计利润", balance.AccumulatedProfit, Viewer, "期间");
        await Compare("cash-flow", period, flow.Total, "期末", flow.Closing, Viewer, "期间");
        await Compare("ledger", dateRange, (int)ledger.Total, "期末", ledger.Closing, Viewer, "日期");
        await Compare("ledger", period + "&auxiliary=order%3Asynthetic", 1, "期末", 25.4321m, Viewer, "日期");
        await Compare("ledger", period + "&auxiliary=missing", 0, "期末", 0m, Viewer, "日期");
        await ErrorAsync(client, HttpMethod.Get, ExportPath("trial-balance", period, "xlsx"), 403, "forbidden", actor: cashier);
        await ErrorAsync(client, HttpMethod.Get, ExportPath("trial-balance", "?period=1900-01", "csv"), 404, "period_not_found");
        await ErrorAsync(client, HttpMethod.Get, ExportPath("ledger", period + "&accountId=999999", "csv"), 404, "account_not_found");
        await ErrorAsync(client, HttpMethod.Get, ExportPath("ledger", "?from=2026-01-01", "csv"), 400, "validation_error");
        await ErrorAsync(client, HttpMethod.Get, ExportPath("ledger", period + "&from=2026-01-01", "csv"), 400, "validation_error");
        await ErrorAsync(client, HttpMethod.Get, ExportPath("trial-balance", period + "&accountId=1", "csv"), 400, "validation_error");
        await ErrorAsync(client, HttpMethod.Get, ExportPath("trial-balance", period, "tsv"), 400, "validation_error");
        await ErrorAsync(client, HttpMethod.Get, ExportPath("trial-balance", period + "&format=xlsx", "csv"), 400, "validation_error");

        Assert.AreEqual(before, await Counts());
        Assert.AreEqual(14, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='AccountingReportExport'"));
        Assert.AreEqual(14, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='AccountingReportExport' AND Action='Export'
                AND OperatorId IN (@owner,@accountant,@viewer) AND BeforeJson IS NULL
                AND AfterJson ?& ARRAY['Report','Period','Format','RowCount','GeneratedAtUtc']
                AND (SELECT count(*) FROM jsonb_object_keys(AfterJson))=5
            """, new { owner = Owner, accountant, viewer = Viewer }));

        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.fail_export_audit_fixture() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE SQLSTATE '57P03' USING MESSAGE='Isolated export audit failure';
            END;
            $$;
            CREATE TRIGGER FailExportAuditFixture BEFORE INSERT ON dbo.DocumentAudit FOR EACH ROW
                WHEN (NEW.EntityType='AccountingReportExport') EXECUTE FUNCTION dbo.fail_export_audit_fixture();
            """);
        using var failedRequest = new HttpRequestMessage(HttpMethod.Get, ExportPath("trial-balance", period, "xlsx"));
        failedRequest.Headers.Add("X-Test-Person", Viewer.ToString());
        using var failed = await client.SendAsync(failedRequest, Ct);
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.AreEqual("application/problem+json", failed.Content.Headers.ContentType?.MediaType);
        Assert.IsNull(failed.Content.Headers.ContentDisposition);
        Assert.IsFalse(failed.Headers.Contains("X-Export-Rows"));
        Assert.AreEqual(14, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='AccountingReportExport'"));

        Task<string?> Counts() => db.ExecuteScalarAsync<string>("""
            SELECT concat_ws(':',(SELECT count(*) FROM dbo.Voucher),(SELECT count(*) FROM dbo.VoucherEntry),
                (SELECT count(*) FROM dbo.FundTransaction),(SELECT count(*) FROM dbo.AccountingPeriod),
                (SELECT count(*) FROM dbo.OpeningBalance),(SELECT count(*) FROM dbo.InventoryLedger))
            """);

        async Task Compare(string report, string query, int count, string totalLabel, decimal amount, Guid actor, string firstColumn)
        {
            using var csvResponse = await Download(client, report, query, "csv", actor, count);
            var csv = await csvResponse.Content.ReadAsByteArrayAsync(Ct);
            CollectionAssert.AreEqual(new byte[] { 239, 187, 191 }, csv[..3]);
            using var csvReader = new TextFieldParser(new MemoryStream(csv), Encoding.UTF8, detectEncoding: true);
            csvReader.SetDelimiters(",");
            csvReader.TrimWhiteSpace = false;
            var columns = csvReader.ReadFields()!;
            Assert.AreEqual(firstColumn, columns[0]);
            List<string[]> rows = [];
            while (!csvReader.EndOfData)
                rows.Add(csvReader.ReadFields()!);
            Assert.AreEqual(count, rows.Count(row => !row[0].StartsWith("汇总：", StringComparison.Ordinal)));
            Assert.IsTrue(rows.All(row => row.Length == columns.Length));
            Assert.AreEqual(amount.ToString("0.0000", CultureInfo.InvariantCulture),
                rows.Single(row => row[0] == "汇总：" + totalLabel)[^1]);

            using var excelResponse = await Download(client, report, query, "xlsx", actor, count);
            var xlsx = await excelResponse.Content.ReadAsByteArrayAsync(Ct);
            using var book = new XLWorkbook(new MemoryStream(xlsx));
            var sheet = book.Worksheets.Single();
            Assert.IsLessThanOrEqualTo(31, sheet.Name.Length);
            Assert.Contains("制表时间（UTC）", sheet.Cell(2, 1).GetString());
            Assert.AreEqual(rows.Count + 3, sheet.LastRowUsed()!.RowNumber());
            for (var i = 0; i < columns.Length; i++)
                Assert.AreEqual(columns[i], sheet.Cell(3, i + 1).GetString());

            for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                for (var columnIndex = 0; columnIndex < columns.Length; columnIndex++)
                {
                    var text = rows[rowIndex][columnIndex];
                    var cell = sheet.Cell(rowIndex + 4, columnIndex + 1);
                    Assert.IsFalse(cell.HasFormula);
                    if (cell.DataType == XLDataType.Number)
                    {
                        Assert.AreEqual("#,##0.0000", cell.Style.NumberFormat.Format);
                        Assert.AreEqual(text, cell.GetValue<decimal>().ToString("0.0000", CultureInfo.InvariantCulture));
                    }
                    else
                        Assert.AreEqual(text.StartsWith('\'') && formulaLike.Contains(text[1..]) ? text[1..] : text, cell.GetString());
                }
            }

            if (report == "trial-balance")
            {
                Assert.AreEqual(chinese, rows.Single(row => row[1] == "1001")[2]);
                foreach (var injectedText in formulaLike)
                    Assert.IsTrue(rows.Any(row => row[2] == "'" + injectedText), injectedText);
                Assert.AreEqual(trial.Items.Single(row => row.AccountCode == "1001").ClosingDebit,
                    decimal.Parse(rows.Single(row => row[1] == "1001")[7], CultureInfo.InvariantCulture));
                var largeRow = rows.FindIndex(row => row[1] == "1002");
                Assert.AreEqual("123456789012.1234", sheet.Cell(largeRow + 4, 6).GetString());
                Assert.AreEqual(XLDataType.Text, sheet.Cell(largeRow + 4, 6).DataType);
            }
            if (query.EndsWith("order%3Asynthetic", StringComparison.Ordinal))
                Assert.AreEqual("order:synthetic", rows[0][4]);

            if (Environment.GetEnvironmentVariable("ESHOP_REPORT_EXPORT_SAMPLES") is { } directory &&
                !query.Contains("auxiliary=", StringComparison.Ordinal))
            {
                await File.WriteAllBytesAsync(Path.Combine(directory, report + ".csv"), csv, Ct);
                await File.WriteAllBytesAsync(Path.Combine(directory, report + ".xlsx"), xlsx, Ct);
            }
        }
    });

    [TestMethod]
    public Task LedgerExportChecks100000RowBoundaryBeforeSendingFileOrWritingAudit() => WithApiAsync(async (db, client, _) =>
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var month = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        await db.ExecuteAsync("INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(@year,@month) ON CONFLICT DO NOTHING",
            new { year = today.Year, month = today.Month });
        var cash = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Account WHERE AccountCode='1001'");
        var equity = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Account WHERE AccountCode='3101'");
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            // Bulk fixture only. The voucher-level deferred trigger still validates the final totals.
            await db.ExecuteAsync("ALTER TABLE dbo.VoucherEntry DISABLE TRIGGER VoucherEntryBalance", transaction: tx);
            var voucher = await db.ExecuteScalarAsync<long>("""
                INSERT INTO dbo.Voucher(VoucherKey,VoucherDate,PeriodId,SourceType,SourceId,TotalDebit,TotalCredit,CreatedBy,RequestHash)
                SELECT gen_random_uuid(),@today,Id,'Manual',gen_random_uuid(),100000,100000,@owner,repeat('a',64)
                FROM dbo.AccountingPeriod WHERE Year=@year AND Month=@month RETURNING Id
                """, new { today, year = today.Year, month = today.Month, owner = Owner }, tx);
            await db.ExecuteAsync("""
                INSERT INTO dbo.VoucherEntry(VoucherId,LineNo,AccountId,Debit,Credit)
                SELECT @voucher,i,@cash,1,0 FROM generate_series(1,100000) i
                UNION ALL SELECT @voucher,100001,@equity,0,100000;
                UPDATE dbo.Voucher SET Status=1,VoucherNumber='G9-EXPORT-LIMIT',PostedBy=@owner,PostedOnUtc=now() WHERE Id=@voucher;
                ALTER TABLE dbo.VoucherEntry ENABLE TRIGGER VoucherEntryBalance;
                """, new { voucher, cash, equity, owner = Owner }, tx);
            await tx.CommitAsync(Ct);
        }

        await ErrorAsync(client, HttpMethod.Get, ExportPath("ledger", $"?period={month}", "xlsx"), 409, "export_too_large");
        await ErrorAsync(client, HttpMethod.Get, ExportPath("ledger", $"?period={month}", "pdf"), 409, "export_too_large");
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='AccountingReportExport'"));
        using var response = await Download(client, "ledger", $"?period={month}&accountId={cash}", "csv", Viewer, 100_000);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        var lines = 0;
        while (await reader.ReadLineAsync(Ct) is not null)
            lines++;
        Assert.AreEqual(100_005, lines); // Header, 100,000 data rows and four totals.

        using var excel = await Download(client, "ledger", $"?period={month}&accountId={cash}", "xlsx", Viewer, 100_000);
        using var archive = new ZipArchive(await excel.Content.ReadAsStreamAsync(Ct));
        using var worksheet = XmlReader.Create(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var worksheetRows = 0;
        while (worksheet.Read())
        {
            if (worksheet.NodeType == XmlNodeType.Element && worksheet.LocalName == "row")
                worksheetRows++;
        }
        Assert.AreEqual(100_007, worksheetRows); // Title, metadata, header, data and totals.
    });

    private static string ExportPath(string report, string query, string format) =>
        $"{ReportsPath}/reports/{report}/export{query}&format={format}";

    private async Task<HttpResponseMessage> Download(HttpClient client, string report, string query, string format, Guid actor, int rows)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ExportPath(report, query, format));
        request.Headers.Add("X-Test-Person", actor.ToString());
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
            response.IsSuccessStatusCode ? null : await response.Content.ReadAsStringAsync(Ct));
        Assert.IsTrue(response.Headers.CacheControl?.NoStore);
        Assert.AreEqual(rows.ToString(CultureInfo.InvariantCulture), response.Headers.GetValues("X-Export-Rows").Single());
        Assert.AreEqual(format switch
        {
            "csv" => "text/csv",
            "pdf" => "application/pdf",
            _ => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
        },
            response.Content.Headers.ContentType!.MediaType);
        var attachment = response.Content.Headers.ContentDisposition!;
        Assert.AreEqual("attachment", attachment.DispositionType);
        var filename = attachment.FileNameStar ?? attachment.FileName!;
        Assert.StartsWith($"eshop-{report}-", filename);
        Assert.EndsWith("." + format, filename);
        return response;
    }
}
