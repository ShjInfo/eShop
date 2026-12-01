using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public static partial class ShopOpeningStockService
{
    private static readonly string[] BalanceKinds = ["Receivable", "Payable", "AdvancePaid", "AdvanceReceived"];
    private static readonly string[] OtherKinds = ["DepositPaid", "DepositReceived", "AccruedExpense", "PrepaidExpense", "SettledExpense"];

    public static async Task<string[]> OpeningPartiesAsync(NpgsqlConnection db,CancellationToken ct)
        => (await db.QueryAsync<string>(new CommandDefinition("""
            WITH history AS (
                SELECT COALESCE(a.AfterJson->'Finance',a.AfterJson->'finance',a.AfterJson->'Detail',a.AfterJson->'detail','{}'::jsonb) f
                FROM dbo.DocumentAudit a JOIN dbo.ShopInstance s ON s.Id=1 AND s.ShopInstanceKey=a.EntityId
                WHERE a.EntityType IN ('InventoryOpeningDraft','ShopFinancialOpening') ORDER BY a.Id DESC LIMIT 200
            ), names AS (
                SELECT Name name FROM dbo.CatalogSupplier
                UNION SELECT CustomerNumber FROM dbo.Customer WHERE CustomerNumber IS NOT NULL
                UNION SELECT COALESCE(item->>'Party',item->>'party') FROM history
                CROSS JOIN LATERAL jsonb_array_elements(
                    COALESCE(f->'Balances',f->'balances','[]'::jsonb)||COALESCE(f->'OtherItems',f->'otherItems','[]'::jsonb)) item
            ) SELECT DISTINCT trim(name) FROM names WHERE length(trim(name)) BETWEEN 1 AND 100 ORDER BY 1 LIMIT 1000
            """,cancellationToken:ct))).ToArray();

    private static async Task<ShopOpeningFinance> ReadFinanceAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        ShopOpeningFinance? stored, CancellationToken ct)
    {
        var funds = (await db.QueryAsync<ShopOpeningFundLine>(new CommandDefinition("""
            SELECT a.Id AccountId,a.Name,a.Kind::int Kind,
                COALESCE((SELECT sum(CASE t.Direction WHEN 1 THEN t.Amount ELSE -t.Amount END)
                    FROM dbo.FundTransaction t WHERE t.FundAccountId=a.Id),0) CurrentBalance,
                NULL::numeric Amount,false Confirmed
            FROM dbo.FundAccount a WHERE a.IsActive ORDER BY a.Id
            """,transaction:tx,cancellationToken:ct))).ToArray();
        var existing = (await db.QueryAsync<ShopOpeningExistingItem>(new CommandDefinition("""
            SELECT 'Order' Kind,o.OrderNumber Reference,COALESCE(o.CustomerId::text,'未指定客户') Party,o.PayableAmount Amount
            FROM dbo.ShopOrder o WHERE o.OrderStatus IN (0,1)
            UNION ALL
            SELECT 'Receivable',o.OrderNumber,COALESCE(o.CustomerId::text,'未指定客户'),
                a.Amount-a.RefundedAmount-a.SettledAmount
            FROM dbo.AccountsReceivable a JOIN dbo.ShopOrder o ON o.Id=a.ShopOrderId
            WHERE a.Amount-a.RefundedAmount-a.SettledAmount<>0
            UNION ALL
            SELECT 'Payable',COALESCE(g.ReceiptNumber,r.ReturnNumber,a.PayableKey::text),COALESCE(s.Name,a.SupplierId::text),a.Amount-a.SettledAmount
            FROM dbo.AccountsPayable a LEFT JOIN dbo.CatalogSupplier s ON s.Id=a.SupplierId
            LEFT JOIN dbo.GoodsReceipt g ON a.SourceType='GoodsReceipt' AND g.GoodsReceiptKey=a.SourceId
            LEFT JOIN dbo.PurchaseReturn r ON a.SourceType='PurchaseReturn' AND r.PurchaseReturnKey=a.SourceId
            WHERE a.Amount-a.SettledAmount<>0
            ORDER BY Kind,Reference
            """,transaction:tx,cancellationToken:ct))).ToArray();
        var version = await db.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT concat((SELECT COALESCE(max(Id),0) FROM dbo.FundTransaction),':',
                (SELECT COALESCE(jsonb_agg(to_jsonb(o) ORDER BY o.Id)::text,'') FROM dbo.ShopOrder o WHERE o.OrderStatus IN (0,1)),':',
                (SELECT COALESCE(jsonb_agg(to_jsonb(a) ORDER BY a.Id)::text,'') FROM dbo.FundAccount a),':',
                (SELECT COALESCE(jsonb_agg(to_jsonb(a) ORDER BY a.ReceivableKey)::text,'') FROM dbo.AccountsReceivable a),':',
                (SELECT COALESCE(jsonb_agg(to_jsonb(a) ORDER BY a.Id)::text,'') FROM dbo.AccountsPayable a))
            """,transaction:tx,cancellationToken:ct));
        var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {funds,existing,version}))));
        var changed=stored is not null&&stored.Fingerprint!=fingerprint;
        var saved=stored?.Funds?.GroupBy(f=>f.AccountId).ToDictionary(g=>g.Key,g=>g.First());
        funds=funds.Select(f=>f with {Amount=saved?.GetValueOrDefault(f.AccountId)?.Amount,
            Confirmed=!changed&&(saved?.GetValueOrDefault(f.AccountId)?.Confirmed??false)}).ToArray();
        return stored is null
            ? new(funds,[],[],existing,fingerprint)
            : stored with {Funds=funds,ExistingItems=existing,Fingerprint=fingerprint,
                OrdersConfirmed=!changed&&stored.OrdersConfirmed,FundsConfirmed=!changed&&stored.FundsConfirmed,
                BalancesConfirmed=!changed&&stored.BalancesConfirmed,EquityConfirmed=!changed&&stored.EquityConfirmed};
    }

    private static ShopOpeningFinance ValidateFinanceDraft(ShopOpeningFinance finance)
    {
        if(finance.Funds is null||finance.Balances is null||finance.OtherItems is null||finance.ExistingItems is null
            ||finance.Funds.Count>1000||finance.Balances.Count+finance.OtherItems.Count>5000
            ||finance.Funds.Any(f=>f is null)||finance.Balances.Any(f=>f is null)||finance.OtherItems.Any(f=>f is null))
            throw Invalid("请填写有效的资金及往来明细。");
        bool Amount(decimal? amount,bool signed=false)=>amount is null||
            (amount.Value> -100_000_000_000_000m&&amount.Value<100_000_000_000_000m&&(signed||amount>=0)&&decimal.Round(amount.Value,4)==amount);
        if(!Amount(finance.Equity,true)||finance.Funds.Any(f=>!Amount(f.Amount))
            ||finance.Funds.Select(f=>f.AccountId).Distinct().Count()!=finance.Funds.Count)
            throw Invalid("资金金额无效，最多保留四位小数；账户不能重复。");
        var keys=new HashSet<Guid>();
        var references=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long photoBytes=0;
        var photoIds=new HashSet<Guid>();
        ShopOpeningMoneyLine CleanLine(ShopOpeningMoneyLine line,string[] kinds)
        {
            if(!kinds.Contains(line.Kind)||line.LineKey==Guid.Empty||!keys.Add(line.LineKey)||!Amount(line.Amount)
                ||line.Party is null||line.Reference is null||line.Party.Length>100
                ||line.Reference.Length>100||line.Note?.Length>500||line.DueDate<new DateOnly(2000,1,1)
                ||(line.Party+line.Reference+line.Note).Any(char.IsControl))
                throw Invalid("请填写有效的项目类型、往来方、原单据编号和金额，明细键不得重复。");
            if(line.AuxiliaryCode is not null && ShopOpeningAuxiliaries.Find(line.AuxiliaryCode)?.Kind!=line.Kind)
                throw Invalid("辅助科目与项目类型不匹配，请重新选择。");
            if(line.Photos is {Count:>3})throw Invalid("每项原单据最多保留3张照片。");
            foreach(var photo in line.Photos??[])
            {
                if(photo is null||photo.Id==Guid.Empty||!photoIds.Add(photo.Id)||photo.Data is not {Length:>0}
                    ||photo.Data.Length>ShopOpeningAuxiliaries.MaxPhotoBytes||string.IsNullOrWhiteSpace(photo.FileName)
                    ||photo.FileName.Length>120||photo.FileName.Any(c=>char.IsControl(c)||c is '/' or '\\')
                    ||photo.ContentType is not ("image/jpeg" or "image/png"))throw Invalid("原单据照片无效，仅支持每张不超过2 MB的JPEG或PNG图片。");
                photoBytes+=photo.Data.Length;
                if(photoBytes>ShopOpeningAuxiliaries.MaxDraftPhotoBytes)throw Invalid("本份期初草稿的照片合计不能超过8 MB。");
                using var codec=SkiaSharp.SKCodec.Create(new MemoryStream(photo.Data,false));
                if(codec is null||codec.Info.Width<=0||codec.Info.Height<=0||(long)codec.Info.Width*codec.Info.Height>16_000_000
                    ||(photo.ContentType=="image/jpeg"?codec.EncodedFormat!=SkiaSharp.SKEncodedImageFormat.Jpeg:codec.EncodedFormat!=SkiaSharp.SKEncodedImageFormat.Png))
                    throw Invalid("原单据照片格式或尺寸无效，请重新选择照片。");
                using var bitmap=SkiaSharp.SKBitmap.Decode(photo.Data);
                if(bitmap is null)throw Invalid("原单据照片无法读取，请重新选择。");
            }
            if(line.Reference.Trim().Length>0&&!references.Add(line.Reference.Trim()))throw Invalid("同一原单据编号不能重复补录，请合并或按明确的分项编号录入。");
            if(line.Reference.Trim().Length>0&&finance.ExistingItems.Any(e=>string.Equals(e.Reference.Trim(),line.Reference.Trim(),StringComparison.OrdinalIgnoreCase)))
                throw Conflict("该单据已在本系统中，请核对已有记录，不要再次补录。","opening_duplicate_balance");
            return line with {Party=line.Party.Trim(),Reference=line.Reference.Trim(),Note=line.Note?.Trim()};
        }
        return finance with {Balances=finance.Balances.Select(l=>CleanLine(l,BalanceKinds)).ToArray(),
            OtherItems=finance.OtherItems.Select(l=>CleanLine(l,OtherKinds)).ToArray()};
    }

    private static ShopOpeningFinanceSummary SummarizeFinance(ShopOpeningDraft draft,decimal stockCost,bool requireComplete)
    {
        var f=(draft.Finance is null?null:EffectiveBridgeFinance(draft))??throw Conflict("请重新打开向导，补充资金和往来期初。","opening_finance_incomplete");
        f=ValidateFinanceDraft(f);
        if(requireComplete&&(!f.OrdersConfirmed||!f.FundsConfirmed||!f.BalancesConfirmed||!f.OtherConfirmed
            ||f.NoFunds!=f.Funds.All(l=>l.Amount==0)||f.NoBalances!=(f.Balances.Count==0)
            ||f.NoOther!=(f.OtherItems.Count==0)||f.Funds.Any(l=>l.Amount is null||!l.Confirmed)
            ||f.Balances.Concat(f.OtherItems).Any(l=>l.Amount is null or <=0||!l.Confirmed||string.IsNullOrWhiteSpace(l.Party)||string.IsNullOrWhiteSpace(l.Reference))
            ||!f.EquityConfirmed||f.Equity is null))
            throw Conflict("请逐步核对订单、资金、往来和其他项目；无发生项目也须明确确认，并核对期初净资产。","opening_finance_incomplete");
        decimal Sum(string kind)=>f.Balances.Concat(f.OtherItems).Where(l=>l.Kind==kind).Sum(l=>l.Amount??0);
        var funds=f.Funds.Sum(l=>l.Amount??0);
        var ar=Sum("Receivable")+f.ExistingItems.Where(l=>l.Kind=="Receivable").Sum(l=>l.Amount);
        var ap=Sum("Payable")+f.ExistingItems.Where(l=>l.Kind=="Payable").Sum(l=>l.Amount);
        var advancePaid=Sum("AdvancePaid");var advanceReceived=Sum("AdvanceReceived");
        var assets=Sum("DepositPaid")+Sum("PrepaidExpense");
        var liabilities=Sum("DepositReceived")+Sum("AccruedExpense");
        var net=stockCost+funds+ar+advancePaid+assets-ap-advanceReceived-liabilities;
        if(new[]{stockCost,funds,ar,ap,advancePaid,advanceReceived,assets,liabilities,Math.Abs(net)}.Any(a=>Math.Abs(a)>=100_000_000_000_000m))
            throw Invalid("期初汇总金额超出范围。");
        var result=new ShopOpeningFinanceSummary(funds,ar,ap,advancePaid,advanceReceived,assets,liabilities,
            Sum("SettledExpense"),net,f.Equity,net-(f.Equity??0));
        if(requireComplete&&result.Difference!=0)
            throw Conflict("期初资产、负债与确认的净资产不平，请重新核对。","opening_unbalanced");
        return result;
    }

    private static async Task ValidateFinanceStateAsync(NpgsqlConnection db,NpgsqlTransaction tx,ShopOpeningDraft draft,CancellationToken ct)
    {
        var live=await ReadFinanceAsync(db,tx,null,ct);
        if(draft.Finance is null||live.Fingerprint!=draft.Finance.Fingerprint)
            throw Conflict("资金账户、订单或往来款项已变化，请重新打开向导核对。","opening_finance_changed");
        if(draft.Bridge is {} bridge)
        {
            var report=await BuildBridgeAsync(db,tx,draft,bridge.Input,true,ct);
            if(!report.Eligible)throw BridgeConflict(string.Join("；",report.Blockers));
            return;
        }
        // Opening balances belong to a period boundary. Never layer them over posted business in that period.
        if(draft.OpeningDate.Day!=1)
            throw Conflict("含财务期初时，请以启用月份的1日作为期初日期，避免与当月业务重复计算。","opening_finance_date");
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.FundAccount a WHERE NOT a.IsActive AND
                COALESCE((SELECT sum(CASE Direction WHEN 1 THEN Amount ELSE -Amount END)
                    FROM dbo.FundTransaction t WHERE t.FundAccountId=a.Id),0)<>0)
            """,transaction:tx,cancellationToken:ct)))
            throw Conflict("停用账户仍有资金余额，请先核对并启用该账户，不能漏计资金期初。","opening_inactive_fund");
        var periodStart=DateTime.SpecifyKind(draft.OpeningDate.ToDateTime(TimeOnly.MinValue).AddHours(-8),DateTimeKind.Utc);
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.AccountingPeriod p WHERE (p.Year,p.Month)>=(@year,@month)
                AND (p.Status<>0 OR EXISTS(SELECT 1 FROM dbo.OpeningBalance b WHERE b.PeriodId=p.Id)
                    OR EXISTS(SELECT 1 FROM dbo.Voucher v WHERE v.PeriodId=p.Id AND v.Status IN (1,2))))
                OR EXISTS(SELECT 1 FROM dbo.FundTransaction WHERE OccurredOnUtc>=@periodStart)
            """,new {year=draft.OpeningDate.Year,month=draft.OpeningDate.Month,periodStart},tx,cancellationToken:ct)))
            throw Conflict("启用月份及以后已有期初、资金流水或已过账业务，请先处理已有账目，不能叠加新的开店期初。","opening_existing_finance");
    }

    private static async Task ApplyFinanceAsync(NpgsqlConnection db,NpgsqlTransaction tx,ShopOpeningDraft draft,
        ShopOpeningResult result,Guid shopKey,Guid actor,CancellationToken ct)
    {
        var f=EffectiveBridgeFinance(draft);
        // Lock all accounts in a stable order; the shop's exclusive opening lock already excludes normal writes.
        await db.ExecuteAsync(new CommandDefinition("SELECT Id FROM dbo.FundAccount ORDER BY Id FOR UPDATE",transaction:tx,cancellationToken:ct));
        foreach(var line in f.Funds)
        {
            var recorded=draft.Bridge is null?line.CurrentBalance:await db.ExecuteScalarAsync<decimal>(new CommandDefinition(
                "SELECT COALESCE(sum(CASE Direction WHEN 1 THEN Amount ELSE -Amount END),0) FROM dbo.FundTransaction WHERE FundAccountId=@id AND OccurredOnUtc<@boundary",
                new{id=line.AccountId,boundary=BridgeBoundary(draft.OpeningDate)},tx,cancellationToken:ct));
            var delta=line.Amount!.Value-recorded;
            if(delta!=0)await ShopFunds.PostOpeningAsync(db,tx,actor,shopKey,line.AccountId,delta,ct,
                draft.Bridge is null?null:BridgeBoundary(draft.OpeningDate));
        }
        var periodId=await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(@year,@month)
            ON CONFLICT(Year,Month) DO UPDATE SET OpeningRevision=dbo.AccountingPeriod.OpeningRevision
            RETURNING Id
            """,new {year=draft.OpeningDate.Year,month=draft.OpeningDate.Month},tx,cancellationToken:ct));
        var journal=new List<(string Code,string Auxiliary,decimal Signed,string Note)>();
        void Add(string code,string aux,decimal signed,string note){if(signed!=0)journal.Add((code,aux,signed,note));}
        foreach(var line in result.Preview)Add("1405",$"{line.ProductId}/{draft.WarehouseCode}",line.Amount,line.Name);
        foreach(var line in f.Funds)Add(line.Kind==0?"1001":line.Kind==1?"1002":"1012",
            line.Kind==0?"":line.AccountId.ToString(CultureInfo.InvariantCulture),line.Amount??0,line.Name);
        foreach(var line in f.ExistingItems.Where(l=>l.Kind is "Receivable" or "Payable"))
            Add(line.Kind=="Receivable"?"1122":"220202",$"已有:{line.Party}",line.Kind=="Receivable"?line.Amount:-line.Amount,"已有往来期初（不重复创建订单）");
        foreach(var line in f.Balances.Concat(f.OtherItems))
        {
            var (code,debit)=line.Kind switch {
                "Receivable"=>("1122",true),"Payable"=>("220202",false),"AdvancePaid"=>("1123",true),
                "AdvanceReceived"=>("2203",false),"DepositPaid"=>("1221",true),"DepositReceived"=>("2241",false),
                "AccruedExpense"=>("2241",false),"PrepaidExpense"=>("1123",true),_=>("",true)};
            var auxiliary=ShopOpeningAuxiliaries.Find(line.AuxiliaryCode);
            if(code!="")Add(code,line.Party,(line.Amount??0)*(debit?1:-1),$"{auxiliary?.Code} {auxiliary?.Name} {line.Reference} {line.Note}".Trim());
        }
        // Net assets are explicitly confirmed by the owner, never silently filled as an unexplained income.
        Add("3999","",-(f.Equity??0),"店主确认的启用前净资产结转，资本与留存收益待会计细分");
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.Account(AccountCode,Name,Category,Direction,Level,IsLeaf,Auxiliary) VALUES
            ('1123','预付账款',1,1,1,true,'Counterparty'),('2241','其他应付款',2,2,1,true,'Counterparty'),
            ('3999','期初权益结转',3,2,1,true,NULL) ON CONFLICT(AccountCode) DO NOTHING
            """,transaction:tx,cancellationToken:ct));
        foreach(var group in journal.GroupBy(l=>(l.Code,l.Auxiliary)))
        {
            var signed=group.Sum(l=>l.Signed);if(signed==0)continue;
            var account=await db.QuerySingleOrDefaultAsync<FinanceAccount>(new CommandDefinition(
                "SELECT Id,IsActive AND IsLeaf Usable,Auxiliary FROM dbo.Account WHERE AccountCode=@code",
                new {code=group.Key.Code},tx,cancellationToken:ct));
            if(account is null||!account.Usable||(account.Auxiliary is null)!=(group.Key.Auxiliary==""))
                throw Conflict($"期初科目 {group.Key.Code} 不可用或辅助核算要求已变更，请先核对科目配置。","opening_account_invalid");
            var note=string.Join("；",group.Select(l=>l.Note).Distinct());if(note.Length>500)note=note[..500];
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.OpeningBalance(AccountId,PeriodId,Debit,Credit,AuxiliaryKey,Note)
                VALUES(@id,@periodId,@debit,@credit,@aux,@note)
                """,new {id=account.Id,periodId,debit=signed>0?signed:0,credit=signed<0?-signed:0,aux=group.Key.Auxiliary,note},tx,cancellationToken:ct));
        }
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.AccountingPeriod SET OpeningRevision=OpeningRevision+1 WHERE Id=@periodId",
            new {periodId},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopFinancialOpening",shopKey,"Apply",actor,null,
            new ShopOpeningFinancialRecord(draft.OpeningDate,f,result.Finance),ct);
    }

    public static async Task<ShopOpeningFinancialRecord> FinancialRecordAsync(NpgsqlConnection db,CancellationToken ct)
    {
        await ShopOperationGate.GetModeAsync(db,ct);
        var json=await db.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT AfterJson::text FROM dbo.DocumentAudit WHERE EntityType='ShopFinancialOpening' AND Action='Apply'
            ORDER BY Id DESC LIMIT 1
            """,cancellationToken:ct));
        return json is null?new(null,null,null):JsonSerializer.Deserialize<ShopOpeningFinancialRecord>(json)!;
    }
    private sealed record FinanceAccount(long Id,bool Usable,string? Auxiliary);
}
