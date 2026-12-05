using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record GardenRescheduleInput(Guid ChangeKey,DateTimeOffset StartsAt,DateTimeOffset EndsAt);
internal sealed record GardenRescheduleDecision(bool Accepted);
internal sealed record GardenRescheduleView(Guid ChangeKey,Guid LineKey,DateTime PreviousStartsAt,DateTime PreviousEndsAt,
    DateTime StartsAt,DateTime EndsAt,bool? Accepted);

public sealed partial class HostedShopCommerce
{
    private static string GardenListingTerms(OccasionQuoteView quote)
    {
        var scheduled=quote.Lines.Select(line=>
        {
            var heading=line.Terms.Split('\n',2)[0];
            return $"{heading} · 分摊 ¥{line.UnitPrice:F2}\n预约（北京时间）：{line.StartsAt.AddHours(8):yyyy-MM-dd HH:mm}–{line.EndsAt.AddHours(8):yyyy-MM-dd HH:mm}";
        });
        var common=string.Join('\n',quote.Lines[0].Terms.Split('\n').Skip(1));
        return string.Join("\n\n",scheduled)+$"\n\n{common}\n有效期至（北京时间）：{quote.DueAt.AddHours(8):yyyy-MM-dd HH:mm}\n改期须经客户确认，保留本次成交分摊。完成后逐次验收。";
    }

    private static OccasionLine[] ValidateGardenPackage(SampleDraft draft,DateTimeOffset deadline,DateTimeOffset now,OccasionLine[] lines)
    {
        const int visits=4;
        const string allocation="按次均摊到分，尾差计入原第四次";
        const string cancellation="到期未用按成交分摊原路退款。有效期内可协商提前解约，双方确认后释放尚未开始的档期并按成交分摊原路退款；已验收部分照常结算。";
        var minutes=SampleCount(draft,"minutes");
        var total=SamplePrice(draft,"package_fee");
        var ordinaryShare=decimal.Truncate(total*100/visits)/100;
        var lastShare=total-ordinaryShare*(visits-1);
        var scheduled=lines.OrderBy(line=>line.StartsAt).ToArray();
        if(scheduled.Length!=visits || SampleCount(draft,"visits")!=visits || ordinaryShare<=0
            || (deadline-now).TotalDays>SampleCount(draft,"valid_days")
            || scheduled.Where((line,index)=>line.UnitPrice!=(index==visits-1?lastShare:ordinaryShare)
                || line.EndsAt-line.StartsAt!=TimeSpan.FromMinutes(minutes)).Any())
            throw OccasionConflict("请核对四次预约时长、有效期、成交分摊和到期退款规则。");
        return scheduled.Select((line,index)=>line with
        {
            Terms=$"第 {index+1} 次园艺养护 / {minutes} 分钟\n范围：{draft.Fields["scope"]}\n{allocation}\n{cancellation}"
        }).ToArray();
    }

