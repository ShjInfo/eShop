using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public interface IShopOpeningBridgeAudit
{
    Task RecordAsync(NpgsqlConnection db,NpgsqlTransaction? tx,Guid actor,string action,long revision,
        ShopOpeningBridgeConfirmation confirmation,string phase,CancellationToken ct);
}

public static partial class ShopOpeningStockService
{
    private const string BridgeEntity="InventoryOpeningBridge";
    private static string BridgeHash(object value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static string BridgeDraftHash(ShopOpeningDraft draft)=>BridgeHash(draft with {Bridge=null});
    private static ShopOperationException BridgeConflict(string message)=>Conflict(message,"opening_bridge_conflict");
    private static DateTime BridgeBoundary(DateOnly date)=>DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue).AddHours(-8),DateTimeKind.Utc);

    // This reads append-only metadata; no lock, save, correction or activation is performed.
    private static async Task<ShopOpeningDraft> AttachBridgeAsync(NpgsqlConnection db,NpgsqlTransaction tx,ShopOpeningDraft draft,CancellationToken ct)
    {
        var json=await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT AfterJson::text FROM dbo.DocumentAudit WHERE EntityType=@entity AND Action='Confirm'
            ORDER BY Id DESC LIMIT 1
            """,new{entity=BridgeEntity},tx,cancellationToken:ct));
        if(json is null)return draft;
        var confirmation=JsonSerializer.Deserialize<ShopOpeningBridgeConfirmation>(json)!;
        if(await ShopStaffAuthorization.GetRoleAsync(db,confirmation.ConfirmedBy,ct,tx:tx)!="Owner")return draft;
        if(confirmation.Input.DraftFingerprint!=BridgeDraftHash(draft))return draft;
        var report=await BuildBridgeAsync(db,tx,draft,confirmation.Input,true,ct);
        return report.Eligible?draft with {Bridge=confirmation}:draft;
    }

    public static async Task<ShopOpeningBridgeReport> BridgeAsync(NpgsqlConnection db,DateOnly? openingDate,
        bool platformAudit,CancellationToken ct)
    {
        await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        await db.ExecuteAsync(new CommandDefinition("SET TRANSACTION READ ONLY",transaction:tx,cancellationToken:ct));
        var draft=await ReadDraftAsync(db,tx,ct)??throw BridgeConflict("请先保存期初草稿，再核对存量业务衔接。");
        if(openingDate.HasValue&&openingDate.Value!=draft.OpeningDate)throw BridgeConflict("页面日期与已保存草稿不同，请先保存并刷新。");
        var report=await BuildBridgeAsync(db,tx,draft,draft.Bridge?.Input,platformAudit,ct);
        await tx.CommitAsync(ct);return report with {Confirmed=draft.Bridge is not null,Confirmation=draft.Bridge};
    }

    public static async Task<ShopOpeningBridgeReport> PreviewBridgeAsync(NpgsqlConnection db,ShopOpeningBridgeRequest request,
        bool platformAudit,CancellationToken ct)
    {
        await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        await db.ExecuteAsync(new CommandDefinition("SET TRANSACTION READ ONLY",transaction:tx,cancellationToken:ct));
        var draft=await ReadDraftAsync(db,tx,ct)??throw BridgeConflict("请先保存期初草稿。");
        if(draft.Revision!=request.DraftRevision)throw BridgeConflict("草稿已变化，请重新读取衔接数据。");
        ValidateBridgeInput(request.Input);
        var report=await BuildBridgeAsync(db,tx,draft,request.Input,platformAudit,ct);
        await tx.CommitAsync(ct);return report;
    }

    public static async Task<ShopOpeningBridgeReport> ConfirmBridgeAsync(NpgsqlConnection db,ShopOpeningBridgeRequest request,
        Guid actor,IShopOpeningBridgeAudit? audit,CancellationToken ct)
    {
        if(audit is null)throw BridgeConflict("本部署尚未接入平台衔接留痕，只能预览，不能确认。");
        await using var tx=await db.BeginTransactionAsync(ct);
        await LockDraftAsync(db,tx,ct);
        if(!await ShopStaffAuthorization.IsOwnerAsync(db,actor,ct))throw new ShopOperationException("只有本店店主可以确认存量衔接。",403,"forbidden");
        var draft=await ReadDraftAsync(db,tx,ct)??throw BridgeConflict("请先保存期初草稿。");
        if(draft.Revision!=request.DraftRevision)throw BridgeConflict("草稿已变化，请重新核对。");
        ValidateBridgeInput(request.Input);
        var report=await BuildBridgeAsync(db,tx,draft,request.Input,true,ct);
        if(!report.Eligible)throw BridgeConflict(string.Join("；",report.Blockers));
        if(draft.Bridge is {} replay&&BridgeHash(replay.Input)==BridgeHash(request.Input))
        {
            await tx.CommitAsync(ct);await audit.RecordAsync(db,null,actor,"Confirm",draft.Revision,replay,"Committed",ct);
            return report with {Confirmed=true,Confirmation=replay};
        }
        var confirmation=new ShopOpeningBridgeConfirmation(request.Input,actor,DateTimeOffset.UtcNow,Guid.NewGuid());
        await audit.RecordAsync(db,tx,actor,"Confirm",draft.Revision,confirmation,"Prepared",ct);
        var key=await db.ExecuteScalarAsync<Guid>(new CommandDefinition("SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1",transaction:tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,BridgeEntity,key,"Confirm",actor,draft.Bridge,confirmation,ct);
        await tx.CommitAsync(ct);
        await audit.RecordAsync(db,null,actor,"Confirm",draft.Revision,confirmation,"Committed",ct);
        return report with {Confirmed=true,Confirmation=confirmation};
    }

    private static void ValidateBridgeInput(ShopOpeningBridgeInput? input)
    {
        if(input is null||input.Funds is null||input.Funds.Length>1000||input.Funds.Select(f=>f.AccountId).Distinct().Count()!=input.Funds.Length
            ||input.Evidence is null||input.Evidence.Length>1000)
            throw Invalid("请填写有效的衔接核对资料，账户不能重复，依据最多1000字。");
        bool InvalidAmount(decimal? v)=>v is {} n&&(n<=-100_000_000_000_000m||n>=100_000_000_000_000m||decimal.Round(n,4)!=n);
        if(input.Funds.Any(f=>f.CutoffActual<0||f.CurrentActual<0||InvalidAmount(f.CutoffActual)||InvalidAmount(f.CurrentActual))||InvalidAmount(input.OpeningEquity))
            throw Invalid("资金余额请输入非负数字，净资产可为负数，最多四位小数。");
    }

    private static async Task<ShopOpeningBridgeReport> BuildBridgeAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        ShopOpeningDraft draft,ShopOpeningBridgeInput? input,bool platformAudit,CancellationToken ct)
    {
        var date=draft.OpeningDate;var boundary=BridgeBoundary(date);var args=new{boundary,date,entity=BridgeEntity};
        var blockers=new List<string>();
        var state=await db.QuerySingleAsync<BridgeShopState>(new CommandDefinition("SELECT IsActive,InventoryEnabled,WriteMode FROM dbo.ShopInstance WHERE Id=1",transaction:tx,cancellationToken:ct));
        if(!state.IsActive||state.InventoryEnabled||state.WriteMode==2)blockers.Add("本店不可办理首次存量衔接，或已启用／处于维护只读状态。");
        if(date.Day!=1||date>DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)))blockers.Add("期初日期须为有效建账月份的1日。");
        var fingerprintText=await db.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT concat(
              (SELECT md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY Id),'')) FROM dbo.FundTransaction t),':',
              (SELECT md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY Id),'')) FROM dbo.FundAccount t),':',
              (SELECT md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY Id),'')) FROM dbo.Voucher t),':',
              (SELECT md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY VoucherId,LineNo),'')) FROM dbo.VoucherEntry t),':',
              (SELECT md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY Id),'')) FROM dbo.AccountingPeriod t),':',
              (SELECT md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY Id),'')) FROM dbo.Account t),':',
              (SELECT md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY Id),'')) FROM dbo.Product t),':',
              (SELECT md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY Id),'')) FROM dbo.DocumentAudit t WHERE EntityType='VoucherCorrection'))
            """,transaction:tx,cancellationToken:ct));
        var fingerprint=BridgeHash(new{draft.OpeningDate,source=fingerprintText});var draftHash=BridgeDraftHash(draft);
        if(input is not null&&(input.BusinessFingerprint!=fingerprint||input.DraftFingerprint!=draftHash))blockers.Add("账目或已保存草稿已变化，旧衔接预览失效，请重新读取。");
        var originalFunds=(await db.QueryAsync<BridgeFundRow>(new CommandDefinition("""
            SELECT a.Id AccountId,a.Name,a.Kind::int Kind,a.IsActive Active,
              COALESCE(sum(CASE WHEN t.OccurredOnUtc<@boundary THEN CASE t.Direction WHEN 1 THEN t.Amount ELSE -t.Amount END ELSE 0 END),0) RecordedBefore,
              COALESCE(sum(t.Amount) FILTER(WHERE t.OccurredOnUtc>=@boundary AND t.Direction=1),0) IncomeAfter,
              COALESCE(sum(t.Amount) FILTER(WHERE t.OccurredOnUtc>=@boundary AND t.Direction=2),0) ExpenseAfter,
              COALESCE(sum(CASE t.Direction WHEN 1 THEN t.Amount ELSE -t.Amount END),0) RecordedCurrent
            FROM dbo.FundAccount a LEFT JOIN dbo.FundTransaction t ON t.FundAccountId=a.Id GROUP BY a.Id,a.Name,a.Kind,a.IsActive ORDER BY a.Id
            """,args,tx,cancellationToken:ct))).ToArray();
        var fundCount=await db.ExecuteScalarAsync<int>(new CommandDefinition("SELECT count(*)::int FROM dbo.FundTransaction",transaction:tx,cancellationToken:ct));
        var voucherRows=(await db.QueryAsync<ShopOpeningBridgeVoucher>(new CommandDefinition("""
            SELECT v.VoucherKey,COALESCE(v.VoucherNumber,'未编号') Number,v.VoucherDate Date,v.SourceType Source,v.TotalDebit Amount,
                (v.SourceType='ManualReceipt' AND (COALESCE(v.Memo,'')||' '||COALESCE(f.Remark,'')) ~ '(本金|投入|投资)' AND EXISTS(
                  SELECT 1 FROM dbo.VoucherEntry e JOIN dbo.Account a ON a.Id=e.AccountId WHERE e.VoucherId=v.Id AND a.AccountCode='1122' AND e.Credit>0)) NatureNeedsCheck,
                EXISTS(SELECT 1 FROM dbo.DocumentAudit d WHERE d.EntityType='VoucherCorrection' AND d.AfterJson->>'State'='Posted'
                    AND EXISTS(SELECT 1 FROM dbo.Voucher r WHERE r.VoucherKey::text=d.AfterJson->>'ResultVoucherKey' AND r.Status=1)
                    AND (d.AfterJson->>'ResultVoucherKey'=v.VoucherKey::text OR (d.AfterJson->>'OriginalVoucherKey'=v.VoucherKey::text
                        AND COALESCE((SELECT sum(e.Debit-e.Credit) FROM dbo.VoucherEntry e JOIN dbo.Account a ON a.Id=e.AccountId
                            JOIN dbo.Voucher r ON r.Id=e.VoucherId WHERE a.AccountCode='1122'
                            AND (r.Id=v.Id OR r.VoucherKey::text=d.AfterJson->>'ResultVoucherKey')),0)=0))) HasPostedCorrection,
                (SELECT count(*)::int FROM dbo.VoucherDocument d WHERE d.VoucherId=v.Id) DocumentCount
            FROM dbo.Voucher v LEFT JOIN dbo.FundTransaction f ON f.TransactionKey=v.SourceId AND f.SourceType=v.SourceType
            WHERE v.Status IN(1,2) ORDER BY v.Id
            """,transaction:tx,cancellationToken:ct))).ToArray();
        if(voucherRows.Length>500||fundCount>10000)blockers.Add("存量业务超过本次衔接范围，请通过经营调整核对。");
        if(fundCount==0||voucherRows.Length==0)blockers.Add("当前没有需衔接的已记资金业务，请使用普通开店流程。");
        var unsupported=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.FundTransaction WHERE OccurredOnUtc<@boundary OR SourceType NOT IN('ManualReceipt','ManualPayment') OR ReversesTransactionId IS NOT NULL)
              OR EXISTS(SELECT 1 FROM dbo.Voucher WHERE VoucherDate<@date OR Status<>1 OR IsReversal OR SourceType NOT IN('ManualReceipt','ManualPayment','AccountCorrection'))
              OR EXISTS(SELECT 1 FROM dbo.PaymentAllocation)
              OR EXISTS(SELECT 1 FROM dbo.InventoryLedger)
              OR EXISTS(SELECT 1 FROM dbo.ShopOrder)
              OR EXISTS(SELECT 1 FROM dbo.OpeningBalance)
              OR EXISTS(SELECT 1 FROM dbo.AccountingPeriod WHERE Status<>0 OR OpeningRevision<>0)
            """,args,tx,cancellationToken:ct));
        if(unsupported)blockers.Add("目前仅支持期初后的手工收付款及其科目更正；存在期初前记录、订单／核销、库存台账、红冲、已结账或已有期初时须走经营调整。");
        var orphan=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.FundTransaction f WHERE NOT EXISTS(SELECT 1 FROM dbo.Voucher v
                WHERE v.SourceId=f.TransactionKey AND v.SourceType=f.SourceType AND v.Status=1))
              OR EXISTS(SELECT 1 FROM dbo.Voucher v WHERE v.SourceType IN('ManualReceipt','ManualPayment') AND NOT EXISTS(
                SELECT 1 FROM dbo.FundTransaction f WHERE f.TransactionKey=v.SourceId AND f.SourceType=v.SourceType))
              OR EXISTS(SELECT 1 FROM dbo.Voucher v WHERE v.SourceType='AccountCorrection' AND NOT EXISTS(SELECT 1 FROM dbo.DocumentAudit d
                WHERE d.EntityType='VoucherCorrection' AND d.AfterJson->>'State'='Posted' AND d.AfterJson->>'ResultVoucherKey'=v.VoucherKey::text))
            """,transaction:tx,cancellationToken:ct));
        if(orphan)blockers.Add("资金流水与已过账凭证或更正记录不完整对应，请先核查原业务。");
        var inconsistent=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.FundTransaction f JOIN dbo.FundAccount fa ON fa.Id=f.FundAccountId
                JOIN dbo.Voucher v ON v.SourceId=f.TransactionKey AND v.SourceType=f.SourceType AND v.Status=1
                WHERE v.TotalDebit<>f.Amount OR v.TotalCredit<>f.Amount
                    OR v.VoucherDate<>(f.OccurredOnUtc AT TIME ZONE 'Asia/Shanghai')::date
                    OR COALESCE((SELECT sum(e.Debit-e.Credit) FROM dbo.VoucherEntry e JOIN dbo.Account a ON a.Id=e.AccountId
                        WHERE e.VoucherId=v.Id AND a.AccountCode LIKE CASE fa.Kind WHEN 0 THEN '1001%' WHEN 1 THEN '1002%' ELSE '1012%' END
                            AND e.AuxiliaryKey='fund:'||fa.Id::text),0)<>CASE f.Direction WHEN 1 THEN f.Amount ELSE -f.Amount END)
            """,transaction:tx,cancellationToken:ct));
        if(inconsistent)blockers.Add("资金金额、实际账户或北京时间业务日期与原凭证不一致，须回原业务核查。");
        if(voucherRows.Any(v=>v.NatureNeedsCheck&&!v.HasPostedCorrection))blockers.Add("收款性质与科目仍有疑点，须先核实原单并完成科目更正；衔接确认不能代替更正入账。");
        if(originalFunds.Any(f=>!f.Active&&f.RecordedCurrent!=0))blockers.Add("停用账户仍有余额，请先核对。");
        var inputs=input?.Funds.ToDictionary(f=>f.AccountId);
        if(input is not null&&!input.Funds.Select(f=>f.AccountId).Order().SequenceEqual(originalFunds.Select(f=>f.AccountId).Order()))blockers.Add("必须逐一核对全部资金账户，不得遗漏或增加其他账户。");
        var funds=originalFunds.Select(f=>{
            var value=inputs?.GetValueOrDefault(f.AccountId);decimal? expected=value?.CutoffActual+f.IncomeAfter-f.ExpenseAfter;
            return new ShopOpeningBridgeFund(f.AccountId,f.Name,f.Kind,f.Active,f.RecordedBefore,f.IncomeAfter,f.ExpenseAfter,f.RecordedCurrent,
                value?.CutoffActual,value?.CurrentActual,expected,value?.CurrentActual-expected,value?.CutoffActual-f.RecordedBefore);
        }).ToArray();
        var stock=draft.Lines.Sum(l=>decimal.Round((l.Quantity??0)*(l.UnitCost??0),4,MidpointRounding.AwayFromZero));
        // The same validated finance calculation powers the form, preview and AI; no model arithmetic is trusted.
        var baseline=SummarizeFinance(draft with {Bridge=null},stock,false);
        var nonFund=baseline.ExpectedEquity-baseline.Funds;
        var expectedEquity=nonFund+funds.Sum(f=>f.CutoffActual??f.RecordedBefore);
        if(!platformAudit)blockers.Add("平台衔接留痕尚未接入，只能查看，不能确认。");
        if(input is null)blockers.Add("尚未填写切点实际余额、当前实际余额与期初净资产，并确认业务及切点归属。");
        else
        {
            if(funds.Any(f=>f.CutoffActual is null||f.CurrentActual is null||f.Difference!=0))blockers.Add("各账户必须满足：切点实际余额＋后续收入－后续支出＝当前实际余额，差额为零。");
            if(input.OpeningEquity is null||input.OpeningEquity!=expectedEquity)blockers.Add("期初净资产须与切点资产减负债一致，不能包含期初后投入。");
            if(!input.CutoffFactsConfirmed||!input.SourceBusinessConfirmed||string.IsNullOrWhiteSpace(input.Evidence))blockers.Add("须核实资金账户与原业务性质、库存／往来／费用的切点归属，并填写核查依据。");
        }
        var checks=new[]{"账内切点余额仅供参考，不等于实际盘点余额；不能自动填零。",
            "原收款与更正凭证是一笔原业务的不同记录，凭证张数不是收款次数。",
            "存量衔接只确认切点口径，不重复收付款；确认后仍须七步完整核对并单独正式启用。",
            "如资金实际属于银行到账或需归还借款，请回原业务核对账户和性质，不仅改贷方科目。"};
        return new(date,draft.Revision,fingerprint,draftHash,blockers.Count==0,false,blockers.Distinct().ToArray(),checks,funds,
            voucherRows.Take(500).ToArray(),fundCount,voucherRows.Length,stock,nonFund,expectedEquity,input?.OpeningEquity,
            input?.OpeningEquity-expectedEquity,funds.Sum(f=>f.IncomeAfter-f.ExpenseAfter),baseline.Equity??0,platformAudit);
    }

    private static ShopOpeningFinance EffectiveBridgeFinance(ShopOpeningDraft draft)
    {
        var f=draft.Finance!;if(draft.Bridge is not {} bridge)return f;
        var amounts=bridge.Input.Funds.ToDictionary(x=>x.AccountId);
        return f with {Funds=f.Funds.Select(x=>x with {Amount=amounts[x.AccountId].CutoffActual,Confirmed=true}).ToArray(),
            FundsConfirmed=true,NoFunds=amounts.Values.All(x=>x.CutoffActual==0),Equity=bridge.Input.OpeningEquity,EquityConfirmed=true};
    }
    private sealed record BridgeFundRow(long AccountId,string Name,int Kind,bool Active,decimal RecordedBefore,decimal IncomeAfter,decimal ExpenseAfter,decimal RecordedCurrent);
    private sealed record BridgeShopState(bool IsActive,bool InventoryEnabled,short WriteMode);
}
