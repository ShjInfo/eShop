using System.Text.Json;
using Dapper;
using eShop.StoreCommerce;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record GardenTerminationProposal(Guid AgreementKey,string Reason,decimal ExpectedRefund);
internal sealed record GardenTerminationDecision(bool Accepted,decimal ExpectedRefund);
internal sealed record GardenTerminationSlot(Guid LineKey,DateTime StartsAt,DateTime EndsAt,decimal Allocation);
internal sealed record GardenTerminationPlan(GardenTerminationSlot[] Retained,GardenTerminationSlot[] Released);
internal sealed record GardenTerminationView(Guid AgreementKey,string Reason,Guid ProposedBy,DateTime ProposedAt,
    string Status,Guid? DecidedBy,DateTime? DecidedAt,decimal RefundAmount,GardenTerminationPlan Plan,Guid? RefundKey,DateTime? RefundedAt);

public sealed partial class HostedShopCommerce
{
    internal async Task<GardenTerminationView> ProposeGardenTerminationAsync(Guid key,Guid owner,GardenTerminationProposal input,
        DateTimeOffset now,CancellationToken ct)
    {
        if(input.AgreementKey==Guid.Empty) throw new ShopRegistrationException("请提供提前解约编号。",400);
        var reason=CleaningText(input.Reason,500);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await GardenTerminationOrderAsync(db,tx,key,owner,merchant:true,ct);
        var existing=await FindGardenTerminationAsync(db,tx,order.Id,input.AgreementKey,ct);
        if(existing is not null)
        {
            if(existing.ProposedBy!=owner || existing.Reason!=reason || existing.RefundAmount!=input.ExpectedRefund)
                throw OccasionConflict("解约编号已用于其他约定，请查看原记录。");
            await tx.CommitAsync(ct);
            return existing;
        }

        var plan=await CurrentGardenTerminationPlanAsync(db,tx,order,now,ct);
        var refund=plan.Released.Sum(slot=>slot.Allocation);
        if(refund!=input.ExpectedRefund) throw OccasionConflict("请核对剩余档期的原成交分摊及应退金额。");
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.OccasionGardenTermination SET Status='Superseded',DecidedBy=@owner,DecidedAt=@at
            WHERE OrderId=@Id AND Status='Pending'
            """,new{order.Id,owner,at=now.UtcDateTime},tx,cancellationToken:ct));
        if(await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionGardenTermination(AgreementKey,OrderId,Reason,ProposedBy,ProposedAt,Plan,RefundAmount)
            VALUES(@AgreementKey,@Id,@reason,@owner,@at,CAST(@plan AS jsonb),@refund)
            ON CONFLICT DO NOTHING
            """,new{input.AgreementKey,order.Id,reason,owner,at=now.UtcDateTime,plan=JsonSerializer.Serialize(plan),refund},
            tx,cancellationToken:ct))!=1)
            throw OccasionConflict("解约编号已被使用。");
        var result=await FindGardenTerminationAsync(db,tx,order.Id,input.AgreementKey,ct) ?? throw OccasionMissing();
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ProposeGardenTermination",owner,null,result,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<GardenTerminationView> ReadGardenTerminationAsync(Guid key,Guid agreementKey,Guid actor,bool merchant,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await GardenTerminationOrderAsync(db,tx,key,actor,merchant,ct,lockRow:false);
        var result=await FindGardenTerminationAsync(db,tx,order.Id,agreementKey,ct) ?? throw OccasionMissing();
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<GardenTerminationView> DecideGardenTerminationAsync(Guid key,Guid agreementKey,Guid buyer,
        GardenTerminationDecision input,DateTimeOffset now,Uri gateway,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        GardenTerminationView result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            await RequireCrewWritesAsync(db,tx,ct);
            var order=await GardenTerminationOrderAsync(db,tx,key,buyer,merchant:false,ct);
            result=await FindGardenTerminationAsync(db,tx,order.Id,agreementKey,ct) ?? throw OccasionMissing();
            if(result.RefundAmount!=input.ExpectedRefund) throw OccasionConflict("请核对原成交分摊与应退金额。");
            var status=input.Accepted?"Accepted":"Declined";
            if(result.Status!="Pending")
            {
                if(result.Status!=status || result.DecidedBy!=buyer)
                    throw OccasionConflict("解约方案已处理，请核对原记录或最新方案。");
            }
            else
            {
                var at=now.UtcDateTime;
                if(input.Accepted)
                {
                    if(result.ProposedBy!=await CrewOwnerAsync(db,tx,ct))
                        throw OccasionConflict("本店负责人已变更，请重新确认解约方案。");
                    var current=await CurrentGardenTerminationPlanAsync(db,tx,order,now,ct);
                    if(!current.Released.SequenceEqual(result.Plan.Released) || !current.Retained.SequenceEqual(result.Plan.Retained))
                        throw OccasionConflict("履约或档期已变，请重新确认解约方案。");

                    var refund=Guid.NewGuid();
                    await db.ExecuteAsync(new CommandDefinition("""
                        UPDATE dbo.OccasionOrderLine SET GardenReleasedAt=@at WHERE OrderId=@Id AND LineKey=ANY(@released);
                        UPDATE dbo.OccasionOrder SET State='RefundPending' WHERE OrderId=@Id;
                        INSERT INTO dbo.OccasionRefund(OrderId,RefundKey,Amount) VALUES(@Id,@refund,@RefundAmount);
                        """,new{order.Id,at,released=current.Released.Select(slot=>slot.LineKey).ToArray(),refund,result.RefundAmount},
                        tx,cancellationToken:ct));
                }
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionGardenTermination SET Status=@status,DecidedBy=@buyer,DecidedAt=@at
                    WHERE AgreementKey=@agreementKey
                    """,new{agreementKey,status,buyer,at},tx,cancellationToken:ct));
                result=await FindGardenTerminationAsync(db,tx,order.Id,agreementKey,ct) ?? throw OccasionMissing();
                await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"DecideGardenTermination",buyer,null,result,ct);
            }
            await tx.CommitAsync(ct);
        }
        if(result.RefundKey.HasValue && !result.RefundedAt.HasValue)
            await ProcessOccasionRefundsAsync(db,gateway,ct,key);
        return result;
    }

    private static async Task<OccasionOrderCore> GardenTerminationOrderAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        Guid key,Guid actor,bool merchant,CancellationToken ct,bool lockRow=true)
    {
        var parties=await DisputeOrderAsync(db,tx,key,merchant?null:actor,ct,lockRow);
        if(merchant && parties.Owner!=actor) throw OccasionMissing();
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        return order.Category=="S24"?order:throw OccasionMissing();
    }

    private static async Task<GardenTerminationPlan> CurrentGardenTerminationPlanAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        OccasionOrderCore order,DateTimeOffset now,CancellationToken ct)
    {
        if(order.State!="Open" || order.DueAt<=now.UtcDateTime || await EventDisputedAsync(db,tx,order.Id,ct))
            throw OccasionConflict("仅可协商解约有效期内已付款、未结算且无争议的养护套餐。");

        var slots=(await db.QueryAsync<GardenTerminationLine>(new CommandDefinition("""
            SELECT l.LineKey,l.StartsAt,l.EndsAt,i.NetPaidAllocation AS Allocation,l.AcceptedAt IS NOT NULL AS Accepted,
                (h.OrderItemId IS NOT NULL OR l.ProofKey IS NOT NULL) AS HasStarted,
                EXISTS(SELECT 1 FROM dbo.OccasionGardenReschedule r WHERE r.OrderItemId=l.OrderItemId AND r.Accepted IS NULL) AS PendingChange
            FROM dbo.OccasionOrderLine l JOIN dbo.ShopOrderItem i ON i.Id=l.OrderItemId
            LEFT JOIN dbo.OccasionServiceHandoff h ON h.OrderItemId=l.OrderItemId
            WHERE l.OrderId=@Id ORDER BY l.LineKey
            """,new{order.Id},tx,cancellationToken:ct))).ToArray();
        var unused=slots.Where(slot=>!slot.Accepted).ToArray();
        if(unused.Length==0 || unused.Any(slot=>slot.StartsAt<=now.UtcDateTime || slot.HasStarted || slot.PendingChange))
            throw OccasionConflict("仅可退回尚未开始的预约。请先处理未验收的作业、已开始的档期或待确认的改期。");
        var refundBalance=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT OrderStatus=2 AND PaymentStatus=2 AND ConfirmedPaidAmount=PayableAmount AND RefundedAmount=0
                AND PrepaidAmount=@refund AND ConfirmedPaidAmount=@total
            FROM dbo.ShopOrder WHERE Id=@Id
            """,new{order.Id,refund=unused.Sum(slot=>slot.Allocation),total=slots.Sum(slot=>slot.Allocation)},tx,cancellationToken:ct));
        if(!refundBalance) throw OccasionConflict("账款与原成交分摊不一致，无法确认提前解约。");
        return new(slots.Where(slot=>slot.Accepted).Select(ToSlot).ToArray(),unused.Select(ToSlot).ToArray());

        static GardenTerminationSlot ToSlot(GardenTerminationLine slot)=>new(slot.LineKey,slot.StartsAt,slot.EndsAt,slot.Allocation);
    }

    private static async Task<AfterSaleGardenTermination?> GardenTerminationWorkspaceAsync(NpgsqlConnection db,
        NpgsqlTransaction tx,OccasionOrderCore order,Guid actor,OrderAfterSaleRole role,DateTimeOffset now,CancellationToken ct)
    {
        var latest=await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT AgreementKey FROM dbo.OccasionGardenTermination WHERE OrderId=@Id AND Status<>'Superseded'
            ORDER BY (Status IN ('Pending','Accepted')) DESC,ProposedAt DESC,DecidedAt DESC,AgreementKey LIMIT 1
            """,new{order.Id},tx,cancellationToken:ct));
        var agreement=latest is { } key ? await FindGardenTerminationAsync(db,tx,order.Id,key,ct) : null;
        GardenTerminationPlan? current=null;
        if (agreement?.Status!="Accepted" && (role==OrderAfterSaleRole.Merchant || agreement?.Status=="Pending"))
        {
            try { current=await CurrentGardenTerminationPlanAsync(db,tx,order,now,ct); }
            catch (ShopRegistrationException error) when (error.StatusCode==409) { }
        }

        var canDecide=role==OrderAfterSaleRole.Buyer && agreement is { Status:"Pending" } && current is not null &&
            agreement.ProposedBy==await CrewOwnerAsync(db,tx,ct) && current.Released.SequenceEqual(agreement.Plan.Released) &&
            current.Retained.SequenceEqual(agreement.Plan.Retained);
        var canPropose=role==OrderAfterSaleRole.Merchant && current is not null &&
            (agreement?.Status!="Pending" || agreement.ProposedBy!=actor || !current.Released.SequenceEqual(agreement.Plan.Released) ||
                !current.Retained.SequenceEqual(agreement.Plan.Retained));
        var plan=canPropose ? current : agreement?.Plan;
        return plan is null ? null : new(agreement?.AgreementKey,agreement?.Reason,agreement?.Status ?? "Draft",
            plan.Released.Sum(slot=>slot.Allocation),plan.Retained.OrderBy(slot=>slot.StartsAt).Select(ToWorkspaceSlot).ToArray(),
            plan.Released.OrderBy(slot=>slot.StartsAt).Select(ToWorkspaceSlot).ToArray(),agreement?.RefundKey,
            agreement?.RefundedAt is { } applied ? new DateTimeOffset(applied,TimeSpan.Zero) : null,canPropose,canDecide);

        static AfterSaleGardenSlot ToWorkspaceSlot(GardenTerminationSlot slot) =>
            new(slot.LineKey,new DateTimeOffset(slot.StartsAt,TimeSpan.Zero),new DateTimeOffset(slot.EndsAt,TimeSpan.Zero),slot.Allocation);
    }

    private static async Task<GardenTerminationView?> FindGardenTerminationAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        long orderId,Guid agreementKey,CancellationToken ct)
    {
        var row=await db.QuerySingleOrDefaultAsync<GardenTerminationRow>(new CommandDefinition("""
            SELECT t.AgreementKey,t.Reason,t.ProposedBy,t.ProposedAt,t.Status,t.DecidedBy,t.DecidedAt,t.RefundAmount,
                CAST(t.Plan AS text) AS Plan,r.RefundKey,r.AppliedAt AS RefundedAt
            FROM dbo.OccasionGardenTermination t LEFT JOIN dbo.OccasionRefund r ON r.OrderId=t.OrderId AND t.Status='Accepted'
            WHERE t.OrderId=@orderId AND t.AgreementKey=@agreementKey
            """,new{orderId,agreementKey},tx,cancellationToken:ct));
        return row is null?null:new(row.AgreementKey,row.Reason,row.ProposedBy,row.ProposedAt,row.Status,row.DecidedBy,row.DecidedAt,row.RefundAmount,
            JsonSerializer.Deserialize<GardenTerminationPlan>(row.Plan)!,row.RefundKey,row.RefundedAt);
    }

    private sealed record GardenTerminationRow(Guid AgreementKey,string Reason,Guid ProposedBy,DateTime ProposedAt,string Status,
        Guid? DecidedBy,DateTime? DecidedAt,decimal RefundAmount,string Plan,Guid? RefundKey,DateTime? RefundedAt);
    private sealed record GardenTerminationLine(Guid LineKey,DateTime StartsAt,DateTime EndsAt,decimal Allocation,
        bool Accepted,bool HasStarted,bool PendingChange);
}