    internal async Task<GardenRescheduleView> ProposeGardenRescheduleAsync(Guid key,Guid lineKey,Guid actor,
        GardenRescheduleInput input,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var (order,line)=await LockSampleLineAsync(db,tx,key,lineKey,actor,seller:true,ct);
        if(order.Category!="S24") throw OccasionMissing();
        await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var start=input.StartsAt.UtcDateTime;
        var end=input.EndsAt.UtcDateTime;
        await RequireGardenRescheduleSlotAsync(db,tx,order,line,start,end,now,ct);
        if(input.ChangeKey==Guid.Empty || await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionGardenReschedule(ChangeKey,OrderItemId,PreviousStartsAt,PreviousEndsAt,StartsAt,EndsAt,ProposedBy)
            VALUES(@ChangeKey,@OrderItemId,@StartsAt,@EndsAt,@start,@end,@actor) ON CONFLICT DO NOTHING
            """,new{input.ChangeKey,line.OrderItemId,line.StartsAt,line.EndsAt,start,end,actor},tx,cancellationToken:ct))!=1)
            throw OccasionConflict("改期编号已使用，或本次已有待确认的改期。");
        var proposal=await ReadGardenRescheduleCoreAsync(db,tx,order.Id,input.ChangeKey,ct);
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ProposeGardenReschedule",actor,null,proposal,ct);
        await tx.CommitAsync(ct);
        return proposal;
    }

    internal async Task<GardenRescheduleView> ReadGardenRescheduleAsync(Guid key,Guid changeKey,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        if(order.Category!="S24" || order.Buyer!=buyer) throw OccasionMissing();
        var result=await ReadGardenRescheduleCoreAsync(db,tx,order.Id,changeKey,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<GardenRescheduleView> DecideGardenRescheduleAsync(Guid key,Guid changeKey,Guid buyer,
        GardenRescheduleDecision input,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,buyer,ct);
        if(order.Category!="S24") throw OccasionMissing();
        var proposal=await ReadGardenRescheduleCoreAsync(db,tx,order.Id,changeKey,ct);
        if(proposal.Accepted is {} accepted)
        {
            if(accepted!=input.Accepted) throw OccasionConflict("改期已有处理结果，请查看原记录。");
            await tx.CommitAsync(ct);
            return proposal;
        }
        if(await EventDisputedAsync(db,tx,order.Id,ct)) throw OccasionConflict("争议期间暂停改期。");
        if(input.Accepted)
        {
            var line=await RequiredOccasionLineAsync(db,tx,order.Id,proposal.LineKey,ct);
            if(line.StartsAt!=proposal.PreviousStartsAt || line.EndsAt!=proposal.PreviousEndsAt)
                throw OccasionConflict("原档期已更新，请核对预约记录。");
            await RequireCrewWorkerAsync(db,tx,line.CurrentWorker,await CrewOwnerAsync(db,tx,ct),ct);
            await RequireGardenRescheduleSlotAsync(db,tx,order,line,proposal.StartsAt,proposal.EndsAt,now,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.OccasionOrderLine SET StartsAt=@StartsAt,EndsAt=@EndsAt WHERE OrderItemId=@OrderItemId
                """,new{proposal.StartsAt,proposal.EndsAt,line.OrderItemId},tx,cancellationToken:ct));
        }
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.OccasionGardenReschedule SET Accepted=@Accepted,DecidedBy=@buyer,DecidedAt=clock_timestamp() WHERE ChangeKey=@changeKey
            """,new{input.Accepted,buyer,changeKey},tx,cancellationToken:ct));
        var result=proposal with{Accepted=input.Accepted};
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"DecideGardenReschedule",buyer,null,result,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task RequireGardenRescheduleSlotAsync(NpgsqlConnection db,NpgsqlTransaction tx,OccasionOrderCore order,
        OccasionOrderLine line,DateTime start,DateTime end,DateTimeOffset now,CancellationToken ct)
    {
        if(line.StartsAt<=now.UtcDateTime || start<=now.UtcDateTime.AddMinutes(15) || end>order.DueAt
            || start==line.StartsAt || end-start!=line.EndsAt-line.StartsAt
            || await ReadSampleHandoffAsync(db,tx,line.OrderItemId,ct) is not null)
            throw OccasionConflict("请为尚未到访的同一次养护选择有效期内、时长相同的新档期。");
        var lines=await ReadOccasionOrderLinesAsync(db,tx,order.Id,ct);
        if(lines.Any(other=>other.LineKey!=line.LineKey && start<other.EndsAt && end>other.StartsAt))
            throw OccasionConflict("新档期与本套餐另一场预约重叠。");
        await RequireWorkerSlotAsync(db,tx,line.CurrentWorker,start,end,null,ct,excludedOccasionLine:line.OrderItemId);
    }

    private static async Task<GardenRescheduleView> ReadGardenRescheduleCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        long orderId,Guid changeKey,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<GardenRescheduleView>(new CommandDefinition("""
            SELECT g.ChangeKey,l.LineKey,g.PreviousStartsAt,g.PreviousEndsAt,g.StartsAt,g.EndsAt,g.Accepted
            FROM dbo.OccasionGardenReschedule g JOIN dbo.OccasionOrderLine l ON l.OrderItemId=g.OrderItemId
            WHERE l.OrderId=@orderId AND g.ChangeKey=@changeKey
            """,new{orderId,changeKey},tx,cancellationToken:ct))??throw OccasionMissing();
}
