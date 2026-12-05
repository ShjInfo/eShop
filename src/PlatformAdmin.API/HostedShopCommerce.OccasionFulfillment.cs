using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record OccasionSubstitutionInput(Guid ChangeKey,Guid Worker,string Terms);
internal sealed record OccasionSubstitutionDecision(bool Accepted);
internal sealed record OccasionProofInput(Guid ProofKey,int UnitsDelivered,string Evidence,bool? RentalReturned,
    string? ReceiptReference=null,string? IncidentNote=null,Guid? InspectionPhotoKey=null);
internal sealed record OccasionProofAcceptance(Guid ProofKey);
internal sealed record OccasionReview(Guid[] Retain,string Reason,Guid[]? CheckedTransfers=null);
internal sealed record OccasionOrderView(Guid OrderKey,Guid QuoteKey,string Category,DateTime DueAt,string State,bool Disputed,OccasionOrderLine[] Lines);
internal sealed record OccasionOrderLine(long OrderItemId,Guid LineKey,string Kind,Guid CurrentWorker,string CurrentTerms,
    DateTime StartsAt,DateTime EndsAt,int Units,decimal UnitPrice,string? MaterialDisposition,Guid? ProofKey,int? UnitsDelivered,DateTime? AcceptedAt);
internal sealed record OccasionSettlement(decimal RecognizedAmount,decimal ApprovedRefund,Guid? RefundKey,DateTime? AppliedAt)
{
    public decimal RefundedAmount=>AppliedAt.HasValue?ApprovedRefund:0;
}

