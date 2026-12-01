using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using eShop.PlatformBilling;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task FeeReportUsesPostedNetSalesAndKeepsReceiptsAndBillingDistrictSeparate()
    {
        var ct = CancellationToken.None;
        var local = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        var today = DateOnly.FromDateTime(local.Date);
        var period = new DateOnly(local.Year, local.Month, 1);
        var month = period.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var admin = await OwnerAsync();
        var owner = await OwnerAsync();
        var application = await Repository.SubmitApplicationAsync($"fees-{Guid.NewGuid():N}", Submit(), ct);
        var approval = await Repository.ReviewApplicationAsync(application.Id, admin, new(Shop(owner), "通过"), true, ct);
        var shop = approval.ShopId!.Value;
        var district = Guid.NewGuid();
        var procurementDistrict = Guid.NewGuid();
        var captain = await OwnerAsync();
        var person = Guid.NewGuid();
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:platformdb"] = ConnectionString,
            ["ShopProvisioning:DatabasePrefix"] = $"eshop_fee_test_{Guid.NewGuid():N}"[..25],
            ["ShopProvisioning:PlatformBaseUrl"] = "https://platform.test",
            ["Identity:Url"] = "https://identity.example"
        }).Build();
        var database = ShopProvisioningService.DatabaseName(settings, shop);
        await using var platform = new NpgsqlConnection(ConnectionString);
        await platform.ExecuteAsync("""
            UPDATE dbo.ShopApplication SET Status=2 WHERE Id=@applicationId;
            INSERT INTO dbo.PersonRoles(Person_Id,CustomerRole_Id)
            SELECT p.id,r.id FROM dbo.Person p CROSS JOIN dbo.CustomerRole r
            WHERE p.PersonGuid=@admin AND r.SystemName='PlatformAdministrators' ON CONFLICT DO NOTHING;
            INSERT INTO community.district(id,document)
            VALUES(@district,jsonb_build_object('name','收费测试小区','active',true,'shops',jsonb_build_array(@shop),'customers',jsonb_build_array(@person)));
            """, new { applicationId = application.Id, admin, district, shop, person });
        try
        {
            await new ShopProvisioningService(settings, Repository, NullLogger<ShopProvisioningService>.Instance)
                .InitializeAsync(shop, ct);
            await using var store = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString) { Database = database }.ConnectionString);
            await store.OpenAsync(ct);
            await SaveFeeVoucherAsync(store, period, owner, "SalesDelivery", 1000, true);
            await SaveFeeVoucherAsync(store, period, owner, "SalesReturn", -250, true);
            await SaveFeeVoucherAsync(store, period, owner, "SalesDelivery", 800, false);
            await SaveFeeVoucherAsync(store, period, owner, "Manual", 500, true);

            await using var app = await TestAppAsync(new RegistrationCountHandler(person, period.AddMonths(1)),
                new ProcurementFinanceRecipientsHandler(), selfHostingSettings: settings.AsEnumerable(), governance: true, feeReport: true);
            using var client = app.GetTestClient();
            const string url = "/api/platform/fee-report";
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await client.GetAsync(url, ct)).StatusCode);
            GovernanceIdentity(client, "customer", "fee-customer");
            Assert.AreEqual(HttpStatusCode.Forbidden, (await client.GetAsync(url, ct)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await client.GetAsync(url + "/accounting", ct)).StatusCode);
            GovernanceIdentity(client, "shop-platform-admin", "fee-admin");
            client.DefaultRequestHeaders.Add("X-Test-Person", admin.ToString());
            client.DefaultRequestHeaders.Authorization = new("Bearer", "fixture");

            async Task<PlatformFeeReport> ReadAsync(string suffix = "") =>
                (await client.GetFromJsonAsync<PlatformFeeReport>(url + suffix, ct))!;
            PlatformFeeShop GetShop(PlatformFeeReport data) =>
                data.Districts.Single(d => d.DistrictId == district).Shops.Single(s => s.Id == shop);
            async Task<HttpStatusCode> RecordAsync(PlatformFeeCommand command)
            {
                using var result = await client.PostAsJsonAsync($"{url}/{month}/{shop}", command, ct);
                return result.StatusCode;
            }
            async Task CheckFeePostingAsync(decimal received, params (string Reference, decimal Amount)[] receipts)
            {
                const decimal receivable = 206.50m;
                var outstanding = receivable - received;
                var report = await ReadAsync($"?month={month}");
                var fee = GetShop(report);
                var districtReport = report.Districts.Single(row => row.DistrictId == district);
                var accounting = (await client.GetFromJsonAsync<PlatformFeeAccountingReport>(
                    $"{url}/accounting?month={month}&shopId={shop}", ct))!;
                var consolidated = (await client.GetFromJsonAsync<PlatformResponsibilityReport>(
                    $"/api/platform/responsibility-centers?month={month}", ct))!;
                var center = consolidated.Centers.Single(row => row.Key == district.ToString("D"));
                var control = consolidated.Control!;
                var expected = (receivable, received, outstanding);
                Assert.AreEqual(((decimal?)receivable, received, (decimal?)outstanding),
                    (fee.Receivable, fee.Received, fee.Outstanding));
                Assert.AreEqual(expected, (districtReport.Receivable, districtReport.Received, districtReport.Outstanding));
                Assert.AreEqual(expected, (accounting.Totals.Receivable, accounting.Totals.Received, accounting.Totals.Outstanding));
                Assert.AreEqual(expected, (center.Receivable, center.Received, center.Outstanding));
                Assert.AreEqual(expected, (control.Receivable, control.Received, control.Outstanding));
                Assert.AreEqual(outstanding, accounting.Totals.LedgerBalance);
                Assert.AreEqual((outstanding, received, receivable, receivable + received, receivable + received),
                    (control.ArBalance, control.CashIn, control.Income, control.Debit, control.Credit));
                Assert.IsTrue(consolidated.Balanced);
                Assert.AreEqual(0, accounting.Totals.Discrepancies);

                var sourceBill = await platform.QuerySingleAsync<(string Reference, decimal Net, decimal Transaction, decimal Tool, Guid District)>("""
                    SELECT bill_reference,net_sales,transaction_fee,billed_tool_fee,district_id
                    FROM billing.platform_shop_fee_month WHERE month_start=@period AND shop_id=@shop
                    """, new { period, shop });
                Assert.AreEqual(("bill-1", 750m, 7.50m, 199m, district), sourceBill);
                var sourceReceipts = (await platform.QueryAsync<(string Reference, decimal Amount)>("""
                    SELECT reference,amount FROM billing.platform_shop_fee_receipt
                    WHERE month_start=@period AND shop_id=@shop ORDER BY reference
                    """, new { period, shop })).ToArray();
                CollectionAssert.AreEqual(receipts, sourceReceipts);

                var bill = accounting.Vouchers.Single(voucher => voucher.Kind == "bill");
                Assert.AreEqual(fee.BillVoucherId, bill.Id);
                Assert.AreEqual((sourceBill.Reference, sourceBill.Transaction, sourceBill.Tool),
                    (bill.Reference, bill.TransactionFee, bill.ToolFee));
                async Task CheckEntriesAsync(long id, params (string Account, decimal Debit, decimal Credit)[] entries)
                {
                    var actual = (await platform.QueryAsync<(string Account, decimal Debit, decimal Credit)>("""
                        SELECT account_code,debit,credit FROM platform_finance.fee_entry
                        WHERE voucherid=@id ORDER BY account_code
                        """, new { id })).ToArray();
                    CollectionAssert.AreEqual(entries, actual);
                }
                await CheckEntriesAsync(bill.Id, ("1122", receivable, 0m), ("6001-01", 0m, 7.50m), ("6001-02", 0m, 199m));
                Assert.AreEqual(1 + receipts.Length, accounting.Vouchers.Length);
                foreach (var source in receipts)
                {
                    var posted = accounting.Vouchers.Single(voucher => voucher.Kind == "receipt" && voucher.Reference == source.Reference);
                    Assert.AreEqual((source.Amount, today, "测试银行（尾号 2010）"), (posted.CashAmount, posted.PostingDate, posted.BankLabel));
                    await CheckEntriesAsync(posted.Id, ("1002", source.Amount, 0m), ("1122", 0m, source.Amount));
                }
            }

            var initial = await ReadAsync();
            Assert.AreEqual(month, initial.Month);
            Assert.AreEqual(3, initial.Total.RegisteredCustomers);
            Assert.AreEqual(2, initial.Districts.Single(d => d.DistrictId == Guid.Empty).RegisteredCustomers);
            var bucket = initial.Districts.Single(d => d.DistrictId == district);
            Assert.AreEqual(1, bucket.OpenedShops);
            Assert.AreEqual(1, bucket.RegisteredCustomers);
            Assert.AreEqual(750m, GetShop(initial).NetSales);
            Assert.AreEqual(7.50m, GetShop(initial).TransactionFee);
            Assert.IsNull(GetShop(initial).ToolFee);
            Assert.IsNull(GetShop(initial).Estimated);
            Assert.AreEqual(HttpStatusCode.NoContent, await RecordAsync(new("tool", "agreement-1", true, null)));
            Assert.AreEqual(206.50m, GetShop(await ReadAsync()).Estimated);
            Assert.AreEqual(HttpStatusCode.Conflict, await RecordAsync(new("bill", "bill-1", null, 206.50m)));
            using var setup = await client.PostAsJsonAsync(url + "/accounting/setup",
                new PlatformFeeAccountingSetup("测试签约主体", "测试银行（尾号 2010）"), ct);
            Assert.AreEqual(HttpStatusCode.NoContent, setup.StatusCode);
            var header = await client.GetFromJsonAsync<PlatformFeeAccountingHeader>(url + "/accounting/header", ct);
            Assert.AreEqual("测试签约主体", header!.LegalName);
            var bankId = header.BankAccounts.Single().Id;
            Assert.AreEqual(HttpStatusCode.Conflict, await RecordAsync(new("bill", "bill-1", null, 200)));
            Assert.AreEqual(HttpStatusCode.NoContent, await RecordAsync(new("bill", "bill-1", null, 206.50m)));
            Assert.AreEqual(HttpStatusCode.NoContent, await RecordAsync(new("bill", "bill-1", null, 206.50m)));
            await CheckFeePostingAsync(0m);
            Assert.AreEqual(HttpStatusCode.Conflict, await RecordAsync(new("tool", "exemption", false, null)));
            Assert.AreEqual(HttpStatusCode.Conflict, await RecordAsync(new("receipt", "receipt-1", null, 50)));
            Assert.AreEqual(HttpStatusCode.Conflict, await RecordAsync(new("receipt", "receipt-1", null, 50, today.AddDays(1), bankId)));
            Assert.AreEqual(HttpStatusCode.Conflict, await RecordAsync(new("receipt", "receipt-1", null, 50, today, bankId + 1)));
            Assert.AreEqual(HttpStatusCode.NoContent, await RecordAsync(new("receipt", "receipt-1", null, 50, today, bankId)));
            Assert.AreEqual(HttpStatusCode.NoContent, await RecordAsync(new("receipt", "receipt-1", null, 50, today, bankId)));
            Assert.AreEqual(HttpStatusCode.Conflict, await RecordAsync(new("receipt", "receipt-2", null, 160, today, bankId)));
            await CheckFeePostingAsync(50m, ("receipt-1", 50m));

            await platform.ExecuteAsync("UPDATE community.district SET document=jsonb_set(document,'{shops}','[]') WHERE id=@district", new { district });
            await SaveFeeVoucherAsync(store, period, owner, "SalesReturn", -10, true);
            var billed = GetShop(await ReadAsync($"?month={month}"));
            Assert.IsNull(billed.Estimated);
            Assert.AreEqual(206.50m, billed.Receivable);
            Assert.AreEqual(50m, billed.Received);
            Assert.AreEqual(156.50m, billed.Outstanding);
            Assert.AreEqual(750m, billed.NetSales);
            Assert.IsTrue(billed.BillingBasisChanged);
            Assert.IsTrue(billed.BillVoucherId > 0);
            var ledger = (await client.GetFromJsonAsync<PlatformFeeAccountingReport>($"{url}/accounting?month={month}&shopId={shop}", ct))!;
            Assert.AreEqual(0, ledger.Totals.Discrepancies);
            Assert.AreEqual(billed.Receivable, ledger.Totals.Receivable);
            Assert.AreEqual(billed.Received, ledger.Totals.Received);
            Assert.AreEqual(billed.Outstanding, ledger.Totals.Outstanding);
            Assert.AreEqual(156.50m, ledger.Totals.LedgerBalance);
            Assert.AreEqual(2, ledger.Vouchers.Length);
            Assert.AreEqual(today, ledger.Vouchers.Single(v => v.Kind == "receipt").PostingDate);
            Assert.AreEqual(7.50m, ledger.Accounts.Single(a => a.Code == "6001-01").Credit);
            Assert.AreEqual(199m, ledger.Accounts.Single(a => a.Code == "6001-02").Credit);
            Assert.AreEqual(50m, ledger.Accounts.Single(a => a.Code == "1002").Debit);
            Assert.AreEqual(ledger.Accounts.Sum(a => a.Debit), ledger.Accounts.Sum(a => a.Credit));
            Assert.AreEqual(initial.Total.OpenedShops, (await ReadAsync()).Total.OpenedShops);

            // Preserve confirmed documents created before the platform ledger existed.
            var previous = period.AddMonths(-1);
            var legacyBill = new DateTimeOffset(previous.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8)).UtcDateTime;
            await platform.ExecuteAsync("""
                INSERT INTO billing.platform_shop_fee_month(month_start,shop_id,tool_billable,tool_reference,tool_recorded_by,
                    net_sales,transaction_fee,billed_tool_fee,bill_reference,billed_by,billed_at)
                VALUES(@previous,@shop,true,'legacy-tool',@admin,1000,10,199,'legacy-bill',@admin,@legacyBill);
                INSERT INTO billing.platform_shop_fee_receipt(month_start,shop_id,reference,amount,recorded_by,recorded_at)
                VALUES(@previous,@shop,'legacy-receipt',100,@admin,@legacyBill);
                """, new { previous, shop, admin, legacyBill });
            await PlatformDatabase.InitializeAsync(Configuration, ct);
            await PlatformDatabase.InitializeAsync(Configuration, ct);
            var lastMonth = previous.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            using var reusedBankRef = await client.PostAsJsonAsync($"{url}/{lastMonth}/{shop}",
                new PlatformFeeCommand("receipt", "receipt-1", null, 50, today, bankId), ct);
            Assert.AreEqual(HttpStatusCode.Conflict, reusedBankRef.StatusCode);
            var migrated = (await client.GetFromJsonAsync<PlatformFeeAccountingReport>($"{url}/accounting?month={lastMonth}&shopId={shop}", ct))!;
            Assert.AreEqual(1, migrated.Totals.LegacyReceipts);
            Assert.AreEqual(0, migrated.Totals.Discrepancies);
            Assert.AreEqual(209m, migrated.Totals.Receivable);
            Assert.AreEqual(100m, migrated.Totals.Received);
            Assert.AreEqual(109m, migrated.Totals.Outstanding);
            Assert.AreEqual(100m, migrated.Accounts.Single(a => a.Code == "1012-01").Debit);

            Assert.AreEqual(HttpStatusCode.NoContent, await RecordAsync(new("receipt", "receipt-2", null, 156.50m, today, bankId)));
            Assert.AreEqual(HttpStatusCode.NoContent, await RecordAsync(new("receipt", "receipt-2", null, 156.50m, today, bankId)));
            await CheckFeePostingAsync(206.50m, ("receipt-1", 50m), ("receipt-2", 156.50m));
            var settled = GetShop(await ReadAsync());
            Assert.AreEqual(206.50m, settled.Received);
            Assert.AreEqual(0m, settled.Outstanding);

            // A bill with receipts cannot be reversed; the owner-only setup stays closed to finance staff.
            using (var blockedReversal = await client.PostAsJsonAsync($"{url}/accounting/bills/{month}/{shop}/reverse",
                new PlatformFeeReversalRequest("销售净额更正"), ct))
                Assert.AreEqual(HttpStatusCode.Conflict, blockedReversal.StatusCode);
            var financeActor = await OwnerAsync();
            GovernanceIdentity(client, "procurement-finance", "fee-finance");
            client.DefaultRequestHeaders.Remove("X-Test-Person");
            client.DefaultRequestHeaders.Add("X-Test-Person", financeActor.ToString("D"));
            using (var financeReport = await client.GetAsync(url, ct))
                Assert.AreEqual(HttpStatusCode.OK, financeReport.StatusCode);
            using (var financeOpening = await client.GetAsync(url + "/accounting/opening", ct))
                Assert.AreEqual(HttpStatusCode.OK, financeOpening.StatusCode);
            using (var financeSetup = await client.PostAsJsonAsync(url + "/accounting/setup",
                new PlatformFeeAccountingSetup("代确认主体", "代登记账户"), ct))
                Assert.AreEqual(HttpStatusCode.Forbidden, financeSetup.StatusCode);
            GovernanceIdentity(client, "shop-platform-admin", "fee-admin");
            client.DefaultRequestHeaders.Remove("X-Test-Person");
            client.DefaultRequestHeaders.Add("X-Test-Person", admin.ToString("D"));

            const string setupProcurement = """
                WITH cluster AS (
                    INSERT INTO groupbuy.cluster(name,hub_type,captain,latitude,longitude)
                    VALUES('集采测试簇','captain','captain-test',40,120) RETURNING id
                ), campaign AS (
                    INSERT INTO groupbuy.campaign(cluster_id,category,supplier_id,status,open_at,cutoff_at,delivery_at,reference_price,fee_rate)
                    SELECT id,'粮油',1,4,now()-interval '3 day',now()-interval '2 day',now()-interval '1 day',30,0.02
                    FROM cluster RETURNING id
                ), commitment AS (
                    INSERT INTO groupbuy.commitment(campaign_id,shop_id,qty,unit_price)
                    SELECT id,@shop,100,25 FROM campaign RETURNING campaign_id,shop_id
                ), receipt AS (
                    INSERT INTO groupbuy.receipt(campaign_id,shop_id,qty,loss,confirmed_at)
                    SELECT campaign_id,shop_id,100,0,now() FROM commitment
                ), payment AS (
                    INSERT INTO groupbuy.payment(campaign_id,shop_id,reference,amount)
                    SELECT campaign_id,shop_id,'procurement-goods',2500 FROM commitment
                )
                SELECT id FROM campaign;
                """;
            await platform.ExecuteAsync("""
                INSERT INTO community.district(id,document)
                VALUES(@procurementDistrict,jsonb_build_object('name','集采小区','active',true,'shops',jsonb_build_array(@shop),
                    'captainId',@captain));
                """, new { procurementDistrict, shop, captain });
            var campaign = await platform.ExecuteScalarAsync<long>(setupProcurement, new { shop });
            var campaignActions = $"/api/group-buying/campaigns/{campaign}/actions";
            var chargeLedgerUrl = $"{url}/accounting?month={month}&shopId={shop}";
            async Task<PlatformFeeAccountingReport> ReadLedgerAsync() =>
                (await client.GetFromJsonAsync<PlatformFeeAccountingReport>(chargeLedgerUrl, ct))!;

            var beforeSettlement = await ReadLedgerAsync();
            Assert.AreEqual(0m, beforeSettlement.Totals.GroupBuyingReceivable);
            GovernanceIdentity(client, "procurement-finance", "procurement-finance-test");
            using (var result = await client.PostAsJsonAsync(campaignActions, new { action = "settle" }, ct))
                Assert.AreEqual(HttpStatusCode.OK, result.StatusCode, await result.Content.ReadAsStringAsync(ct));
            using (var result = await client.PostAsJsonAsync(campaignActions, new { action = "publish" }, ct))
                Assert.AreEqual(HttpStatusCode.OK, result.StatusCode, await result.Content.ReadAsStringAsync(ct));
            await platform.ExecuteAsync("UPDATE community.district SET document=jsonb_set(document,'{shops}','[]') WHERE id=@procurementDistrict",
                new { procurementDistrict });
            GovernanceIdentity(client, "shop-platform-admin", "fee-admin");
            var settledProcurement = await ReadLedgerAsync();
            Assert.AreEqual(50m, settledProcurement.Totals.GroupBuyingReceivable);
            Assert.AreEqual(0m, settledProcurement.Totals.GroupBuyingReceived);
            Assert.AreEqual(50m, settledProcurement.Totals.LedgerBalance);
            Assert.AreEqual(0, settledProcurement.Totals.Discrepancies);
            Assert.AreEqual(50m, settledProcurement.Accounts.Single(a => a.Code == "6001-03").Credit);
            Assert.AreEqual(1, settledProcurement.Vouchers.Count(v => v.CampaignId == campaign));
            var payGroupFee = $"{url}/accounting/group-buying/{campaign}/{shop}/receipt";
            using (var duplicate = await client.PostAsJsonAsync(payGroupFee, new PlatformFeeReceipt("receipt-1", 25, today, bankId), ct))
                Assert.AreEqual(HttpStatusCode.Conflict, duplicate.StatusCode);
            using (var receipt = await client.PostAsJsonAsync(payGroupFee, new PlatformFeeReceipt("group-fee-paid", 25, today, bankId), ct))
                Assert.AreEqual(HttpStatusCode.NoContent, receipt.StatusCode, await receipt.Content.ReadAsStringAsync(ct));
            var groupPartPaid = await ReadLedgerAsync();
            Assert.AreEqual(25m, groupPartPaid.Totals.GroupBuyingReceived);
            Assert.AreEqual(25m, groupPartPaid.Totals.GroupBuyingOutstanding);
            Assert.AreEqual(25m, groupPartPaid.Totals.LedgerBalance);
            Assert.AreEqual(settled.Received, GetShop(await ReadAsync()).Received);

            const string centersUrl = "/api/platform/responsibility-centers";
            var expenseUrl = centersUrl + "/expenses";
            var hqExpenseUrl = expenseUrl + "/headquarters";
            var districtBankUrl = $"{centersUrl}/{procurementDistrict:D}/bank-accounts";
            var headquartersExpense = new PlatformExpenseInput("hq", today, bankId, "hq-payment", "总部公共费用", 10m);
            var districtExpense = new PlatformExpenseInput(procurementDistrict.ToString("D"), today, bankId, "district-payment", "小区支出", 5m);

            async Task PostExpenseAsync(string path, PlatformExpenseInput expense, HttpStatusCode expected)
            {
                using var response = await client.PostAsJsonAsync(path, expense, ct);
                Assert.AreEqual(expected, response.StatusCode, await response.Content.ReadAsStringAsync(ct));
            }

            void ExpenseActor(string role, string subject, Guid actor)
            {
                GovernanceIdentity(client, role, subject);
                client.DefaultRequestHeaders.Remove("X-Test-Person");
                client.DefaultRequestHeaders.Add("X-Test-Person", actor.ToString("D"));
            }

            await PostExpenseAsync(expenseUrl, districtExpense, HttpStatusCode.Forbidden);
            await PostExpenseAsync(hqExpenseUrl, districtExpense, HttpStatusCode.Forbidden);
            await PostExpenseAsync(expenseUrl, headquartersExpense with { CenterKey = "unassigned" }, HttpStatusCode.Forbidden);
            await PostExpenseAsync(hqExpenseUrl, headquartersExpense, HttpStatusCode.NoContent);
            await PostExpenseAsync(hqExpenseUrl, headquartersExpense, HttpStatusCode.NoContent);
            await PostExpenseAsync(hqExpenseUrl, headquartersExpense with { Amount = 11m }, HttpStatusCode.Conflict);

            // A posted unassigned voucher from the previous workflow remains in the consolidated ledger.
            await platform.ExecuteAsync("""
                INSERT INTO platform_finance.operating_expense(headquarters,posting_date,bank_account_id,reference,description,amount,actor)
                VALUES(false,@today,@bankId,'legacy-unassigned','历史未归属',2,@admin);
                """, new { today, bankId, admin });

            ExpenseActor("customer", "captain-test", captain);
            using (var wrongBank = await client.PostAsJsonAsync($"{centersUrl}/{district:D}/bank-accounts",
                new PlatformDistrictBankInput("跨区账户"), ct))
                Assert.AreEqual(HttpStatusCode.Forbidden, wrongBank.StatusCode);
            using (var bank = await client.PostAsJsonAsync(districtBankUrl, new PlatformDistrictBankInput("本区银行（尾号 3020）"), ct))
                Assert.AreEqual(HttpStatusCode.NoContent, bank.StatusCode, await bank.Content.ReadAsStringAsync(ct));

            var localReport = (await client.GetFromJsonAsync<PlatformResponsibilityReport>($"{centersUrl}?month={month}", ct))!;
            var ownBankId = localReport.DistrictExpenseScopes.Single().BankAccounts.Single().Id;
            districtExpense = districtExpense with { BankAccountId = ownBankId };
            await PostExpenseAsync(expenseUrl, districtExpense with { CenterKey = district.ToString("D") }, HttpStatusCode.Forbidden);
            await PostExpenseAsync(expenseUrl, districtExpense with { BankAccountId = bankId }, HttpStatusCode.Conflict);
            await PostExpenseAsync(hqExpenseUrl, headquartersExpense, HttpStatusCode.Forbidden);
            await PostExpenseAsync(expenseUrl, districtExpense, HttpStatusCode.NoContent);
            await PostExpenseAsync(expenseUrl, districtExpense, HttpStatusCode.NoContent);
            await PostExpenseAsync(expenseUrl, districtExpense with { Description = "修改原流水" }, HttpStatusCode.Conflict);
            using (var response = await client.GetAsync(hqExpenseUrl, ct))
                Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);

            var captainCenters = (await client.GetFromJsonAsync<PlatformResponsibilityReport>($"{centersUrl}?month={month}", ct))!;
            Assert.AreEqual(procurementDistrict.ToString("D"), captainCenters.Centers.Single().Key);
            Assert.IsNull(captainCenters.Control);
            Assert.AreEqual(0, captainCenters.BankAccounts.Length);
            Assert.AreEqual("district-payment", captainCenters.RecentExpenses.Single().Reference);
            Assert.AreEqual(5m, captainCenters.Centers.Single().Expense);

            ExpenseActor("shop-platform-admin", "fee-admin", admin);
            await PostExpenseAsync(hqExpenseUrl, headquartersExpense with { BankAccountId = ownBankId }, HttpStatusCode.Conflict);
            using (var receipt = await client.PostAsJsonAsync(payGroupFee, new PlatformFeeReceipt("invalid-district-bank", 1, today, ownBankId), ct))
                Assert.AreEqual(HttpStatusCode.Conflict, receipt.StatusCode);
            var hqBook = (await client.GetFromJsonAsync<PlatformExpenseBook>($"{hqExpenseUrl}?month={month}", ct))!;
            Assert.AreEqual(10m, hqBook.Total);
            Assert.AreEqual("hq-payment", hqBook.RecentExpenses.Single().Reference);
            var updatedHeader = (await client.GetFromJsonAsync<PlatformFeeAccountingHeader>(url + "/accounting/header", ct))!;
            Assert.AreEqual(bankId, updatedHeader.BankAccounts.Single().Id);

            var centers = (await client.GetFromJsonAsync<PlatformResponsibilityReport>($"{centersUrl}?month={month}", ct))!;
            Assert.IsTrue(centers.Balanced);
            Assert.AreEqual(256.50m, centers.Control!.Receivable);
            Assert.AreEqual(231.50m, centers.Control.Received);
            Assert.AreEqual(25m, centers.Control.Outstanding);
            Assert.AreEqual(17m, centers.Control.Expense);
            Assert.AreEqual(17m, centers.Control.BankOut);
            Assert.AreEqual(centers.Control.Debit, centers.Control.Credit);
            Assert.AreEqual(3, centers.RecentExpenses.Length);
            Assert.AreEqual(0, centers.DistrictExpenseScopes.Length);
            Assert.AreEqual(206.50m, centers.Centers.Single(r => r.Key == district.ToString()).Receivable);
            var groupCenter = centers.Centers.Single(r => r.Key == procurementDistrict.ToString());
            Assert.AreEqual(50m, groupCenter.GroupBuyingIncome);
            Assert.AreEqual(25m, groupCenter.Received);
            Assert.AreEqual(5m, groupCenter.Expense);
            Assert.AreEqual(10m, centers.Centers.Single(r => r.Key == "hq").Expense);
            Assert.AreEqual(2m, centers.Centers.Single(r => r.Key == "unassigned").Expense);

            ExpenseActor("customer", "captain-test", captain);
            await platform.ExecuteAsync("UPDATE community.district SET document=document-'captainId' WHERE id=@procurementDistrict",
                new { procurementDistrict });
            using (var response = await client.GetAsync(centersUrl, ct))
                Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
            await PostExpenseAsync(expenseUrl, districtExpense, HttpStatusCode.Forbidden);
            using (var bank = await client.PostAsJsonAsync(districtBankUrl, new PlatformDistrictBankInput("任命解除后"), ct))
                Assert.AreEqual(HttpStatusCode.Forbidden, bank.StatusCode);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var master = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "postgres" }.ConnectionString);
            await master.ExecuteAsync($"""DROP DATABASE IF EXISTS "{database}" WITH (FORCE)""");
            // The isolated platform database is dropped in ClassCleanup. Posted center references remain auditable.
        }
    }

    [TestMethod]
    public async Task BillReversalAndLegacyAllocationStayBalancedAndReopenBilling()
    {
        var ct = CancellationToken.None;
        var local = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        var period = new DateOnly(local.Year, local.Month, 1);
        var today = DateOnly.FromDateTime(local.Date);
        var admin = await OwnerAsync();
        var owner = await OwnerAsync();
        var application = await Repository.SubmitApplicationAsync($"correction-{Guid.NewGuid():N}", Submit(), ct);
        var approval = await Repository.ReviewApplicationAsync(application.Id, admin, new(Shop(owner), "通过"), true, ct);
        var shop = approval.ShopId!.Value;
        await PlatformDatabase.InitializeAsync(Configuration, ct);
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("""
            INSERT INTO billing.platform_shop_fee_month(month_start,shop_id,tool_billable,tool_reference,tool_recorded_by)
            VALUES(@period,@shop,true,'tool-agreement',@admin);
            INSERT INTO platform_finance.bank_account(label,registered_by)
            SELECT '红冲测试总部账户',@admin WHERE NOT EXISTS(SELECT 1 FROM platform_finance.bank_account WHERE label='红冲测试总部账户');
            """, new { period, shop, admin });
        var bank = await db.ExecuteScalarAsync<long>(
            "SELECT id FROM platform_finance.bank_account WHERE label='红冲测试总部账户'");
        var bill = await db.ExecuteScalarAsync<long>("""
            INSERT INTO platform_finance.fee_voucher(month_start,shop_id,kind,reference,posting_date,transaction_fee,tool_fee,actor)
            VALUES(@period,@shop,'bill','PF-correction',@today,10,199,@admin) RETURNING id
            """, new { period, shop, today, admin });
        Assert.AreEqual(209m, await db.ExecuteScalarAsync<decimal>(
            "SELECT Receivable FROM platform_finance.fee_balance WHERE month_start=@period AND shop_id=@shop", new { period, shop }));

        // The red reversal nets the bill to zero without changing the original voucher.
        await db.ExecuteAsync("""
            INSERT INTO platform_finance.bill_reversal(voucher_id,month_start,shop_id,transaction_fee,tool_fee,reason,actor)
            VALUES(@bill,@period,@shop,10,199,'销售净额更正',@admin)
            """, new { bill, period, shop, admin });
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>(
            "SELECT Receivable FROM platform_finance.fee_balance WHERE month_start=@period AND shop_id=@shop", new { period, shop }));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("""
            SELECT COALESCE(sum(Debit-Credit),0) FROM platform_finance.fee_entry
            WHERE month_start=@period AND shop_id=@shop AND account_code='1122'
            """, new { period, shop }));
        var reopened = await db.ExecuteAsync("""
            UPDATE billing.platform_shop_fee_month
            SET billed_at=NULL,bill_reference=NULL,billed_by=NULL,net_sales=NULL,transaction_fee=NULL,billed_tool_fee=NULL
            WHERE month_start=@period AND shop_id=@shop
            """, new { period, shop });
        Assert.AreEqual(1, reopened);

        // Billing again is a new round; the reversed round remains in the ledger history.
        await db.ExecuteAsync("""
            INSERT INTO platform_finance.fee_voucher(month_start,shop_id,kind,reference,posting_date,transaction_fee,tool_fee,actor,billing_round)
            VALUES(@period,@shop,'bill','PF-correction-R2',@today,12,199,@admin,2)
            """, new { period, shop, today, admin });
        Assert.AreEqual(211m, await db.ExecuteScalarAsync<decimal>(
            "SELECT Receivable FROM platform_finance.fee_balance WHERE month_start=@period AND shop_id=@shop", new { period, shop }));

        // A legacy receipt enters 1012-01 until the owner allocates it to a real bank account.
        await db.ExecuteAsync("""
            INSERT INTO billing.platform_shop_fee_receipt(month_start,shop_id,reference,amount,recorded_by)
            VALUES(@period,@shop,'legacy-correction',50,@admin)
            """, new { period, shop, admin });
        var legacy = await db.ExecuteScalarAsync<long>("""
            INSERT INTO platform_finance.fee_voucher(month_start,shop_id,kind,reference,posting_date,cash_amount,legacy,actor)
            VALUES(@period,@shop,'receipt','legacy-correction',@today,50,true,@admin) RETURNING id
            """, new { period, shop, today, admin });
        Assert.AreEqual("1012-01", await db.ExecuteScalarAsync<string>(
            "SELECT account_code FROM platform_finance.fee_entry WHERE VoucherId=@legacy AND debit>0", new { legacy }));
        await db.ExecuteAsync("""
            INSERT INTO platform_finance.legacy_receipt_allocation(voucher_id,bank_account_id,value_date,reason,actor)
            VALUES(@legacy,@bank,@today,'银行流水核对归集',@admin)
            """, new { legacy, bank, today, admin });
        Assert.AreEqual("1002", await db.ExecuteScalarAsync<string>(
            "SELECT account_code FROM platform_finance.fee_entry WHERE VoucherId=@legacy AND debit>0", new { legacy }));
        Assert.AreEqual(bank, await db.ExecuteScalarAsync<long>(
            "SELECT bank_account_id FROM platform_finance.fee_entry WHERE VoucherId=@legacy AND debit>0", new { legacy }));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>(
            "SELECT count(*)::integer FROM platform_finance.fee_entry WHERE VoucherId=@legacy AND account_code='1012-01'", new { legacy }));
    }

    private static async Task SaveFeeVoucherAsync(NpgsqlConnection db, DateOnly date, Guid actor, string source, decimal amount, bool posted)
    {
        await using var tx = await db.BeginTransactionAsync();
        await db.ExecuteAsync("""
            INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(@year,@month) ON CONFLICT (Year,Month) DO NOTHING;
            """, new { year = date.Year, month = date.Month }, tx);
        var id = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.Voucher(VoucherKey,VoucherDate,PeriodId,SourceType,SourceId,TotalDebit,TotalCredit,CreatedBy,RequestHash)
            SELECT gen_random_uuid(),@date,Id,@source,gen_random_uuid(),abs(@amount),abs(@amount),@actor,repeat('0',64)
            FROM dbo.AccountingPeriod WHERE Year=@year AND Month=@month RETURNING Id
            """, new { date, year = date.Year, month = date.Month, source, amount, actor }, tx);
        await db.ExecuteAsync("""
            INSERT INTO dbo.VoucherEntry(VoucherId,LineNo,AccountId,Debit,Credit)
            SELECT @id,1,Id,greatest(0,-@amount),greatest(0,@amount) FROM dbo.Account WHERE AccountCode='6001'
            UNION ALL
            SELECT @id,2,Id,greatest(0,@amount),greatest(0,-@amount) FROM dbo.Account WHERE AccountCode='1001';
            """, new { id, amount }, tx);
        if (posted)
            await db.ExecuteAsync("""
                UPDATE dbo.Voucher SET Status=1,VoucherNumber='fee-'||Id,PostedOnUtc=now(),PostedBy=@actor WHERE Id=@id
                """, new { id, actor }, tx);
        await tx.CommitAsync();
    }

    private sealed class RegistrationCountHandler(Guid person, DateOnly before) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.AreEqual(FormattableString.Invariant($"/api/identity/admin/customers/registration-count?before={before:yyyy-MM-dd}"),
                request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { total = 3, people = new[] { person } }) });
        }
    }

    private sealed class ProcurementFinanceRecipientsHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<string>()) });
    }
}
