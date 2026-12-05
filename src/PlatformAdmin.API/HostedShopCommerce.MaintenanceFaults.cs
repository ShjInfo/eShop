using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record MaintenanceFaultInput(Guid FaultKey,string Equipment,string Description);
internal sealed record MaintenanceFaultResponse(string ResponseKind,string Response,DateTimeOffset? ScheduledVisitAt=null);
internal sealed record MaintenanceFaultView(Guid FaultKey,Guid ReportedBy,string Equipment,string Description,DateTime OpenedAt,DateTime DueAt,
    Guid? RespondedBy,DateTime? RespondedAt,string? Response,string? ResponseKind,DateTime? ScheduledVisitAt,DateTime? OverdueRecordedAt)
{
    public string Status { get; init; }="";
    public long ElapsedSeconds { get; init; }
    public long OverdueSeconds { get; init; }
}

public sealed partial class HostedShopCommerce
{
    internal async Task<MaintenanceFaultView> ReportMaintenanceFaultAsync(Guid key,Guid buyer,MaintenanceFaultInput input,
        DateTimeOffset now,CancellationToken ct)
    {
        if(input.FaultKey==Guid.Empty) throw new ShopRegistrationException("请提供故障报障编号。",400);
        var equipment=CleaningText(input.Equipment,200);
        var description=CleaningText(input.Description,600);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await MaintenanceFaultOrderAsync(db,tx,key,buyer,worker:false,ct);
        var result=await FindMaintenanceFaultAsync(db,tx,order.Id,input.FaultKey,now,ct);
        if(result is not null)
        {
            if(result.Equipment!=equipment || result.Description!=description)
                throw OccasionConflict("报障编号已使用，请查看原报障记录。");
            await tx.CommitAsync(ct);
            return result;
        }

        var terms=await ReadMaintenanceQuoteTermsAsync(db,tx,order.QuoteKey,ct);
        if(terms is null || now.UtcDateTime<terms.PeriodStart || now.UtcDateTime>=order.DueAt || order.State!="Open")
            throw OccasionConflict("仅可在已约定故障响应时限的有效服务月内报障。");
        if(!await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT OrderStatus=2 AND PaymentStatus=2 AND ConfirmedPaidAmount=PayableAmount
                AND ConfirmedPaidAmount>0 AND RefundedAmount=0 FROM dbo.ShopOrder WHERE Id=@Id
            """,new{order.Id},tx,cancellationToken:ct)))
            throw OccasionConflict("本服务月费用尚未确认到账。");
        if(terms.ResponseHours>(DateTimeOffset.MaxValue-now).TotalHours)
            throw OccasionConflict("故障响应时限超出可记录范围。");

        var due=now.AddHours(terms.ResponseHours).UtcDateTime;
        if(await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionMaintenanceFault(FaultKey,OrderId,ReportedBy,Equipment,Description,OpenedAt,DueAt)
            VALUES(@FaultKey,@Id,@buyer,@equipment,@description,@at,@due) ON CONFLICT DO NOTHING
            """,new{input.FaultKey,order.Id,buyer,equipment,description,at=now.UtcDateTime,due},tx,cancellationToken:ct))!=1)
            throw OccasionConflict("报障编号已使用，请查看原报障记录。");

        result=await FindMaintenanceFaultAsync(db,tx,order.Id,input.FaultKey,now,ct) ?? throw OccasionMissing();
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ReportMaintenanceFault",buyer,null,result,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<MaintenanceFaultView> ReadMaintenanceFaultAsync(Guid key,Guid faultKey,Guid actor,bool worker,
        DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await MaintenanceFaultOrderAsync(db,tx,key,actor,worker,ct,lockRow:false);
        var result=await FindMaintenanceFaultAsync(db,tx,order.Id,faultKey,now,ct) ?? throw OccasionMissing();
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<MaintenanceFaultView> RespondMaintenanceFaultAsync(Guid key,Guid faultKey,Guid worker,
        MaintenanceFaultResponse input,DateTimeOffset now,CancellationToken ct)
    {
        var response=CleaningText(input.Response,600);
        if(input.ResponseKind is not ("RemoteGuidance" or "Dispatch") ||
            (input.ResponseKind=="Dispatch")!=input.ScheduledVisitAt.HasValue)
            throw new ShopRegistrationException("首次响应须提交远程处置指引，或提供安排上门的时间和说明。",400);
        var visit=input.ScheduledVisitAt?.UtcDateTime;
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await MaintenanceFaultOrderAsync(db,tx,key,worker,worker:true,ct);
        var current=await FindMaintenanceFaultAsync(db,tx,order.Id,faultKey,now,ct) ?? throw OccasionMissing();
        if(current.RespondedAt.HasValue)
        {
            if(current.RespondedBy!=worker || current.Response!=response || current.ResponseKind!=input.ResponseKind || current.ScheduledVisitAt!=visit)
                throw OccasionConflict("首次响应已记录，请查看原响应凭据。");
            await tx.CommitAsync(ct);
            return current;
        }
        var at=now.UtcDateTime;
        if(visit.HasValue && visit.Value<at) throw OccasionConflict("上门安排时间不能早于本次响应。");
        if(at<current.OpenedAt || (current.OverdueRecordedAt.HasValue && at<current.OverdueRecordedAt.Value))
            throw OccasionConflict("当前服务时间早于已记录的报障或超时，请核对系统时间。");
        var changed=await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.OccasionMaintenanceFault SET RespondedBy=@worker,RespondedAt=@at,Response=@response,ResponseKind=@ResponseKind,ScheduledVisitAt=@visit,
                OverdueRecordedAt=CASE WHEN @at>DueAt THEN coalesce(OverdueRecordedAt,@at) END
            WHERE FaultKey=@faultKey AND OrderId=@Id AND RespondedAt IS NULL
                AND (OverdueRecordedAt IS NULL OR OverdueRecordedAt<=@at)
            """,new{order.Id,faultKey,worker,at,response,input.ResponseKind,visit},tx,cancellationToken:ct));
        if(changed!=1) throw OccasionConflict("故障计时已更新，请重新核对。");
        var result=await FindMaintenanceFaultAsync(db,tx,order.Id,faultKey,now,ct) ?? throw OccasionMissing();
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"RespondMaintenanceFault",worker,null,result,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static Task<int> MarkOverdueMaintenanceFaultsAsync(NpgsqlConnection db,DateTimeOffset now,CancellationToken ct)=>
        db.ExecuteAsync(new CommandDefinition("""
            WITH overdue AS (
                SELECT FaultKey FROM dbo.OccasionMaintenanceFault
                WHERE RespondedAt IS NULL AND OverdueRecordedAt IS NULL AND DueAt<@at
                ORDER BY DueAt,FaultKey LIMIT 32 FOR UPDATE SKIP LOCKED
            )
            UPDATE dbo.OccasionMaintenanceFault f SET OverdueRecordedAt=@at
            FROM overdue o WHERE f.FaultKey=o.FaultKey
            """,new{at=now.UtcDateTime},cancellationToken:ct));

    private static async Task<OccasionOrderCore> MaintenanceFaultOrderAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        Guid key,Guid actor,bool worker,CancellationToken ct,bool lockRow=true)
    {
        var parties=await DisputeOrderAsync(db,tx,key,worker?null:actor,ct,lockRow);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        if(order.Category!="S26" || !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT ParentItemId IS NULL FROM dbo.OccasionQuote WHERE QuoteKey=@QuoteKey
            """,new{order.QuoteKey},tx,cancellationToken:ct)))
            throw OccasionMissing();
        if(worker)
        {
            if(!await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.OccasionOrderLine WHERE OrderId=@Id AND CurrentWorker=@actor)
                """,new{order.Id,actor},tx,cancellationToken:ct)))
                throw OccasionMissing();
            await RequireCrewWorkerAsync(db,tx,actor,parties.Owner,ct);
        }
        return order;
    }

    private static async Task<MaintenanceFaultView?> FindMaintenanceFaultAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        long orderId,Guid faultKey,DateTimeOffset now,CancellationToken ct)
    {
        var row=await db.QuerySingleOrDefaultAsync<MaintenanceFaultView>(new CommandDefinition("""
            SELECT FaultKey,ReportedBy,Equipment,Description,OpenedAt,DueAt,RespondedBy,RespondedAt,Response,ResponseKind,ScheduledVisitAt,OverdueRecordedAt
            FROM dbo.OccasionMaintenanceFault WHERE OrderId=@orderId AND FaultKey=@faultKey
            """,new{orderId,faultKey},tx,cancellationToken:ct));
        return row is null ? null : MaintenanceFaultAt(row,now);
    }

    private static MaintenanceFaultView MaintenanceFaultAt(MaintenanceFaultView row,DateTimeOffset now)
    {
        var end=row.RespondedAt??now.UtcDateTime;
        var late=row.OverdueRecordedAt.HasValue || end>row.DueAt;
        var status=row.RespondedAt.HasValue
            ? late?"RespondedLate":"RespondedOnTime"
            : late?"Overdue":"AwaitingResponse";
        return row with{Status=status,ElapsedSeconds=(long)Math.Max(0,(end-row.OpenedAt).TotalSeconds),
            OverdueSeconds=(long)Math.Max(0,(end-row.DueAt).TotalSeconds)};
    }
}