public sealed partial class HostedShopCommerce
{
    internal async Task<OccasionOrderView> ReadOccasionOrderAsync(Guid key,Guid actor,CancellationToken ct,bool review=false)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(review?System.Data.IsolationLevel.ReadCommitted:System.Data.IsolationLevel.RepeatableRead,ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        await RequireOccasionReadAsync(db,tx,key,order.Buyer,actor,review,ct);
        var result=new OccasionOrderView(key,order.QuoteKey,order.Category,order.DueAt,order.State,await EventDisputedAsync(db,tx,order.Id,ct),
            await ReadOccasionOrderLinesAsync(db,tx,order.Id,ct));
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<Guid> ProposeOccasionSubstituteAsync(Guid key,Guid lineKey,Guid seller,OccasionSubstitutionInput input,
        DateTimeOffset now,CancellationToken ct)
    {
        if(input.ChangeKey==Guid.Empty || input.Worker==Guid.Empty) throw new ShopRegistrationException("请指定替换人员和服务内容。",400);
        var terms=CleaningText(input.Terms,500);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,null,ct);
        var line=await RequiredOccasionLineAsync(db,tx,order.Id,lineKey,ct);
        if(input.Worker==order.Buyer || order.Buyer==seller || order.Category is not ("S15" or "S16")
            || line.StartsAt<=now.UtcDateTime || line.ProofKey.HasValue || await EventDisputedAsync(db,tx,order.Id,ct))
            throw OccasionConflict("替换须在原定服务开始前由商家向客户提出。");
        await RequireCrewWorkerAsync(db,tx,input.Worker,await CrewOwnerAsync(db,tx,ct),ct);
        var inserted=await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionSubstitution(ChangeKey,OrderItemId,Worker,Terms,ProposedBy)
            VALUES(@ChangeKey,@OrderItemId,@Worker,@terms,@seller) ON CONFLICT DO NOTHING
            """,new{input.ChangeKey,line.OrderItemId,input.Worker,terms,seller},tx,cancellationToken:ct));
        if(inserted!=1) throw OccasionConflict("当前明细已有待确认的更换安排。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ProposeOccasionSubstitute",seller,null,
            new{lineKey,input.ChangeKey,input.Worker,terms},ct);
        await tx.CommitAsync(ct);
        return input.ChangeKey;
    }

    internal async Task<OccasionSubstitutionView> ReadOccasionSubstituteAsync(Guid key,Guid changeKey,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        if(order.Buyer!=buyer) throw OccasionMissing();
        var change=await ReadOccasionSubstitutionCoreAsync(db,tx,order.Id,changeKey,ct);
        await tx.CommitAsync(ct);
        return change;
    }

    internal async Task<Guid> DecideOccasionSubstituteAsync(Guid key,Guid changeKey,Guid buyer,OccasionSubstitutionDecision input,
        DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,buyer,ct);
        var change=await ReadOccasionSubstitutionCoreAsync(db,tx,order.Id,changeKey,ct);
        var line=await RequiredOccasionLineAsync(db,tx,order.Id,change.LineKey,ct);
        if(line.StartsAt<=now.UtcDateTime || line.ProofKey.HasValue || change.Accepted.HasValue || await EventDisputedAsync(db,tx,order.Id,ct))
            throw OccasionConflict("该替换已处理或超过确认时间。");
        if(input.Accepted)
        {
            await RequireCrewWorkerAsync(db,tx,change.Worker,await CrewOwnerAsync(db,tx,ct),ct);
            await RequireWorkerSlotAsync(db,tx,change.Worker,line.StartsAt,line.EndsAt,null,ct,excludedOccasionLine:line.OrderItemId);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.OccasionOrderLine SET CurrentWorker=@Worker,CurrentTerms=@Terms WHERE OrderItemId=@OrderItemId
                """,new{change.Worker,change.Terms,line.OrderItemId},tx,cancellationToken:ct));
        }
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.OccasionSubstitution SET Accepted=@Accepted,ResolvedAt=clock_timestamp() WHERE ChangeKey=@changeKey
            """,new{input.Accepted,changeKey},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"DecideOccasionSubstitute",buyer,null,
            new{changeKey,input.Accepted},ct);
        await tx.CommitAsync(ct);
        return changeKey;
    }

    internal async Task<Guid> ReportOccasionProofAsync(Guid key,Guid lineKey,Guid worker,OccasionProofInput input,
        DateTimeOffset now,CancellationToken ct)
    {
        var evidence=CleaningText(input.Evidence,1400);
        if(input.ProofKey==Guid.Empty || input.UnitsDelivered<=0) throw new ShopRegistrationException("请填写实际交付数量和凭据。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,null,ct);
        var line=await RequiredOccasionLineAsync(db,tx,order.Id,lineKey,ct);
        if(worker!=line.CurrentWorker) throw OccasionMissing();
        if(order.Category=="S27" || IsPreparedFood(order.Category)) throw OccasionConflict("请使用本单的专用履约入口。");
        var receipt=order.Category=="S20" && !string.IsNullOrWhiteSpace(input.ReceiptReference)
            ?CleaningText(input.ReceiptReference,120):null;
        if(order.Category=="S20" && receipt is null)
            throw OccasionConflict("递交完成须提供本单的受理回执。");
        var handoff=IsSampleService(order.Category)?await ReadSampleHandoffAsync(db,tx,line.OrderItemId,ct):null;
        if(IsSampleService(order.Category) && (IsOccasionSupplementLine(line.Kind) || handoff is not {ConfirmedAt:not null,WorkKey:not null}))
            throw OccasionConflict("请先完成该件确认交接和作业，追加项目随原明细一同交付。");
        if(order.Category=="S20" && await DelegationDeadlineAsync(db,tx,order,ct) is not null
            && (!Guid.TryParse(receipt,out var receiptKey) || !await HasDelegationFileAsync(db,tx,order.Id,"receipt",receiptKey,ct)))
            throw OccasionConflict("递交完成须关联本单已上传的受理回执文件。");
        if(order.Category=="S23")
            await RequireInspectionPhotoAsync(db,tx,order.QuoteKey,line.OrderItemId,input.InspectionPhotoKey,ct);
        else if(input.InspectionPhotoKey.HasValue)
            throw new ShopRegistrationException("巡检照片仅可用于门店巡检点位。",400);
        if(order.Category is "S21" or "S24" && now.UtcDateTime<handoff!.HandoffAt+(line.EndsAt-line.StartsAt))
            throw OccasionConflict("到访时长未达到成交约定。");
        var incident=order.Category=="S21" && !string.IsNullOrWhiteSpace(input.IncidentNote)
            ?CleaningText(input.IncidentNote,800):null;
        await RequireCrewWorkerAsync(db,tx,worker,await CrewOwnerAsync(db,tx,ct),ct);
        var elapsed=(now.UtcDateTime-line.StartsAt).TotalMinutes;
        if(now.UtcDateTime<line.StartsAt || now.UtcDateTime>order.DueAt || input.UnitsDelivered>line.Units
            || line.Kind=="Coverage" && input.UnitsDelivered>elapsed
            || line.MaterialDisposition=="Rental" && input.RentalReturned!=true
            || line.MaterialDisposition!="Rental" && input.RentalReturned is not null
            || line.ProofKey.HasValue || await EventDisputedAsync(db,tx,order.Id,ct))
            throw OccasionConflict("凭据时间、实交数量或材料归还记录不符合确认的服务明细。");
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.OccasionOrderLine SET ProofKey=@ProofKey,UnitsDelivered=@UnitsDelivered,Evidence=@evidence,ReceiptReference=@receipt,IncidentNote=@incident,
                RecordedAt=clock_timestamp(),ReportedBy=@worker WHERE OrderItemId=@OrderItemId
            """,new{line.OrderItemId,input.ProofKey,input.UnitsDelivered,evidence,worker,receipt,incident},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ReportOccasionProof",worker,null,
            new{lineKey,input.ProofKey,input.UnitsDelivered,input.RentalReturned,receipt,hasIncident=incident is not null},ct);
        await tx.CommitAsync(ct);
        return input.ProofKey;
    }

    internal async Task<OccasionProofInput> ReadOccasionProofAsync(Guid key,Guid lineKey,Guid actor,CancellationToken ct,bool review=false)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(review?System.Data.IsolationLevel.ReadCommitted:System.Data.IsolationLevel.RepeatableRead,ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        await RequireOccasionReadAsync(db,tx,key,order.Buyer,actor,review,ct);
        var result=await db.QuerySingleOrDefaultAsync<OccasionProofInput>(new CommandDefinition("""
            SELECT l.ProofKey,l.UnitsDelivered,l.Evidence,CASE WHEN q.MaterialDisposition='Rental' THEN true ELSE NULL END AS RentalReturned,
                l.ReceiptReference,l.IncidentNote,p.PhotoKey AS InspectionPhotoKey
            FROM dbo.OccasionOrderLine l JOIN dbo.OccasionQuoteLine q ON q.LineKey=l.LineKey
            LEFT JOIN dbo.OccasionInspectionPhoto p ON p.OrderItemId=l.OrderItemId
            WHERE l.OrderId=@Id AND l.LineKey=@lineKey AND l.ProofKey IS NOT NULL
            """,new{order.Id,lineKey},tx,cancellationToken:ct)) ?? throw OccasionMissing();
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<Guid> AcceptOccasionProofAsync(Guid key,Guid lineKey,Guid buyer,OccasionProofAcceptance input,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,buyer,ct);
        var line=await RequiredOccasionLineAsync(db,tx,order.Id,lineKey,ct);
        if(line.ProofKey!=input.ProofKey || await EventDisputedAsync(db,tx,order.Id,ct))
            throw OccasionConflict("须确认本明细的现有履约凭据，争议期间暂停验收。");
        if(line.AcceptedAt is null)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.OccasionOrderLine SET AcceptedAt=clock_timestamp() WHERE OrderItemId=@OrderItemId
                """,new{line.OrderItemId},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"AcceptOccasionProof",buyer,null,
                new{lineKey,input.ProofKey,line.UnitsDelivered},ct);
            if(order.Category!="S27" && SettlesSampleLines(order.Category))
                await PostSampleLineAsync(db,tx,order,key,line,buyer,ct,settleSupplement:order.Category!="S26");
        }
        await tx.CommitAsync(ct);
        return input.ProofKey;
    }

    private static async Task RequireOccasionReadAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,Guid buyer,Guid actor,bool review,CancellationToken ct)
    {
        if(review)
        {
            await RequireIndependentReviewerAsync(db,tx,await DisputeOrderAsync(db,tx,key,null,ct),actor,ct);
            await RequiredDisputeAsync(db,tx,key,null,ct);
        }
        else if(buyer!=actor) throw OccasionMissing();
    }

    private static async Task<OccasionOrderCore> LockOccasionOrderAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,Guid? buyer,CancellationToken ct)
    {
        var paid=await DisputeOrderAsync(db,tx,key,buyer,ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        if(order.State!="Open" || paid.ConfirmedPaidAmount<=0) throw OccasionConflict("服务尚未付清或已进入结算。");
        return order;
    }

    private static async Task<OccasionOrderCore> ReadOccasionOrderCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<OccasionOrderCore>(new CommandDefinition("""
            SELECT o.Id,r.QuoteKey,q.Category,q.Buyer,coalesce(r.PickupDueAt,q.DueAt) AS DueAt,r.State
            FROM dbo.ShopOrder o JOIN dbo.OccasionOrder r ON r.OrderId=o.Id JOIN dbo.OccasionQuote q ON q.QuoteKey=r.QuoteKey
            WHERE o.ShopOrderKey=@key
            """,new{key},tx,cancellationToken:ct)) ?? throw OccasionMissing();

    private static async Task<OccasionOrderLine[]> ReadOccasionOrderLinesAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,CancellationToken ct)=>
        (await db.QueryAsync<OccasionOrderLine>(new CommandDefinition("""
            SELECT l.OrderItemId,l.LineKey,q.Kind,l.CurrentWorker,l.CurrentTerms,l.StartsAt,l.EndsAt,q.Units,q.UnitPrice,
                q.MaterialDisposition,l.ProofKey,l.UnitsDelivered,l.AcceptedAt
            FROM dbo.OccasionOrderLine l JOIN dbo.OccasionQuoteLine q ON q.LineKey=l.LineKey WHERE l.OrderId=@id
            ORDER BY l.StartsAt,l.LineKey
            """,new{id},tx,cancellationToken:ct))).ToArray();

    private static async Task<OccasionOrderLine> RequiredOccasionLineAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        long id,Guid key,CancellationToken ct)=>
        (await ReadOccasionOrderLinesAsync(db,tx,id,ct)).SingleOrDefault(line=>line.LineKey==key) ?? throw OccasionMissing();

    private static async Task<OccasionSubstitutionView> ReadOccasionSubstitutionCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        long id,Guid key,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<OccasionSubstitutionView>(new CommandDefinition("""
            SELECT s.ChangeKey,l.LineKey,s.Worker,s.Terms,s.Accepted FROM dbo.OccasionSubstitution s
            JOIN dbo.OccasionOrderLine l ON l.OrderItemId=s.OrderItemId WHERE l.OrderId=@id AND s.ChangeKey=@key
            """,new{id,key},tx,cancellationToken:ct)) ?? throw OccasionMissing();

    internal sealed record OccasionSubstitutionView(Guid ChangeKey,Guid LineKey,Guid Worker,string Terms,bool? Accepted);
    private sealed record OccasionOrderCore(long Id,Guid QuoteKey,string Category,Guid Buyer,DateTime DueAt,string State);
}
