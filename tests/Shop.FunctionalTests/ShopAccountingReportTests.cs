using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    private const string ReportsPath = "/api/shop/accounting";

    [TestMethod]
    public Task AccountingReportsReconcileLedgerStatementsAndFunds() => WithApiAsync(async (db, client, _) =>
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var month = today.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var query = $"?period={month}";
        var cash = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Account WHERE AccountCode='1001'");
        var inventory = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Account WHERE AccountCode='1405'");
        var equity = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Account WHERE AccountCode='3101'");
        var opening = new ShopAccountingOpeningUpdate(today.Year,today.Month,0,
            [new(cash,100,0,null,null), new(inventory,40,0,"product:1|warehouse:1",null), new(equity,0,140,null,null)]);
        var initialized = await ReadAsync<ShopAccountingOpeningBalances>(client,HttpMethod.Post,ReportsPath+"/opening-balances",opening);
        await Post("sales", [new("1122",80,0,AuxiliaryKey:"order:synthetic"),new("6001",0,80)]);
        await Post("cost", [new("6401",30,0),new("1405",0,30)]);
        await Post("expense", [new("6601",10,0),new("220202",0,10)]);
        var wallet = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        await ReadAsync<ShopFundTransaction>(client,HttpMethod.Post,Funds+"/receipts",new ShopFundPost(Guid.NewGuid(),wallet,100,"Opening"));
        await ReadAsync<ShopFundTransaction>(client,HttpMethod.Post,Funds+"/receipts",new ShopFundPost(Guid.NewGuid(),wallet,60));
        await ReadAsync<ShopFundTransaction>(client,HttpMethod.Post,Funds+"/payments",new ShopFundPost(Guid.NewGuid(),wallet,10));

        var trial = await ReadAsync<ShopTrialBalance>(client,HttpMethod.Get,ReportsPath+"/trial-balance"+query+"&pageSize=2",actor:Viewer);
        Assert.IsTrue(trial.IsBalanced);
        Assert.AreEqual(140m,trial.OpeningDebit);
        Assert.AreEqual(trial.OpeningDebit,trial.OpeningCredit);
        Assert.AreEqual(190m,trial.Debit);
        Assert.AreEqual(trial.Debit,trial.Credit);
        Assert.AreEqual(trial.ClosingDebit,trial.ClosingCredit);
        Assert.HasCount(2,trial.Items);
        var balances = await ReadAsync<ShopTrialBalance>(client,HttpMethod.Get,ReportsPath+$"/account-balances?period={initialized.Period!.Id}");
        Assert.AreEqual(trial.ClosingDebit,balances.ClosingDebit);

        var income = await ReadAsync<ShopIncomeStatement>(client,HttpMethod.Get,ReportsPath+"/income-statement"+query,actor:Viewer);
        Assert.AreEqual(80m,income.Revenue);
        Assert.AreEqual(30m,income.Cost);
        Assert.AreEqual(10m,income.Expenses);
        Assert.AreEqual(40m,income.NetIncome);
        var balance = await ReadAsync<ShopBalanceSheet>(client,HttpMethod.Get,ReportsPath+"/balance-sheet"+query,actor:Viewer);
        Assert.IsTrue(balance.IsBalanced);
        Assert.AreEqual(180m,balance.Assets);
        Assert.AreEqual(0m,balance.Liabilities);
        Assert.AreEqual(income.NetIncome,balance.AccumulatedProfit);
        Assert.AreEqual(balance.Assets,balance.Equity);
        var cashFlow = await ReadAsync<ShopCashFlowStatement>(client,HttpMethod.Get,ReportsPath+"/cash-flow"+query,actor:Viewer);
        Assert.AreEqual(100m,cashFlow.Opening);
        Assert.AreEqual(60m,cashFlow.Inflows);
        Assert.AreEqual(10m,cashFlow.Outflows);
        Assert.AreEqual(50m,cashFlow.OperatingNet);
        Assert.AreEqual(150m,cashFlow.Closing);
        var funds = await ReadAsync<ShopFundBalance[]>(client,HttpMethod.Get,Funds+"/balances");
        Assert.AreEqual(funds.Sum(row => row.Closing),cashFlow.Closing);

        var ledger = await ReadAsync<ShopLedgerPage>(client,HttpMethod.Get,ReportsPath+$"/ledger?accountId={cash}&pageSize=1&pageIndex=1",actor:Viewer);
        Assert.AreEqual(2L,ledger.Total);
        Assert.AreEqual(100m,ledger.Opening);
        Assert.AreEqual(150m,ledger.Closing);
        Assert.AreEqual(150m,ledger.Items.Single().Balance);
        var voucher = await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Get,ReportsPath+$"/vouchers/{ledger.Items.Single().VoucherKey}",actor:Viewer);
        Assert.AreEqual(ledger.Items.Single().VoucherNumber,voucher.Header.VoucherNumber);
        var auxiliary = await ReadAsync<ShopLedgerPage>(client,HttpMethod.Get,ReportsPath+"/ledger?auxiliary=order%3Asynthetic",actor:Viewer);
        Assert.AreEqual(80m,auxiliary.Closing);
        await ErrorAsync(client,HttpMethod.Get,ReportsPath+"/trial-balance?period=invalid",400,"validation_error");
        var prior = today.AddMonths(-1);
        var earlier = new ShopVoucherDraft(Guid.NewGuid(),prior,[new("1122",5,0),new("6001",0,5)]);
        await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Post,ReportsPath+"/vouchers",earlier);
        await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Post,ReportsPath+$"/vouchers/{earlier.VoucherKey}/post",key:"report-earlier");
        await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Post,ReportsPath+$"/vouchers/{earlier.VoucherKey}/reverse",
            new ShopVoucherReversal("Report fixture"),"report-reverse");
        var priorIncome = await ReadAsync<ShopIncomeStatement>(client,HttpMethod.Get,ReportsPath+$"/income-statement?period={prior:yyyy-MM}");
        var currentIncome = await ReadAsync<ShopIncomeStatement>(client,HttpMethod.Get,ReportsPath+"/income-statement"+query);
        Assert.AreEqual(5m,priorIncome.Revenue);
        Assert.AreEqual(75m,currentIncome.Revenue);
        var mappings = await ReadAsync<ShopAccountMapping[]>(client,HttpMethod.Get,ReportsPath+"/mappings");
        await Map("ManualReceipt",credit:"3101");
        await Map("ManualPayment",debit:"1601");
        await ReadAsync<ShopFundTransaction>(client,HttpMethod.Post,Funds+"/receipts",new ShopFundPost(Guid.NewGuid(),wallet,15));
        await ReadAsync<ShopFundTransaction>(client,HttpMethod.Post,Funds+"/payments",new ShopFundPost(Guid.NewGuid(),wallet,12));
        var classified = await ReadAsync<ShopCashFlowStatement>(client,HttpMethod.Get,ReportsPath+"/cash-flow"+query);
        Assert.AreEqual(-12m,classified.InvestingNet);
        Assert.AreEqual(15m,classified.FinancingNet);
        Assert.AreEqual(50m,classified.OperatingNet);
        Assert.AreEqual(153m,classified.Closing);
        async Task Map(string source, string? debit = null, string? credit = null)
        {
            var priorMapping = mappings.Single(row => row.BusinessEvent==source);
            await ReadAsync<ShopAccountMapping>(client,HttpMethod.Put,ReportsPath+"/mappings",
                new ShopAccountMappingUpdate(today.Year,today.Month,source,debit??priorMapping.DebitAccountCode,
                    credit??priorMapping.CreditAccountCode,priorMapping.TaxAccountCode,priorMapping.Auxiliary,true,priorMapping.Revision));
        }

        async Task Post(string key, ShopVoucherLineInput[] lines)
        {
            var draft = new ShopVoucherDraft(Guid.NewGuid(),today,lines);
            await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Post,ReportsPath+"/vouchers",draft);
            await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Post,ReportsPath+$"/vouchers/{draft.VoucherKey}/post",key:key);
        }
    });

    [TestMethod]
    public Task AccountingMonthCloseChecksEachBlockerAndProtectsWrites() => WithApiAsync(async (db, client, seed) =>
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var cash = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Account WHERE AccountCode='1001'");
        var equity = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Account WHERE AccountCode='3101'");
        var opening = new ShopAccountingOpeningUpdate(today.Year,today.Month,0,[new(cash,10,0,null,null),new(equity,0,10,null,null)]);
        var initialized = await ReadAsync<ShopAccountingOpeningBalances>(client,HttpMethod.Post,ReportsPath+"/opening-balances",opening);
        var period = initialized.Period!;
        var path = ReportsPath+$"/periods/{today.Year}/{today.Month}";
        var accountant = Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@accountant,'Accountant')",new { accountant });
        await ErrorAsync(client,HttpMethod.Post,path+"/close",403,"forbidden",actor:accountant);
        await ErrorAsync(client,HttpMethod.Post,path+"/close",403,"forbidden",actor:Viewer);

        var draft = new ShopVoucherDraft(Guid.NewGuid(),today,[new("1001",1,0),new("3101",0,1)]);
        var saved = await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Post,ReportsPath+"/vouchers",draft);
        await Blocked("unposted_vouchers");
        await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Post,ReportsPath+$"/vouchers/{draft.VoucherKey}/post",key:"close-test-post");

        // Simulate an imported corrupt line for the read-side integrity check.
        await db.ExecuteAsync("""
            ALTER TABLE dbo.VoucherEntry DISABLE TRIGGER USER;
            UPDATE dbo.VoucherEntry SET Debit=2 WHERE VoucherId=@id AND LineNo=1
            """,new { id=saved.Header.Id });
        var corrupt = await Preview();
        Assert.IsFalse(corrupt.Checks.Single(check => check.Code=="unbalanced_vouchers").Passed);
        Assert.IsFalse(corrupt.Checks.Single(check => check.Code=="trial_balance").Passed);
        await ErrorAsync(client,HttpMethod.Post,path+"/close",409,"period_close_blocked");
        await db.ExecuteAsync("""
            UPDATE dbo.VoucherEntry SET Debit=1 WHERE VoucherId=@id AND LineNo=1;
            ALTER TABLE dbo.VoucherEntry ENABLE TRIGGER USER
            """,new { id=saved.Header.Id });

        await db.ExecuteAsync("UPDATE dbo.OpeningBalance SET Debit=11 WHERE PeriodId=@Id AND AccountId=@cash",new { period.Id,cash });
        var unbalancedOpening = await Blocked("trial_balance");
        Assert.IsTrue(unbalancedOpening.Checks.Single(check => check.Code=="unbalanced_vouchers").Passed);
        await db.ExecuteAsync("UPDATE dbo.OpeningBalance SET Debit=10 WHERE PeriodId=@Id AND AccountId=@cash",new { period.Id,cash });
        var previous = today.AddMonths(-1);
        await db.ExecuteAsync("INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(@Year,@Month)",new { previous.Year,previous.Month });
        await Blocked("prior_period_open");
        await db.ExecuteAsync("DELETE FROM dbo.AccountingPeriod WHERE Year=@Year AND Month=@Month",new { previous.Year,previous.Month });

        var product = seed.Lines[0].ProductId;
        await db.ExecuteAsync("""
            ALTER TABLE dbo.InventoryBalance DROP CONSTRAINT CK_InventoryBalance_NonNegative;
            INSERT INTO dbo.InventoryBalance(ProductId,WarehouseId,QuantityOnHand) VALUES(@product,@WarehouseId,-1)
            """,new { product,seed.WarehouseId });
        await Blocked("negative_inventory");
        await db.ExecuteAsync("DELETE FROM dbo.InventoryBalance WHERE ProductId=@product",new { product });

        var payable = await SeedPayable();
        var payables = await Blocked("payable_open_items");
        Assert.AreEqual(5m,payables.PayableAging.Total);
        await db.ExecuteAsync("DELETE FROM dbo.AccountsPayable WHERE PayableKey=@payable",new { payable });
        var sales = await SeedRefundOrderAsync(db);
        await db.ExecuteAsync("""
            INSERT INTO dbo.AccountsReceivable(SourceType,SourceId,ShopOrderId,Amount,SettledAmount,DueDate,Status)
            VALUES('SalesOrder',@Key,@Id,7,0,(CURRENT_TIMESTAMP AT TIME ZONE 'UTC')::date,0)
            """,sales);
        var receivables = await Blocked("receivable_open_items");
        Assert.AreEqual(7m,receivables.ReceivableAging.Total);
        await db.ExecuteAsync("DELETE FROM dbo.AccountsReceivable WHERE ShopOrderId=@Id",sales);

        var fundAccount = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        var payment = await ReadAsync<ShopFundTransaction>(client,HttpMethod.Post,Funds+"/payments",new ShopFundPost(Guid.NewGuid(),fundAccount,5));
        Assert.IsTrue((await Preview()).CanClose);
        // A close started after precheck must wait for a writer and see the writer's committed draft.
        var pendingKey = Guid.NewGuid();
        await using (var writer = await db.BeginTransactionAsync(Ct))
        {
            await db.ExecuteAsync("SELECT Id FROM dbo.ShopInstance WHERE Id=1 FOR SHARE",transaction:writer);
            var closing = SendAsync(client,HttpMethod.Post,path+"/close",null,null,Owner);
            var waiting = false;
            for (var attempt=0; attempt<40 && !waiting; attempt++)
            {
                await db.ExecuteAsync("SELECT pg_stat_clear_snapshot()",transaction:writer);
                waiting = await db.ExecuteScalarAsync<bool>("""
                    SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE datname=current_database()
                        AND wait_event_type='Lock' AND query LIKE 'SELECT Id FROM dbo.ShopInstance%FOR UPDATE')
                    """,transaction:writer);
                if (!waiting)
                    await Task.Delay(50,Ct);
            }
            await db.ExecuteAsync("""
                INSERT INTO dbo.Voucher(VoucherKey,VoucherDate,PeriodId,SourceType,SourceId,TotalDebit,TotalCredit,CreatedBy,RequestHash)
                VALUES(@pendingKey,(CURRENT_TIMESTAMP AT TIME ZONE 'UTC')::date,@Id,'Manual',@pendingKey,0,0,@Owner,repeat('0',64))
                """,new { pendingKey,period.Id,Owner },writer);
            await writer.CommitAsync(Ct);
            using var rejected = await closing;
            Assert.IsTrue(waiting);
            Assert.AreEqual(System.Net.HttpStatusCode.Conflict,rejected.StatusCode);
        }
        await db.ExecuteAsync("DELETE FROM dbo.Voucher WHERE VoucherKey=@pendingKey",new { pendingKey });
        Assert.IsTrue((await Preview()).CanClose);
        var closed = await ReadAsync<ShopAccountingPeriod>(client,HttpMethod.Post,path+"/close");
        Assert.AreEqual(1,closed.Status);
        Assert.AreEqual<Guid?>(Owner,closed.ClosedBy);
        Assert.IsNotNull(closed.ClosedOnUtc);
        await ErrorAsync(client,HttpMethod.Post,path+"/close",409,"period_closed");
        await ErrorAsync(client,HttpMethod.Post,ReportsPath+"/vouchers",409,"period_closed",draft with { VoucherKey=Guid.NewGuid() });
        await ErrorAsync(client,HttpMethod.Post,ReportsPath+"/opening-balances",409,"period_closed",opening with { Revision=period.OpeningRevision });
        await ErrorAsync(client,HttpMethod.Post,Funds+"/receipts",409,"period_closed",new ShopFundPost(Guid.NewGuid(),fundAccount,1,"Opening"));
        var extra = await SeedPayable();
        await ErrorAsync(client,HttpMethod.Post,ReportsPath+"/open-items/payable/allocations",409,"period_closed",
            new ShopOpenItemAllocationRequest(payment.Id,null,[new(extra,1)]),"closed-allocation");
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PaymentAllocation"));
        await ErrorAsync(client,HttpMethod.Post,path+"/reopen",403,"forbidden",new ShopPeriodReopenRequest("Fixture"),actor:accountant);
        var reopened = await ReadAsync<ShopAccountingPeriod>(client,HttpMethod.Post,path+"/reopen",new ShopPeriodReopenRequest("Fixture"));
        Assert.AreEqual(0,reopened.Status);
        Assert.IsNull(reopened.ClosedBy);
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='AccountingPeriod' AND EntityId=@PeriodKey
                AND Action IN ('Close','Reopen') AND OperatorId=@Owner
            """,new { period.PeriodKey,Owner }));
        Assert.AreEqual(0,(await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Post,ReportsPath+"/vouchers",
            draft with { VoucherKey=Guid.NewGuid() })).Header.Status);

        // A reversal can post its voucher in the current period, but must never backdate the cash row into a closed month.
        var previousDate = new DateTimeOffset(previous.Year,previous.Month,1,0,0,0,TimeSpan.Zero);
        var oldReceipt = await ReadAsync<ShopFundTransaction>(client,HttpMethod.Post,Funds+"/receipts",
            new ShopFundPost(Guid.NewGuid(),fundAccount,2,OccurredOnUtc:previousDate));
        await ReadAsync<ShopAccountingPeriod>(client,HttpMethod.Post,
            ReportsPath+$"/periods/{previous.Year}/{previous.Month}/close");
        await ErrorAsync(client,HttpMethod.Post,Funds+$"/transactions/{oldReceipt.Id}/reverse",409,"period_closed",
            new ShopFundReverse(Guid.NewGuid(),previousDate.AddHours(1)),"backdated-reversal");
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction WHERE ReversesTransactionId=@Id",oldReceipt));

        Task<ShopPeriodCloseStatus> Preview() => ReadAsync<ShopPeriodCloseStatus>(client,HttpMethod.Get,path+"/close-check",actor:accountant);
        async Task<ShopPeriodCloseStatus> Blocked(string code)
        {
            var check = await Preview();
            Assert.IsFalse(check.CanClose);
            Assert.IsFalse(check.Checks.Single(row => row.Code==code).Passed);
            await ErrorAsync(client,HttpMethod.Post,path+"/close",409,"period_close_blocked");
            return check;
        }
        Task<Guid> SeedPayable() => db.ExecuteScalarAsync<Guid>("""
            INSERT INTO dbo.AccountsPayable(SourceType,SourceId,SupplierId,Amount,DueDate)
            VALUES('GoodsReceipt',gen_random_uuid(),@SupplierId,5,(CURRENT_TIMESTAMP AT TIME ZONE 'UTC')::date)
            RETURNING PayableKey
            """,new { seed.SupplierId });
    });
}
