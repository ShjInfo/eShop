using System.Data;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public static partial class ShopOpeningStockService
{
    // No writes, audit inserts, draft saves, row locks or activation. All facts share one snapshot.
    public static async Task<ShopOpeningScan> ScanAsync(NpgsqlConnection db,DateOnly? requestedDate,CancellationToken ct)
    {
        await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        await db.ExecuteAsync(new CommandDefinition("SET TRANSACTION READ ONLY",transaction:tx,cancellationToken:ct));
        var state=await db.QuerySingleOrDefaultAsync<ScanState>(new CommandDefinition(
            "SELECT IsActive,InventoryEnabled,WriteMode FROM dbo.ShopInstance WHERE Id=1",transaction:tx,cancellationToken:ct));
        if(state is null||!state.IsActive)throw Conflict("本店不可用，无法扫描。","shop_disabled");
        var saved=await ReadDraftAsync(db,tx,ct);
        var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var date=requestedDate??saved?.OpeningDate??new DateOnly(today.Year,today.Month,1);
        if(date<new DateOnly(2000,1,1)||date>today)throw Invalid("请选择有效的期初日期。");
        var boundary=DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue).AddHours(-8),DateTimeKind.Utc);
        var args=new {date,boundary,year=date.Year,month=date.Month};
        var issues=new List<ShopOpeningScanIssue>();
        void Add(string code,string severity,string title,string description,int step,string action="Step")
            =>issues.Add(new(code,severity,title,description,step,action));
        if(state.InventoryEnabled)Add("ALREADY_ENABLED","Blocker","本店已完成期初","请查看期初记录，经营调整须另走审核流程。",6,"Management");
        if(state.WriteMode==2)Add("READ_ONLY","Blocker","本店处于维护只读状态","扫描可继续查看，不能在此解除维护或提交账务。",0,"Management");
        if(date.Day!=1)Add("DATE","Blocker","建账日期需要核对","含财务期初时应使用建账月份的1日；请先核对日期，再重新扫描。",0);
        var funds=(await db.QueryAsync<ShopOpeningFundBridge>(new CommandDefinition("""
            SELECT a.Id AccountId,a.Name,a.IsActive Active,
                COALESCE(sum(CASE WHEN t.OccurredOnUtc<@boundary THEN CASE t.Direction WHEN 1 THEN t.Amount ELSE -t.Amount END ELSE 0 END),0) RecordedBefore,
                COALESCE(sum(t.Amount) FILTER(WHERE t.OccurredOnUtc>=@boundary AND t.Direction=1),0) IncomeAfter,
                COALESCE(sum(t.Amount) FILTER(WHERE t.OccurredOnUtc>=@boundary AND t.Direction=2),0) ExpenseAfter,
                COALESCE(sum(CASE t.Direction WHEN 1 THEN t.Amount ELSE -t.Amount END),0) CurrentBalance,
                count(t.Id) FILTER(WHERE t.OccurredOnUtc<@boundary)::int BeforeCount,
                count(t.Id) FILTER(WHERE t.OccurredOnUtc>=@boundary)::int AfterCount
            FROM dbo.FundAccount a LEFT JOIN dbo.FundTransaction t ON t.FundAccountId=a.Id
            GROUP BY a.Id,a.Name,a.IsActive ORDER BY a.Id
            """,args,tx,cancellationToken:ct))).ToArray();
        var voucherCounts=await db.QuerySingleAsync<ScanVoucherCount>(new CommandDefinition("""
            SELECT count(*) FILTER(WHERE VoucherDate<@date)::int Before,
                count(*) FILTER(WHERE VoucherDate>=@date)::int After FROM dbo.Voucher WHERE Status IN(1,2)
            """,args,tx,cancellationToken:ct));
        var vouchers=(await db.QueryAsync<ShopOpeningVoucherFinding>(new CommandDefinition("""
            WITH recent AS (SELECT * FROM dbo.Voucher WHERE Status IN(1,2) ORDER BY VoucherDate DESC,Id DESC LIMIT 10)
            SELECT v.VoucherKey,v.VoucherDate Date,COALESCE(v.VoucherNumber,'未编号') Number,COALESCE(NULLIF(v.Memo,''),ft.Remark,'') Memo,
                a.AccountCode,a.Name AccountName,e.Debit,e.Credit,
                (v.SourceType='ManualReceipt' AND (COALESCE(v.Memo,'')||' '||COALESCE(ft.Remark,'')) ~ '(本金|投入|投资)' AND EXISTS(
                    SELECT 1 FROM dbo.VoucherEntry ve JOIN dbo.Account ac ON ac.Id=ve.AccountId
                    WHERE ve.VoucherId=v.Id AND ac.AccountCode='1122' AND ve.Credit>0)) NeedsNatureCheck
            FROM recent v LEFT JOIN dbo.FundTransaction ft ON ft.TransactionKey=v.SourceId
            JOIN dbo.VoucherEntry e ON e.VoucherId=v.Id JOIN dbo.Account a ON a.Id=e.AccountId
            ORDER BY v.VoucherDate DESC,v.Id DESC,e.LineNo
            """,transaction:tx,cancellationToken:ct))).ToArray();
        // Full-table count drives issues; the recent voucher display is deliberately limited.
        var suspicious=await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT count(*)::int FROM dbo.Voucher v LEFT JOIN dbo.FundTransaction ft ON ft.TransactionKey=v.SourceId
            WHERE v.Status=1 AND v.SourceType='ManualReceipt'
                AND (COALESCE(v.Memo,'')||' '||COALESCE(ft.Remark,'')) ~ '(本金|投入|投资)' AND EXISTS(SELECT 1 FROM dbo.VoucherEntry e JOIN dbo.Account a ON a.Id=e.AccountId
                    WHERE e.VoucherId=v.Id AND a.AccountCode='1122' AND e.Credit>0)
                AND NOT EXISTS(SELECT 1 FROM dbo.DocumentAudit da WHERE da.EntityType='VoucherCorrection'
                    AND da.AfterJson->>'State'='Posted' AND da.AfterJson->>'OriginalVoucherKey'=v.VoucherKey::text)
            """,transaction:tx,cancellationToken:ct));
        if(suspicious>0)Add("VOUCHER_NATURE","Confirm",$"{suspicious}笔收款说明与科目需要核查",
            "说明提及本金／投入，凭证却贷记应收账款。备注不能证明业务性质；核对原单后，如科目有误，发起审计更正，不重复收款。",3,"Vouchers");
        var periodBlock=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.AccountingPeriod p WHERE (p.Year,p.Month)>=(@year,@month)
                AND (p.Status<>0 OR EXISTS(SELECT 1 FROM dbo.OpeningBalance b WHERE b.PeriodId=p.Id)))
            """,args,tx,cancellationToken:ct));
        var inventoryLedger=await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.InventoryLedger)",transaction:tx,cancellationToken:ct));
        var afterFunds=funds.Sum(f=>f.AfterCount);var beforeFunds=funds.Sum(f=>f.BeforeCount);
        var existing=afterFunds>0||voucherCounts.After>0||periodBlock||inventoryLedger;
        if(existing)Add("EXISTING_BUSINESS",saved?.Bridge is not null?"Pass":"Blocker",
            saved?.Bridge is not null?"存量业务衔接已核对":"已有业务：需要存量账目衔接",
            $"期初后有{afterFunds}笔资金流水、{voucherCounts.After}张已过账／红冲凭证。请区分切点余额、后续收支与当前余额，先核实科目及原单，再确认衔接口径；不会自动启用或重复收付款。",3,"Bridge");
        if(periodBlock)Add("PERIOD","Blocker","期间或期初余额已经建立","相关月份存在非开放期间或会计期初记录，不能通过重选日期或重复启用覆盖。",6,"Vouchers");
        if(inventoryLedger)Add("STOCK_LEDGER","Blocker","已存在库存台账","不能重复建立库存期初，请从开店与期初管理选择经营调整。",1,"Management");
        if(funds.Any(f=>!f.Active&&f.CurrentBalance!=0))Add("INACTIVE_FUNDS","Blocker","停用账户仍有余额","需要核对停用账户，不能漏计其资金。",3);
        var needsFundReview=beforeFunds>0||afterFunds>0||saved?.Finance is not {FundsConfirmed:true}||
            saved.Finance.Funds.Any(f=>!f.Confirmed||f.Amount is null);
        if(saved?.Bridge is not null)needsFundReview=false;
        if(funds.Length>0)Add("FUND_CUTOFF",needsFundReview?"Confirm":"Pass",needsFundReview?"核对切点余额与后续收支":"资金草稿已核对",
            "下方只还原本系统已记录流水，不代表实际盘点余额。期初日后的合法收支须保留；不能把启用时实际余额填零来冲减后续投入。",3);
        var products=(await db.QueryAsync<long>(new CommandDefinition("SELECT Id FROM dbo.Product WHERE TrackInventory AND NOT Deleted ORDER BY Id",transaction:tx,cancellationToken:ct))).ToArray();
        var lines=saved?.Lines.ToDictionary(l=>l.ProductId);
        var missing=products.Count(id=>lines?.GetValueOrDefault(id) is not {Confirmed:true,Quantity:not null,UnitCost:not null});
        Add("STOCK",missing>0?"Confirm":"Pass",missing>0?$"{missing}项库存尚待盘点核对":"库存草稿已逐项核对",
            $"本店{products.Length}项实物商品；以期初切点的实存数量及进货成本核对，不能用售价代替。",1);
        var orders=await db.QuerySingleAsync<ScanOrderCount>(new CommandDefinition("""
            SELECT count(*)::int Total,count(*) FILTER(WHERE r.ShopOrderId IS NULL)::int Pending
            FROM dbo.ShopOrder o LEFT JOIN dbo.OpeningOrderReview r ON r.ShopOrderId=o.Id WHERE o.OrderStatus IN(0,1)
            """,transaction:tx,cancellationToken:ct));
        Add("ORDERS",orders.Pending>0?"Confirm":"Pass",orders.Pending>0?$"{orders.Pending}笔未完成订单尚未核对":"未完成订单已检查",
            $"本店有{orders.Total}笔未完成订单；保留预留、不再履约或已发货应逐单核对。",2);
        if(beforeFunds>0||voucherCounts.Before>0)Add("PREVIOUS","Confirm","期初日前已有记录",
            $"切点前有{beforeFunds}笔资金流水、{voucherCounts.Before}张凭证；请核对历史余额，不能重复补录。",3);
        if(saved?.Finance is not {BalancesConfirmed:true,OtherConfirmed:true,EquityConfirmed:true})
            Add("BALANCES","Confirm","往来、其他项目和净资产需核对","补录系统外未结款项并核实净资产，已结清历史费用不重复支出。",4);
        Add("READ_ONLY_SCAN","Pass","扫描只读，不改变账目","本次只查看当前店铺的一致性快照；不保存草稿、不改凭证、不调用AI、不产生AI用量，也不正式启用。",0);
        var path=state.InventoryEnabled?"Completed":existing?"ExistingBusiness":beforeFunds>0||voucherCounts.Before>0?"HistoricalBalances":"NewOpening";
        var result=new ShopOpeningScan(DateTime.UtcNow,date,saved?.Revision??0,path,issues.Any(i=>i.Severity=="Blocker"),products.Length,orders.Total,
            voucherCounts.Before,voucherCounts.After,issues.ToArray(),funds,vouchers);
        await tx.CommitAsync(ct);return result;
    }
    private sealed record ScanState(bool IsActive,bool InventoryEnabled,short WriteMode);
    private sealed record ScanVoucherCount(int Before,int After);
    private sealed record ScanOrderCount(int Total,int Pending);
}
