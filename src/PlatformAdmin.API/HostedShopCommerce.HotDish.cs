using System.Security.Cryptography;
using System.Text.Json;
using System.Globalization;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record HotDishAction(Guid Key,string? Name=null,string? Ingredients=null,string? Allergens=null,string? Portion=null,Guid? LineKey=null,string? Component=null);
internal sealed record HotDishState(Guid? ChangeKey,string? Replacement,string? ReplacementTerms,DateTime? ChangeApprovedAt,
    Guid? ReadyKey,DateTime? ReadyAt,DateTime? PickedUpAt,int PickedUpQuantity,int OrderedQuantity);

public sealed partial class HostedShopCommerce
{
    internal static bool IsPreparedFood(string category)=>category is "G08" or "G09";

    internal async Task<ListingTrialOffer> ReadListingTrialAsync(string category,Guid draftKey,Guid? quoteKey,Guid buyer,
        DateTimeOffset? pickup,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var draft=await ReadSampleServiceDraftAsync(db,tx,draftKey,category,ct);
        if(IsPreparedFood(category) && quoteKey is null && pickup is not null)
            return HotDishOffer(category,draftKey,draft,pickup.Value);
        if(category!="S19" || quoteKey is not {} key || !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.OccasionQuote WHERE QuoteKey=@key AND DraftKey=@draftKey AND Category='S19' AND Buyer=@buyer
                AND ParentItemId IS NULL)
            """,new{key,draftKey,buyer},tx,cancellationToken:ct))) throw OccasionMissing();
        var quote=await ReadOccasionQuoteCoreAsync(db,tx,key,false,ct);
        var terms=string.Join("\n\n",quote.Lines.Select(line=>$"{line.Terms}\n¥{line.UnitPrice:F2} × {line.Units}"));
        return new(draftKey,quote.Title,draft.Revision,quote.Total,terms,null,key);
    }

    private static ListingTrialOffer HotDishOffer(string category,Guid key,SampleDraft draft,DateTimeOffset pickup)
    {
        if(!draft.Fields["fulfillment"].Contains("到店自取",StringComparison.Ordinal)) throw OccasionConflict("此样品未开放到店自取。");
        var fields=draft.Fields;
        var content=category=="G09"?MealContents(fields["meal_contents"]):$"每盘份量：{fields["dish_portion"]}";
        var terms=$"{content}\n食材：{fields["ingredients"]}\n过敏原：{fields["allergens"]}\n供应安排：{fields["availability"]}\n到店自取";
        return new(key,draft.Title,draft.Revision,SamplePrice(draft,"price"),terms,pickup,null);
    }

    private static string MealContents(string contents)
    {
        var rows=contents.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(rows.Length!=3) throw OccasionConflict("请分别填写一行主菜、米饭和配菜的名称及份量。");
        var components=new[]{"主菜：","米饭：","配菜："};
        var ordered=components.Select(component=>rows.Where(row=>row.StartsWith(component,StringComparison.Ordinal)
            && row.Length>component.Length).ToArray()).ToArray();
        if(ordered.Any(matches=>matches.Length!=1)) throw OccasionConflict("请分别填写主菜：、米饭：、配菜：及对应份量。");
        return string.Join('\n',ordered.Select(matches=>matches[0]));
    }

    internal async Task<StoreOrder> CheckoutHotDishAsync(string category,Guid draftKey,Guid buyer,string subject,ListingTrialCheckout input,
        DateTimeOffset now,DateTimeOffset? pickup,int capacity,CancellationToken ct)
    {
        if(input.RequestId==Guid.Empty || pickup is null || input.Quantity is <1 or >20 || input.Quantity>capacity
            || category=="G09" && input.Quantity!=1 || !ReferralPrice(input.ExpectedTotal))
            throw OccasionConflict("请核对自取时段、购买数量及成交金额。");
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            operation=category=="G09"?"RiceMealPickup":input.Quantity==1?"HotDishPickup":$"HotDishPickup:{input.Quantity}",
            draftKey,input.RequestId,input.ExpectedRevision,
            expectedTotal=input.ExpectedTotal.ToString("0.00",CultureInfo.InvariantCulture)
        }));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var draft=await ReadSampleServiceDraftAsync(db,tx,draftKey,category,ct);
            var offer=HotDishOffer(category,draftKey,draft,pickup.Value);
            var owner=await CrewOwnerAsync(db,tx,ct);
            var start=pickup.Value.UtcDateTime;
            var due=start.AddHours(1);
            if(buyer==owner || input.ExpectedRevision!=offer.Revision || input.ExpectedTotal!=offer.Total*input.Quantity || now.UtcDateTime>=start)
                throw OccasionConflict("请重新核对自取时段、菜品版本及售价。");
            await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@draftKey AS text),8728091))",
                new{draftKey},tx,cancellationToken:ct));
            var reserved=await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT count(*)::int FROM dbo.OccasionQuote q JOIN dbo.OccasionQuoteLine l ON l.QuoteKey=q.QuoteKey
                JOIN dbo.OccasionOrder a ON a.QuoteKey=q.QuoteKey
                JOIN dbo.ShopOrder o ON o.Id=a.OrderId WHERE q.DraftKey=@draftKey AND q.Category=@category AND q.DueAt=@due
                AND (o.OrderStatus IN (2,6) OR (o.OrderStatus=1 AND o.StockPaymentDeadline>clock_timestamp()))
                """,new{draftKey,category,due},tx,cancellationToken:ct));
            if(reserved+input.Quantity>capacity) throw OccasionConflict("该时段剩余可售数量不足。");
            var kind=category=="G09"?"RiceMeal":"HotDish";
            var lines=Enumerable.Range(1,input.Quantity).Select(number=>new OccasionLine(Guid.NewGuid(),kind,
                input.Quantity==1?offer.Terms:$"第 {number} 盘\n{offer.Terms}",owner,start,due,1,offer.Total,null)).ToArray();
            var proposal=new OccasionQuoteInput(Guid.NewGuid(),category,buyer,offer.Title,"本店自取柜台",new(due),[],draftKey);
            var quote=await SaveOccasionQuoteAsync(db,tx,proposal,lines,owner,draft.Revision,null,ct);
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.OccasionQuote SET ApprovedAt=clock_timestamp() WHERE QuoteKey=@QuoteKey",
                new{quote.QuoteKey},tx,cancellationToken:ct));
            await BookOccasionAsync(db,tx,quote,buyer,subject,input.RequestId,hash,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.OccasionHotDish(OrderId) SELECT OrderId FROM dbo.OccasionOrder WHERE QuoteKey=@QuoteKey
                """,new{quote.QuoteKey},tx,cancellationToken:ct));
        }
        var result=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return result!;
    }

    internal async Task<HotDishState> ReadHotDishAsync(Guid key,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        if(!IsPreparedFood(order.Category) || order.Buyer!=buyer) throw OccasionMissing();
        var result=await ReadHotDishCoreAsync(db,tx,order.Id,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<HotDishState> RecordHotDishAsync(Guid key,string action,Guid actor,HotDishAction input,
        DateTimeOffset now,CancellationToken ct)
    {
        if(input.Key==Guid.Empty) throw OccasionConflict("本次处理须提供对应的凭据编号。");
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var customer=action is "confirm-change" or "pickup";
        var order=await LockOccasionOrderAsync(db,tx,key,customer?actor:null,ct);
        if(!IsPreparedFood(order.Category)) throw OccasionMissing();
        var lines=await ReadOccasionOrderLinesAsync(db,tx,order.Id,ct);
        var schedule=lines[0];
        if(!customer && actor!=schedule.CurrentWorker) throw OccasionMissing();
        if(await EventDisputedAsync(db,tx,order.Id,ct) || now.UtcDateTime>=order.DueAt) throw OccasionConflict("当前单有争议或已超过出餐时段。");
        var current=await ReadHotDishCoreAsync(db,tx,order.Id,ct);
        var at=now.UtcDateTime;
        switch(action)
        {
            case "propose-change" when current.ChangeKey is null && current.ReadyKey is null:
                var name=CleaningText(input.Name,120);
                var terms=$"份量：{CleaningText(input.Portion,120)} / 食材：{CleaningText(input.Ingredients,220)} / 过敏原：{CleaningText(input.Allergens,220)}";
                if(order.Category=="G09")
                {
                    if(input.Component is not ("主菜" or "米饭" or "配菜")) throw OccasionConflict("请指定套餐中需要替换的一项。");
                    var original=schedule.CurrentTerms.Split('\n').First(row=>row.StartsWith(input.Component+"：",StringComparison.Ordinal));
                    terms=$"原{original}\n替换{input.Component}：{name}\n{terms}";
                }
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionHotDish SET ChangeKey=@Key,Replacement=@name,ReplacementTerms=@terms WHERE OrderId=@Id
                    """,new{order.Id,input.Key,name,terms},tx,cancellationToken:ct));
                break;
            case "confirm-change" when current.ChangeKey==input.Key && current.ChangeApprovedAt is null && current.ReadyKey is null:
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionHotDish SET ChangeApprovedAt=@at WHERE OrderId=@Id
                    """,new{order.Id,at},tx,cancellationToken:ct));
                break;
            case "ready" when current.ReadyKey is null && (current.ChangeKey is null || current.ChangeApprovedAt is not null)
                && at>=schedule.StartsAt.AddMinutes(-15):
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionHotDish SET ReadyKey=@Key,ReadyAt=@at WHERE OrderId=@Id
                    """,new{order.Id,input.Key,at},tx,cancellationToken:ct));
                break;
            case "pickup" when current.ReadyKey==input.Key && at>=schedule.StartsAt:
                var line=input.LineKey is {} lineKey?lines.SingleOrDefault(item=>item.LineKey==lineKey):lines.Length==1?schedule:null;
                if(line is null || line.AcceptedAt is not null) throw OccasionConflict("请选择本单尚未自取的成交明细。");
                var proof=lines.Length==1?input.Key:Guid.NewGuid();
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionHotDish SET PickedUpAt=coalesce(PickedUpAt,@at) WHERE OrderId=@Id;
                    UPDATE dbo.OccasionOrderLine SET ProofKey=@proof,UnitsDelivered=1,Evidence=@dish,
                        ReportedBy=@worker,RecordedAt=@at,AcceptedAt=@at WHERE OrderItemId=@OrderItemId
                    """,new{order.Id,proof,at,line.OrderItemId,worker=line.CurrentWorker,dish=current.Replacement is null?line.CurrentTerms:
                        $"{line.CurrentTerms}\n本单已确认换菜：{current.Replacement}\n{current.ReplacementTerms}"},
                    tx,cancellationToken:ct));
                if(lines.Length>1)
                    await PostSampleLineAsync(db,tx,order,key,line with{ProofKey=proof,UnitsDelivered=1,AcceptedAt=at},actor,ct);
                break;
            default:
                throw OccasionConflict("请核对换菜确认、出餐时间及本单自取凭据。");
        }
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"HotDishPickup:"+action,actor,null,new{input.Key,input.LineKey},ct);
        var updated=await ReadHotDishCoreAsync(db,tx,order.Id,ct);
        await tx.CommitAsync(ct);
        return updated;
    }

    private static Task<HotDishState> ReadHotDishCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,CancellationToken ct)=>
        db.QuerySingleAsync<HotDishState>(new CommandDefinition("""
            SELECT ChangeKey,Replacement,ReplacementTerms,ChangeApprovedAt,ReadyKey,ReadyAt,PickedUpAt,
                (SELECT count(*)::int FROM dbo.OccasionOrderLine WHERE OrderId=@id AND AcceptedAt IS NOT NULL) AS PickedUpQuantity,
                (SELECT count(*)::int FROM dbo.OccasionOrderLine WHERE OrderId=@id) AS OrderedQuantity
            FROM dbo.OccasionHotDish WHERE OrderId=@id
            """,new{id},tx,cancellationToken:ct));
}
