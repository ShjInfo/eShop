using Dapper;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    internal async Task<OrderAfterSaleView> ReadAfterSaleAsync(Guid key, Guid actor, OrderAfterSaleRole role,
        DateTimeOffset now, bool includeDocuments, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        if (includeDocuments && await FindDocumentOrderAsync(db,tx,key,ct) is { } document)
        {
            var result=await ReadTranscriptAfterSaleAsync(db,tx,key,actor,role,now,document,ct);
            await tx.CommitAsync(ct);
            return result;
        }
        if(await ReadInspectionAfterSaleAsync(db,tx,key,actor,role,ct) is { } inspectionView)
        {
            await tx.CommitAsync(ct);
            return inspectionView;
        }
        var order = await ReadOccasionOrderCoreAsync(db, tx, key, ct);
        if (!OrderAfterSale.Supports(order.Category) || role == OrderAfterSaleRole.Buyer && order.Buyer != actor)
            throw OccasionMissing();
        var boarding=order.Category=="S27";
        var dispute = await ReadDisputeViewAsync(db, tx, key, null, ct);
        if (role != OrderAfterSaleRole.Buyer && dispute is null && !(order.Category is ("S24" or "S26") && role==OrderAfterSaleRole.Merchant))
            throw OccasionMissing();
        AfterSaleGardenTermination? termination = null;
        if (order.Category=="S24" && role!=OrderAfterSaleRole.Reviewer)
        {
            if (role==OrderAfterSaleRole.Merchant && actor!=await CrewOwnerAsync(db,tx,ct)) throw OccasionMissing();
            termination=await GardenTerminationWorkspaceAsync(db,tx,order,actor,role,now,ct);
        }
        if (role == OrderAfterSaleRole.Reviewer)
            await RequireIndependentReviewerAsync(db, tx, await DisputeOrderAsync(db, tx, key, null, ct, lockRow:false), actor, ct);

        var funds = await db.QuerySingleAsync<AfterSaleFunds>(new CommandDefinition("""
            SELECT o.OrderNumber,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Prepaid,
                q.BoardingPhotoRequired,q.ParentItemId IS NOT NULL AS IsSupplement
            FROM dbo.ShopOrder o JOIN dbo.OccasionQuote q ON q.QuoteKey=@QuoteKey
            WHERE o.Id=@Id
            """, new { order.Id, order.QuoteKey }, tx, cancellationToken: ct));
        if (funds.IsSupplement) throw OccasionMissing();
        var maintenance=order.Category=="S26" && role!=OrderAfterSaleRole.Reviewer
            ? await ReadMaintenanceWorkspaceAsync(db,tx,order,actor,role,now,funds.Paid,ct) : null;
        var cleaning=order.Category=="S19";
        var laundry=order.Category=="S29";
        var handoffService=order.Category is "S30" or "S31" or "S32";
        var cleaningSupplementPaid=0m;
        var laundrySupplementPaid=0m;
        var laundrySupplementFrozen=0m;
        bool? delegationReceipt = order.Category=="S20" ? await HasDelegationSettlementReceiptAsync(db,tx,order,ct) : null;
        if (delegationReceipt.HasValue || cleaning || laundry)
        {
            var extras = await db.QuerySingleAsync<(decimal Paid, decimal Prepaid)>(new CommandDefinition("""
                SELECT coalesce(sum(o.ConfirmedPaidAmount),0),coalesce(sum(o.PrepaidAmount),0)
                FROM dbo.OccasionOrderLine l JOIN dbo.OccasionQuote q ON q.ParentItemId=l.OrderItemId
                JOIN dbo.OccasionOrder e ON e.QuoteKey=q.QuoteKey JOIN dbo.ShopOrder o ON o.Id=e.OrderId
                WHERE l.OrderId=@Id
                """,new{order.Id},tx,cancellationToken:ct));
            funds=funds with { Paid=funds.Paid+extras.Paid,Prepaid=funds.Prepaid+extras.Prepaid };
            if(cleaning) cleaningSupplementPaid=extras.Paid;
            if(laundry)
            {
                laundrySupplementPaid=extras.Paid;
                if(dispute is not null and not { State:"closed" }) laundrySupplementFrozen=extras.Prepaid;
            }
        }
        var refunds = dispute?.ApprovedRefund is >0
            ? (await db.QueryAsync<AfterSaleRefundRow>(new CommandDefinition("""
                SELECT RefundKey,Amount,AppliedAt,(OrderId<>@orderId) AS IsSupplement FROM dbo.OccasionRefund WHERE DisputeId=@Id
                ORDER BY (OrderId<>@orderId),OrderId
                """,new{dispute.Id,orderId=order.Id},tx,cancellationToken:ct))).ToArray() : [];
        var refundKey=dispute?.RefundKey ?? refunds.FirstOrDefault()?.RefundKey;
        DateTimeOffset? refundedAt=refunds.Length>0 && refunds.All(row=>row.AppliedAt.HasValue)
            && refunds.Sum(row=>row.Amount)==dispute?.ApprovedRefund ? refunds.Max(row=>row.AppliedAt) : null;
        var custody = boarding && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.OccasionBoardingCustody WHERE OrderId=@Id)
            """, new { order.Id }, tx, cancellationToken: ct))
            ? await ReadBoardingCustodyCoreAsync(db, tx, order.Id, ct) : null;
        if (role == OrderAfterSaleRole.Reviewer && custody?.ReturnConfirmedBy == actor)
            throw new ShopRegistrationException("归还签收人不能复核本单。",403);
        var photos = new List<AfterSalePhoto>(2);
        if (custody is { HasIntakePhoto: true, IntakeKey: { } intake }) photos.Add(new(intake, "接管原状照片"));
        if (custody is { HasReturnPhoto: true, ReturnKey: { } returned }) photos.Add(new(returned, "归还照片"));
        var lines = Array.Empty<AfterSaleLine>();
        var pickup=order.Category is "G08" or "G09" or "G10" or "G11";
        var dumpling=order.Category=="G11";
        var handoff=order.Category is "G10" or "G11" ? await ReadHotDishCoreAsync(db,tx,order.Id,ct) : null;
        var inspection=order.Category=="S23";
        var garden=order.Category=="S24";
        var scheduledVisits=garden || order.Category=="S26";
        AfterSaleFoodHandoff? foodHandoff=null;
        var verifiedFoodDispute=false;
        if (role == OrderAfterSaleRole.Reviewer || scheduledVisits || cleaning || laundry || pickup || handoffService)
        {
            if (inspection) photos.AddRange(await ReadInspectionReviewPhotosAsync(db,tx,order.Id,ct));
            var posted = boarding ? await ReadPostedBoardingItemsAsync(db, tx, order.Id, ct) : [];
            var allocations = (await db.QueryAsync<(long Id, decimal Amount)>(new CommandDefinition("""
                SELECT Id,NetPaidAllocation FROM dbo.ShopOrderItem WHERE ShopOrderId=@Id
                """, new { order.Id }, tx, cancellationToken: ct))).ToDictionary(row => row.Id, row => row.Amount);
            var originalVisits = scheduledVisits ? (await db.QueryAsync<Guid>(new CommandDefinition("""
                SELECT LineKey FROM dbo.OccasionQuoteLine WHERE QuoteKey=@QuoteKey ORDER BY StartsAt,LineKey
                """,new{order.QuoteKey},tx,cancellationToken:ct))).ToArray() : [];
            var originalLines=await ReadOccasionOrderLinesAsync(db,tx,order.Id,ct);
            var laundryHandoffs=laundry ? (await db.QueryAsync<LaundryHandoffRow>(new CommandDefinition("""
                SELECT h.OrderItemId,h.HandoffKey,h.Label,h.ConditionNote,h.ConfirmedAt IS NOT NULL AS Confirmed
                FROM dbo.OccasionServiceHandoff h JOIN dbo.OccasionOrderLine l ON l.OrderItemId=h.OrderItemId
                WHERE l.OrderId=@Id
                """,new{order.Id},tx,cancellationToken:ct))).ToDictionary(row=>row.OrderItemId,
                    row=>new AfterSaleLaundryHandoff(row.HandoffKey,row.Label,row.ConditionNote,row.Confirmed)) : null;
            IEnumerable<OccasionOrderLine> orderLines=originalLines;
            var ordered=dumpling?handoff?.OrderedServing:handoff?.OrderedPackaging;
            var actual=dumpling?handoff?.ActualServing:handoff?.ActualPackaging;
            if(handoff is not null && ordered is not null)
            {
                var canConfirm=role==OrderAfterSaleRole.Buyer && order.State=="Open" && funds.Paid>0 &&
                    (dispute is null or {Decision:null}) && originalLines.Length>0 && now.UtcDateTime>=originalLines[0].StartsAt &&
                    handoff is { RefusedAt:null,PickedUpAt:null } && actual is not null;
                var canRefuse=canConfirm && actual!=ordered;
                var canConfirmShort=canConfirm && dispute is null && actual==ordered && now.UtcDateTime<order.DueAt &&
                    handoff.OfferedPieces is >0 && handoff.OfferedPieces<handoff.DumplingPieces;
                foodHandoff=new(ordered,actual,handoff.RefusedAt,canRefuse?handoff.ReadyKey:null,
                    handoff.DumplingPieces,handoff.OfferedPieces,dumpling?handoff.PickedUpQuantity:null,canConfirmShort?handoff.ReadyKey:null);
                verifiedFoodDispute=dumpling
                    ? originalLines.Any(line=>line.Kind=="DumplingTail") && (handoff.RefusedAt.HasValue ||
                        handoff.PickedUpAt.HasValue && handoff.OfferedPieces<handoff.DumplingPieces)
                    : handoff.RefusedAt.HasValue;
            }
            if(order.Category=="G09")
                orderLines=orderLines.OrderBy(line=>line.Kind switch { "RiceMain"=>0,"RiceStaple"=>1,"RiceSide"=>2,_=>3 });
            if(dumpling)
                orderLines=orderLines.OrderBy(line=>line.Kind=="DumplingTail");
            if(laundry)
                orderLines=orderLines.OrderBy(line=>line.CurrentTerms,StringComparer.Ordinal);
            lines = orderLines.Select(line => new AfterSaleLine(line.LineKey,
                scheduledVisits ? $"第 {Array.IndexOf(originalVisits,line.LineKey)+1} 次{(garden ? "养护" : "巡检")}" :
                    line.Kind=="RiceMeal" ? "整套米饭套餐" : line.CurrentTerms.Split('\n',2)[0],
                allocations[line.OrderItemId], line.AcceptedAt.HasValue,
                line.ProofKey.HasValue && delegationReceipt != false && (!boarding || custody?.ReturnOfferedAt is { } returnedAt && line.EndsAt <= returnedAt),
                boarding ? posted.Contains(line.OrderItemId) : line.AcceptedAt.HasValue,
                inspection || scheduledVisits || cleaning || laundry || pickup || handoffService ? line.AcceptedAt : null,
                inspection || scheduledVisits || cleaning || laundry || pickup || handoffService ? line.ProofKey : null,
                scheduledVisits ? line.StartsAt : null,Measurement:cleaning ? CleaningMeasurement(line) :
                    dumpling && line.Kind is ("DumplingPieces" or "DumplingTail") ? new(line.Units,line.UnitsDelivered??0,"个") :
                    order.Category=="S31" ? new(line.Units,line.UnitsDelivered??0,"份") : null,
                IsPickup:pickup,LaundryHandoff:laundryHandoffs?.GetValueOrDefault(line.OrderItemId))).ToArray();
            if (scheduledVisits)
            {
                var byKey=lines.ToDictionary(line=>line.Key);
                lines=originalVisits.Select(visit=>byKey[visit]).ToArray();
            }
            if(order.Category=="G08")
                lines=lines.OrderBy(line=>line.Label.Length).ThenBy(line=>line.Label,StringComparer.Ordinal).ToArray();
        }
        await tx.CommitAsync(ct);
        DateTimeOffset? reviewNotBefore = !boarding && !verifiedFoodDispute && role==OrderAfterSaleRole.Reviewer && dispute is { Decision: null }
            && funds.Prepaid>0 && now.UtcDateTime<order.DueAt ? order.DueAt : null;
        var canReview = role == OrderAfterSaleRole.Reviewer && dispute is { Decision: null }
            && (!boarding || custody?.ReturnConfirmedAt is not null) && reviewNotBefore is null
            && dispute.Evidence.Any(item => item.Party == "buyer") && dispute.Evidence.Any(item => item.Party == "merchant");
        return new(key, order.Category, funds.OrderNumber, funds.Paid, dispute is null or { State: "closed" } ? 0 : funds.Prepaid,
            dispute?.Id, dispute?.Reason, dispute?.Decision, dispute?.ApprovedRefund, refundKey, refundedAt,
            dispute?.State == "closed", role == OrderAfterSaleRole.Buyer && dispute is null && funds.Paid > 0 && order.State == "Open" &&
                foodHandoff is null or {RefusalKey:null,ShortPickupKey:null},
            canReview, role == OrderAfterSaleRole.Reviewer && refundedAt.HasValue && dispute?.State == "awaiting-refund",
            boarding && funds.BoardingPhotoRequired || inspection && photos.Count>0, dispute?.Evidence.Select(item => new AfterSaleEvidence(item.Party, item.Statement,
                item.CreatedOnUtc, item.PhotoTransferKey)).ToArray() ?? [], photos.ToArray(), lines, reviewNotBefore, delegationReceipt,
            refunds.Select(row=>new AfterSaleRefundReceipt(row.RefundKey,row.Amount,row.AppliedAt,row.IsSupplement)).ToArray(),
            garden && dispute is { Decision: null } && funds.Prepaid>0 && now.UtcDateTime>=order.DueAt,foodHandoff,cleaningSupplementPaid,
            laundrySupplementPaid,laundrySupplementFrozen,GardenTermination:termination,Maintenance:maintenance);
    }

    private static AfterSaleMeasurement CleaningMeasurement(OccasionOrderLine line)
    {
        var lockedTerms=line.CurrentTerms.Split('\n',2)[0];
        var unit=lockedTerms.EndsWith(" 平方米",StringComparison.Ordinal)?"平方米"
            : lockedTerms.EndsWith(" 区域",StringComparison.Ordinal)?"个区域":"台";
        return new(line.Units,line.UnitsDelivered??0,unit);
    }

    private static async Task<OrderAfterSaleView> ReadTranscriptAfterSaleAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,
        Guid actor,OrderAfterSaleRole role,DateTimeOffset now,DocumentOrder order,CancellationToken ct)
    {
        if(order.Category!="S22" || role==OrderAfterSaleRole.Buyer && actor!=order.Buyer) throw DocumentMissing();
        var dispute=await ReadDisputeViewAsync(db,tx,key,null,ct);
        if(role!=OrderAfterSaleRole.Buyer && dispute is null) throw DocumentMissing();
        if(role==OrderAfterSaleRole.Reviewer)
            await RequireIndependentReviewerAsync(db,tx,await DisputeOrderAsync(db,tx,key,null,ct,lockRow:false),actor,ct);
        var funds=await db.QuerySingleAsync<(string Number,decimal Paid,decimal Prepaid)>(new CommandDefinition("""
            SELECT OrderNumber,ConfirmedPaidAmount,PrepaidAmount FROM dbo.ShopOrder WHERE Id=@Id
            """,new{order.Id},tx,cancellationToken:ct));
        var allocations=(await db.QueryAsync<(Guid Line,decimal Amount)>(new CommandDefinition("""
            SELECT ProductKey,NetPaidAllocation FROM dbo.ShopOrderItem WHERE ShopOrderId=@Id
            """,new{order.Id},tx,cancellationToken:ct))).ToDictionary(row=>row.Line,row=>row.Amount);
        var segments=(await ReadDocumentLinesAsync(db,tx,order.Id,ct)).Select((line,index)=>new AfterSaleLine(line.LineKey,
            $"第 {index+1} 批转写（{TranscriptDuration(line.Units,line.Pricing=="BySecond")}）",allocations[line.LineKey],line.AcceptedKey.HasValue,
            line.AcceptedKey.HasValue,line.FinalDisposition=="Retained",line.AcceptedAt,line.AcceptedKey,
            DeliveryVersion:line.Version,RevisionRequested:line.RevisionRequested)).ToArray();
        AfterSaleTranscriptSource? source=null;
        if(role==OrderAfterSaleRole.Buyer)
        {
            var stored=await db.QuerySingleAsync<TranscriptSourceRow>(new CommandDefinition("""
                SELECT AudioSeconds,AudioMinutes,AccessUntil,SourcePurgedAt,RevokedAt IS NOT NULL AS WorkerAccessRevoked
                FROM dbo.DocumentServiceRequest WHERE RequestKey=@RequestKey
                """,new{order.RequestKey},tx,cancellationToken:ct));
            source=new(stored.AudioSeconds,stored.AudioMinutes,stored.AccessUntil,stored.SourcePurgedAt,
                now.UtcDateTime>=stored.AccessUntil,stored.WorkerAccessRevoked);
        }
        var refund=dispute?.ApprovedRefund is >0 ? await db.QuerySingleOrDefaultAsync<AfterSaleRefundRow>(new CommandDefinition("""
            SELECT RefundKey,Amount,AppliedAt,false AS IsSupplement FROM dbo.DocumentServiceRefund WHERE OrderId=@Id AND DisputeId=@disputeId
            """,new{order.Id,disputeId=dispute.Id},tx,cancellationToken:ct)) : null;
        DateTimeOffset? reviewNotBefore=role==OrderAfterSaleRole.Reviewer && dispute is {Decision:null} && funds.Prepaid>0
            && now.UtcDateTime<order.DueAt ? order.DueAt : null;
        var canReview=role==OrderAfterSaleRole.Reviewer && dispute is {Decision:null} && reviewNotBefore is null
            && dispute.Evidence.Any(item=>item.Party=="buyer") && dispute.Evidence.Any(item=>item.Party=="merchant");
        return new(key,order.Category,funds.Number,funds.Paid,dispute is null or {State:"closed"}?0:funds.Prepaid,
            dispute?.Id,dispute?.Reason,dispute?.Decision,dispute?.ApprovedRefund,refund?.RefundKey,refund?.AppliedAt,
            dispute?.State=="closed",role==OrderAfterSaleRole.Buyer && dispute is null && order.Paid && order.State=="InProgress",
            canReview,role==OrderAfterSaleRole.Reviewer && refund?.AppliedAt is not null && dispute?.State=="awaiting-refund",false,
            dispute?.Evidence.Select(item=>new AfterSaleEvidence(item.Party,item.Statement,item.CreatedOnUtc,null)).ToArray()??[],[],
            segments,reviewNotBefore,RefundReceipts:refund is null?[]:[new(refund.RefundKey,refund.Amount,refund.AppliedAt)],TranscriptSource:source);
    }

    private static async Task RequireBoardingReviewPhotosAsync(NpgsqlConnection db, NpgsqlTransaction tx, OccasionOrderCore order,
        Guid actor, Guid[]? checkedTransfers, CancellationToken ct)
    {
        var custody = await ReadBoardingCustodyCoreAsync(db, tx, order.Id, ct);
        if (custody.ReturnConfirmedBy == actor)
            throw new ShopRegistrationException("归还签收人不能复核本单。",403);
        var required = await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT BoardingPhotoRequired FROM dbo.OccasionQuote WHERE QuoteKey=@QuoteKey
            """,new { order.QuoteKey },tx,cancellationToken:ct));
        if (required && (custody is not { HasIntakePhoto: true, HasReturnPhoto: true, IntakeKey: { } intake, ReturnKey: { } returned }
            || checkedTransfers is not { Length: 2 } || !checkedTransfers.Contains(intake) || !checkedTransfers.Contains(returned)))
            throw OccasionConflict("请先核对本单接管及归还照片，再提交裁定。");
    }

    private sealed record TranscriptSourceRow(int? AudioSeconds,int? AudioMinutes,DateTime AccessUntil,DateTime? SourcePurgedAt,bool WorkerAccessRevoked);
    private sealed record AfterSaleFunds(string OrderNumber, decimal Paid, decimal Prepaid, bool BoardingPhotoRequired, bool IsSupplement);
    private sealed record AfterSaleRefundRow(Guid RefundKey,decimal Amount,DateTime? AppliedAt,bool IsSupplement);
    private sealed record LaundryHandoffRow(long OrderItemId,Guid HandoffKey,string Label,string ConditionNote,bool Confirmed);
}
