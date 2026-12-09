using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static partial class ShopVouchers
{
    private const string CorrectionEntity="VoucherCorrection";
    private static string CorrectionHash(object value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    // Display names can change independently of the original accounting entries.
    // Keep the original serialized shape so existing review fingerprints remain valid.
    private static string OriginalCorrectionHash(ShopVoucherDetail original)=>CorrectionHash(new {
        original.Header,Lines=original.Lines.Select(l=>new {l.LineNo,l.AccountId,l.AccountCode,l.Debit,l.Credit,l.CurrencyCode,
            l.SupplierId,l.CustomerId,l.ProductId,l.WarehouseId,l.AuxiliaryKey,l.Summary}).ToArray()});
    private static ShopOperationException CorrectionConflict(string message)=>new(message,409,"voucher_correction_conflict");
    internal static Task<bool> HasLiveCorrectionAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid original,CancellationToken ct)
        =>db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM (
                SELECT DISTINCT ON (EntityId) AfterJson FROM dbo.DocumentAudit WHERE EntityType=@entity ORDER BY EntityId,Id DESC
            ) a WHERE AfterJson->>'OriginalVoucherKey'=@original AND AfterJson->>'State'<>'Rejected')
            """,new {entity=CorrectionEntity,original=original.ToString("D")},tx,ct));

    private static async Task<NpgsqlTransaction> BeginCorrectionAsync(NpgsqlConnection db,CancellationToken ct)
    {
        var tx=await db.BeginTransactionAsync(ct);
        try
        {
            // Serialize with opening and ordinary writes, but allow this audited, non-cash operation in opening mode.
            var allowed=await db.ExecuteScalarAsync<bool>(Cmd("SELECT IsActive AND WriteMode IN (0,1) FROM dbo.ShopInstance WHERE Id=1 FOR UPDATE",null,tx,ct));
            if(!allowed)throw new ShopWritePausedException();
            return tx;
        }
        catch{await tx.DisposeAsync();throw;}
    }
    private static async Task<ShopVoucherCorrection?> ReadCorrectionAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)
    {
        var json=await db.ExecuteScalarAsync<string?>(Cmd("SELECT AfterJson::text FROM dbo.DocumentAudit WHERE EntityType=@entity AND EntityId=@key ORDER BY Id DESC LIMIT 1",new {entity=CorrectionEntity,key},tx,ct));
        return json is null?null:JsonSerializer.Deserialize<ShopVoucherCorrection>(json);
    }
    internal static async Task<ShopVoucherCorrection[]> CorrectionsAsync(NpgsqlConnection db,Guid original,CancellationToken ct)
    {
        await ShopOperationGate.GetModeAsync(db,ct);
        var rows=await db.QueryAsync<string>(new CommandDefinition("""
            SELECT AfterJson::text FROM (
                SELECT DISTINCT ON (EntityId) EntityId,AfterJson,Id FROM dbo.DocumentAudit
                WHERE EntityType=@entity ORDER BY EntityId,Id DESC
            ) a WHERE AfterJson->>'OriginalVoucherKey'=@original ORDER BY Id DESC
            """,new {entity=CorrectionEntity,original=original.ToString("D")},cancellationToken:ct));
        return rows.Select(json=>JsonSerializer.Deserialize<ShopVoucherCorrection>(json)!).ToArray();
    }
    private static async Task<ShopVoucherDetail> CheckCorrectionOriginalAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)
    {
        var header=await HeaderAsync(db,tx,key,ct,locked:true);
        if(header.Status!=1||header.IsReversal||header.SourceType is not ("Manual" or "ManualReceipt" or "ManualPayment"))
            throw CorrectionConflict("仅支持未红冲的已过账手工凭证、手工收付款凭证；其他业务须从原业务流程更正。");
        if(await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.PaymentAllocation p LEFT JOIN dbo.FundTransaction f ON f.Id=p.FundTransactionId
                WHERE p.AdvanceVoucherId=@Id OR (f.TransactionKey=@SourceId AND f.SourceType=@SourceType))
                OR EXISTS(SELECT 1 FROM dbo.Voucher r WHERE r.ReversalOfVoucherId=@Id)
                OR EXISTS(SELECT 1 FROM dbo.FundTransaction f JOIN dbo.ShopOrder o ON o.ShopOrderKey=f.SourceId
                    WHERE f.TransactionKey=@SourceId AND f.SourceType=@SourceType)
            """,header,tx,ct)))throw CorrectionConflict("原凭证已参与核销或红冲，请先核对关联业务，不能直接重分类。");
        return await ReadAsync(db,tx,header,ct);
    }
    private static async Task<ShopAccountingPeriod> CorrectionPeriodAsync(NpgsqlConnection db,NpgsqlTransaction tx,DateOnly date,CancellationToken ct)
    {
        await ShopAccounting.RejectClosedDateAsync(db,tx,date.Year,date.Month,ct);
        var period=await db.QuerySingleOrDefaultAsync<ShopAccountingPeriod>(Cmd("""
            SELECT Id,PeriodKey,Year,Month,Status,ClosedOnUtc,ClosedBy,OpeningRevision FROM dbo.AccountingPeriod
            WHERE Year=@year AND Month=@month FOR UPDATE
            """,new {year=date.Year,month=date.Month},tx,ct));
        if(period is null||period.Status!=0)throw CorrectionConflict("更正日期必须属于已建立且开放的会计期间；不得绕过已结账期间。");
        return period;
    }
    private static async Task CheckCorrectionLinesAsync(NpgsqlConnection db,NpgsqlTransaction tx,ShopVoucherLineInput[] lines,CancellationToken ct)
    {
        Validate(lines);
        if(lines.Any(l=>l.AccountCode.StartsWith("1001",StringComparison.Ordinal)||l.AccountCode.StartsWith("1002",StringComparison.Ordinal)||l.AccountCode.StartsWith("1012",StringComparison.Ordinal)))
            throw CorrectionConflict("科目重分类不能包含现金、银行或钱包科目；涉及实际收支须走原资金业务更正流程。");
        await ResolveAccountsAsync(db,tx,lines.Select(l=>l.AccountCode).Distinct().ToArray(),ct);
        if(await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.AccountMapping WHERE IsActive AND BusinessEvent IN ('FundCash','FundBank','FundWallet')
                AND (DebitAccountCode=ANY(@codes) OR CreditAccountCode=ANY(@codes)))
            """,new {codes=lines.Select(l=>l.AccountCode).Distinct().ToArray()},tx,ct)))
            throw CorrectionConflict("调整科目被配置为资金科目，不能通过重分类改变资金总账。");
    }
    private static async Task CommitCorrectionAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid actor,string action,
        ShopVoucherCorrection item,IShopVoucherCorrectionControl? control,CancellationToken ct)
    {
        // Fail closed: a platform intent must exist before the shop transaction can commit.
        // Prepared is not proof of posting. Shop DocumentAudit is authoritative if acknowledgement is interrupted.
        if(control is not null)await control.AuditAsync(db,tx,actor,action,item,"Prepared",ct);
        await tx.CommitAsync(ct);
        if(control is not null)await control.AuditAsync(db,null,actor,action,item,"Committed",ct);
    }
    internal static async Task<ShopVoucherCorrection> SubmitCorrectionAsync(NpgsqlConnection db,Guid actor,ShopVoucherCorrectionSubmit input,CancellationToken ct,IShopVoucherCorrectionControl? control=null)
    {
        if(input.CorrectionKey==Guid.Empty||input.OriginalVoucherKey==Guid.Empty||input.Lines is not {Length:>=2 and <=500})
            throw ShopProcurement.Invalid("请关联原凭证并填写2至500条调整分录。");
        var reason=Clean(input.Reason,500)??throw ShopProcurement.Invalid("请填写更正原因。");
        var evidence=Clean(input.Evidence,1000)??throw ShopProcurement.Invalid("请填写核查依据及原单据引用。");
        var lines=input.Lines.Select(Normalize).ToArray();
        var hash=input.ReviewMode is null?CorrectionHash(new {input.OriginalVoucherKey,input.PostingDate,reason,evidence,lines}):CorrectionHash(new {input.OriginalVoucherKey,input.PostingDate,reason,evidence,lines,input.ReviewMode});
        await using var tx=await BeginCorrectionAsync(db,ct);
        if(await ReadCorrectionAsync(db,tx,input.CorrectionKey,ct) is {} replay)
        {
            if(replay.RequestHash!=hash||replay.SubmittedBy!=actor)throw CorrectionConflict("更正申请编号已使用，不能覆盖原申请。");
            await tx.CommitAsync(ct);
            if(control is not null)await control.AuditAsync(db,null,actor,"Submit",replay,"Committed",ct);return replay;
        }
        var original=await CheckCorrectionOriginalAsync(db,tx,input.OriginalVoucherKey,ct);
        var today=Date((await db.ExecuteScalarAsync<string>(Cmd("SELECT to_char(CURRENT_TIMESTAMP AT TIME ZONE 'Asia/Shanghai','YYYY-MM-DD')",null,tx,ct)))!);
        if(input.PostingDate<Date(original.Header.VoucherDate)||input.PostingDate>today)throw CorrectionConflict("更正日期不能早于原凭证，也不能晚于当前业务日期。");
        await CorrectionPeriodAsync(db,tx,input.PostingDate,ct);
        await CheckCorrectionLinesAsync(db,tx,lines,ct);
        if(await HasLiveCorrectionAsync(db,tx,input.OriginalVoucherKey,ct))
            throw CorrectionConflict("原凭证已有待处理或已入账的更正申请，请查看历史，避免重复调整。");
        var mode="Independent";
        if(control is not null)
        {
            var policy=await control.PolicyAsync(db,tx,ct);
            mode=input.ReviewMode??policy.DefaultMode;
            if(mode=="OwnerSelf" ? policy.HasAccountant||policy.HasAdvisorService||await ShopStaffAuthorization.GetRoleAsync(db,actor,ct,tx:tx)!="Owner"
                : mode=="Accountant" ? !policy.HasAccountant : mode!="Advisor"||!policy.HasAdvisorService)
                throw CorrectionConflict("本店更正流程已变化，请刷新后按当前会计或顾问配置办理。");
        }
        var result=new ShopVoucherCorrection(input.CorrectionKey,input.OriginalVoucherKey,original.Header.VoucherNumber??"",input.PostingDate,
            reason,evidence,lines,OriginalCorrectionHash(original),hash,mode=="OwnerSelf"?"AwaitingOwner":"Submitted",1,actor,DateTimeOffset.UtcNow,ReviewMode:mode);
        await ShopAuditWriter.WriteAsync(db,tx,CorrectionEntity,result.CorrectionKey,"Submit",actor,null,result,ct);
        await CommitCorrectionAsync(db,tx,actor,"Submit",result,control,ct);return result;
    }
    internal static async Task<ShopVoucherCorrection> ReviewCorrectionAsync(NpgsqlConnection db,Guid actor,Guid key,ShopVoucherCorrectionReview input,CancellationToken ct,IShopVoucherCorrectionControl? control=null,bool advisorReview=false)
    {
        var note=Clean(input.Note,500)??throw ShopProcurement.Invalid("请填写复核意见。");
        await using var tx=await BeginCorrectionAsync(db,ct);
        var before=await ReadCorrectionAsync(db,tx,key,ct)??throw CorrectionConflict("更正申请不存在。");
        if(before.Version==input.Version+1&&before.ReviewedBy==actor&&before.ReviewNote==note&&before.State==(input.Approve?"Approved":"Rejected"))
        {await tx.CommitAsync(ct);if(control is not null)await control.AuditAsync(db,null,actor,input.Approve?"Approve":"Reject",before,"Committed",ct);return before;}
        var withdraw=before.ReviewMode=="OwnerSelf"&&before.State=="AwaitingOwner"&&!input.Approve&&await ShopStaffAuthorization.GetRoleAsync(db,actor,ct,tx:tx)=="Owner";
        if(before.SubmittedBy==actor&&!withdraw)throw new ShopOperationException("申请人不能自行复核，请由另一名本店店主或会计独立复核。",403,"forbidden");
        if(!withdraw&&(before.ReviewMode=="OwnerSelf"||before.ReviewMode=="Advisor"&&!advisorReview||before.ReviewMode=="Accountant"&&advisorReview))
            throw CorrectionConflict("请使用本申请指定的复核流程。");
        if(!advisorReview&&before.ReviewMode=="Accountant"&&await ShopStaffAuthorization.GetRoleAsync(db,actor,ct,tx:tx) is not ("Owner" or "Accountant"))
            throw new ShopOperationException("仅本店会计或店主可以独立复核。",403,"forbidden");
        if(before.Version!=input.Version||before.State!="Submitted"&&!withdraw)throw CorrectionConflict("申请状态已变化，请刷新后复核。");
        var original=await CheckCorrectionOriginalAsync(db,tx,before.OriginalVoucherKey,ct);
        if(OriginalCorrectionHash(original)!=before.OriginalHash)throw CorrectionConflict("原凭证已变化，请重新核查。");
        await CheckCorrectionLinesAsync(db,tx,before.Lines,ct);
        var after=before with {State=input.Approve?"Approved":"Rejected",Version=before.Version+1,ReviewedBy=actor,ReviewNote=note,ReviewedAtUtc=DateTimeOffset.UtcNow};
        await ShopAuditWriter.WriteAsync(db,tx,CorrectionEntity,key,input.Approve?"Approve":"Reject",actor,before,after,ct);
        await CommitCorrectionAsync(db,tx,actor,input.Approve?"Approve":"Reject",after,control,ct);return after;
    }
    internal static async Task<ShopVoucherCorrection> PostCorrectionAsync(NpgsqlConnection db,Guid actor,Guid key,ShopVoucherCorrectionPost input,CancellationToken ct,IShopVoucherCorrectionControl? control=null)
    {
        await using var tx=await BeginCorrectionAsync(db,ct);
        var before=await ReadCorrectionAsync(db,tx,key,ct)??throw CorrectionConflict("更正申请不存在。");
        if(before.State=="Posted")
        {await tx.CommitAsync(ct);if(control is not null)await control.AuditAsync(db,null,actor,"Post",before,"Committed",ct);return before;}
        var self=before.ReviewMode=="OwnerSelf";
        if(self)
        {
            if(control is null||await ShopStaffAuthorization.GetRoleAsync(db,actor,ct,tx:tx)!="Owner")
                throw new ShopOperationException("仅店主可确认自主更正，且必须接入平台留痕。",403,"forbidden");
            var policy=await control.PolicyAsync(db,tx,ct);
            if(policy.HasAccountant||policy.HasAdvisorService)throw CorrectionConflict("本店已配置会计或顾问，请退回原申请并重新按独立复核流程提交。");
        }
        if(before.Version!=input.Version||(self?before.State!="AwaitingOwner":before.State!="Approved"||before.ReviewedBy is null||before.ReviewedBy==before.SubmittedBy))
            throw CorrectionConflict("须先完成独立复核，再由店主确认入账。");
        var original=await CheckCorrectionOriginalAsync(db,tx,before.OriginalVoucherKey,ct);
        if(OriginalCorrectionHash(original)!=before.OriginalHash)throw CorrectionConflict("原凭证已变化，不能沿用旧审批。");
        await CheckCorrectionLinesAsync(db,tx,before.Lines,ct);
        var period=await CorrectionPeriodAsync(db,tx,before.PostingDate,ct);
        var memo=$"原凭证 {before.OriginalVoucherNumber}；申请 {key:D}；{before.Reason}";
        if(memo.Length>500)memo=memo[..500];
        var draft=await InsertAsync(db,tx,actor,period,before.PostingDate,"AccountCorrection",before.OriginalVoucherKey,
            before.CorrectionKey,before.RequestHash,before.Lines,memo,null,ct);
        var posted=await MarkPostedAsync(db,tx,actor,period,draft,ct);
        var after=before with {State="Posted",Version=before.Version+1,ResultVoucherKey=posted.Header.VoucherKey};
        await ShopAuditWriter.WriteAsync(db,tx,CorrectionEntity,key,"Post",actor,before,after,ct);
        await CommitCorrectionAsync(db,tx,actor,"Post",after,control,ct);return after;
    }
}

// Implemented by the platform; absence keeps legacy independent review and disables self-confirmation.
public interface IShopVoucherCorrectionControl
{
    Task<ShopVoucherCorrectionPolicy> PolicyAsync(Npgsql.NpgsqlConnection db,Npgsql.NpgsqlTransaction? tx,CancellationToken ct);
    Task AuditAsync(Npgsql.NpgsqlConnection db,Npgsql.NpgsqlTransaction? tx,Guid actor,string action,ShopVoucherCorrection item,string phase,CancellationToken ct);
}
