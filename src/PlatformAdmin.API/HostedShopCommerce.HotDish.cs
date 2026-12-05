using System.Security.Cryptography;
using System.Text.Json;
using System.Globalization;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record HotDishAction(Guid Key,string? Name=null,string? Ingredients=null,string? Allergens=null,string? Portion=null,
    Guid? LineKey=null,string? Component=null,string? Packaging=null,int? Pieces=null,string? Serving=null);
internal sealed record HotDishState(Guid? ChangeKey,string? Replacement,string? ReplacementTerms,DateTime? ChangeApprovedAt,
    Guid? ReadyKey,DateTime? ReadyAt,DateTime? PickedUpAt,int PickedUpQuantity,int OrderedQuantity,Guid? ChangeLineKey,
    string? OrderedPackaging,string? ActualPackaging,DateTime? RefusedAt,
    int? DumplingPieces,int? OfferedPieces,string? OrderedServing,string? ActualServing);

public sealed partial class HostedShopCommerce
{
    internal static bool IsPreparedFood(string category)=>category is "G08" or "G09" or "G10" or "G11";

    internal async Task<ListingTrialOffer> ReadListingTrialAsync(string category,Guid draftKey,Guid? quoteKey,Guid buyer,
        DateTimeOffset? pickup,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var draft=await ReadSampleServiceDraftAsync(db,tx,draftKey,category,ct);
        if(IsPreparedFood(category) && quoteKey is null && pickup is not null)
            return HotDishOffer(category,draftKey,draft,pickup.Value);
        if(category=="S29" && quoteKey is null)
        {
            var offer=SampleOffer(draft,category,null);
            var laundryTerms=$"{draft.Fields["scope"]}\n收衣：{draft.Fields["handover"]}\n交还验收：{draft.Fields["delivery"]}";
            return new(draftKey,offer.Title,offer.Revision,offer.Price,laundryTerms,null,null,offer.MaxUnits);
        }
        if(category=="S32" && quoteKey is null && pickup is {} slot)
        {
            var offer=SampleOffer(draft,category,slot);
            var careTerms=$"规格与项目：{draft.Fields["scope"]}\n交接原状：{draft.Fields["handover"]}\n交还验收：{draft.Fields["acceptance"]}\n加项须经客户另行确认并付款，拒绝的加项不得实施或收费。";
            return new(draftKey,offer.Title,offer.Revision,offer.Price,careTerms,null,null,AppointmentAt:slot);
        }
        if(category=="S22")
        {
            if(quoteKey is {} documentQuote)
                return await ReadTranscriptListingOfferAsync(db,tx,draftKey,draft.Title,documentQuote,buyer,ct);
            return new(draftKey,draft.Title,draft.Revision,SamplePrice(draft,"unit_fee"),TranscriptIntake.FormatHint,null,null);
        }
        if(category is not ("S19" or "S20" or "S21" or "S23" or "S24" or "S26" or "S27" or "S30" or "S31") || quoteKey is not {} key || !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.OccasionQuote WHERE QuoteKey=@key AND DraftKey=@draftKey AND Category=@category AND Buyer=@buyer
                AND ParentItemId IS NULL)
            """,new{key,draftKey,category,buyer},tx,cancellationToken:ct))) throw OccasionMissing();
        var quote=await ReadOccasionQuoteCoreAsync(db,tx,key,false,ct);
        if(category=="S24")
            return new(draftKey,quote.Title,draft.Revision,quote.Total,GardenListingTerms(quote),null,key);
        if(category=="S26")
            return new(draftKey,quote.Title,draft.Revision,quote.Total,MaintenanceListingTerms(quote),null,key);
        if(category=="S27")
            return new(draftKey,quote.Title,draft.Revision,quote.Total,BoardingListingTerms(quote),null,key);
        var terms=string.Join("\n\n",quote.Lines.Select(line=>category=="S21"
            ?$"{line.Terms}\n到访（北京时间）：{line.StartsAt.AddHours(8):yyyy-MM-dd HH:mm}–{line.EndsAt.AddHours(8):yyyy-MM-dd HH:mm}\n每次 ¥{line.UnitPrice:F2}"
            :$"{line.Terms}\n¥{line.UnitPrice:F2} × {line.Units}"));
        if(category=="S21")
            terms+="\n\n确认本报价后可下单。每次到访由客户确认交接后开始照护，到访结束后逐次验收。具体地址和钥匙交接编号仅在本单授权范围内查看。";
        if(category=="S23")
            terms+="\n\n每个点位分别上传照片和巡检报告，由客户逐点验收。漏检按成交时的点位分摊金额处理。";
        return new(draftKey,quote.Title,draft.Revision,quote.Total,terms,null,key);
    }

    private static ListingTrialOffer HotDishOffer(string category,Guid key,SampleDraft draft,DateTimeOffset pickup)
    {
        if(!draft.Fields["fulfillment"].Contains("到店自取",StringComparison.Ordinal)) throw OccasionConflict("此样品未开放到店自取。");
        var fields=draft.Fields;
        var content=category switch
        {
            "G09"=>string.Join('\n',MealParts(draft).Select(part=>$"{part.Description} · 分摊 ¥{part.Amount:F2}")),
            "G10"=>$"每碗规格：{fields["bowl_contents"]}\n汤底交付：{fields["broth"]}",
            "G11"=>DumplingTerms(draft),
            _=>$"每盘份量：{fields["dish_portion"]}"
        };
        var terms=$"{content}\n{FoodTerms(fields)}";
        return new(key,draft.Title,draft.Revision,SamplePrice(draft,"price"),terms,pickup,null);
    }

    private sealed record MealPart(string Kind,string Description,decimal Amount);

    private static string FoodTerms(Dictionary<string,string> fields)=>
        $"食材：{fields["ingredients"]}\n过敏原：{fields["allergens"]}\n供应安排：{fields["availability"]}\n到店自取";

    private static string? MealPartKind(string? label)=>label switch
    {
        "主菜"=>"RiceMain","米饭"=>"RiceStaple","配菜"=>"RiceSide",_=>null
    };

    private static MealPart[] MealParts(SampleDraft draft)
    {
        var rows=draft.Fields["meal_contents"].Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(rows.Length!=3) throw OccasionConflict("请分别填写一行主菜、米饭和配菜的名称及份量。");
        (string Name,string AmountField)[] components=[("主菜","meal_main_amount"),("米饭","meal_rice_amount"),("配菜","meal_side_amount")];
        var parts=new List<MealPart>(components.Length);
        foreach(var (name,field) in components)
        {
            var prefix=name+"：";
            var matches=rows.Where(row=>row.StartsWith(prefix,StringComparison.Ordinal) && row.Length>prefix.Length).ToArray();
            if(matches.Length!=1) throw OccasionConflict("请分别填写主菜：、米饭：、配菜：及对应份量。");
            var amount=SamplePrice(draft,field);
            if(!ReferralPrice(amount)) throw OccasionConflict("套餐每项须设置有效的退款分摊金额。");
            parts.Add(new(MealPartKind(name)!,matches[0],amount));
        }
        if(parts.Sum(part=>part.Amount)!=SamplePrice(draft,"price")) throw OccasionConflict("主菜、米饭和配菜分摊合计须等于套餐售价。");
        return parts.ToArray();
    }

    internal async Task<StoreOrder> CheckoutHotDishAsync(string category,Guid draftKey,Guid buyer,string subject,ListingTrialCheckout input,
        DateTimeOffset now,DateTimeOffset? pickup,int capacity,CancellationToken ct)
    {
        if(input.RequestId==Guid.Empty || pickup is null || input.Quantity is <1 or >20 || input.Quantity>capacity
            || category!="G08" && input.Quantity!=1 || !ReferralPrice(input.ExpectedTotal))
            throw OccasionConflict("请核对自取时段、购买数量及成交金额。");
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            operation=category switch
            {
                "G09"=>"RiceMealPickup","G10"=>"NoodlePickup","G11"=>"DumplingPickup",
                _=>input.Quantity==1?"HotDishPickup":$"HotDishPickup:{input.Quantity}"
            },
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
                SELECT CASE WHEN @category IN ('G09','G11') THEN count(DISTINCT a.OrderId)::int ELSE count(*)::int END
                FROM dbo.OccasionQuote q JOIN dbo.OccasionQuoteLine l ON l.QuoteKey=q.QuoteKey
                JOIN dbo.OccasionOrder a ON a.QuoteKey=q.QuoteKey
                JOIN dbo.ShopOrder o ON o.Id=a.OrderId WHERE q.DraftKey=@draftKey AND q.Category=@category AND q.DueAt=@due
                AND (o.OrderStatus IN (2,6) OR (o.OrderStatus=1 AND o.StockPaymentDeadline>clock_timestamp()))
                """,new{draftKey,category,due},tx,cancellationToken:ct));
            if(reserved+input.Quantity>capacity) throw OccasionConflict("该时段剩余可售数量不足。");
            var lines=category switch
            {
                "G09"=>MealParts(draft).Select(part=>new OccasionLine(Guid.NewGuid(),part.Kind,
                    $"{part.Description}\n{FoodTerms(draft.Fields)}",owner,start,due,1,part.Amount,null)).ToArray(),
                "G11"=>DumplingLines(draft,offer.Terms,owner,start,due),
                _=>Enumerable.Range(1,input.Quantity).Select(number=>new OccasionLine(Guid.NewGuid(),category=="G10"?"NoodleBowl":"HotDish",
                    input.Quantity==1?offer.Terms:$"第 {number} 盘\n{offer.Terms}",owner,start,due,1,offer.Total,null)).ToArray()
            };
            var proposal=new OccasionQuoteInput(Guid.NewGuid(),category,buyer,offer.Title,"本店自取柜台",new(due),[],draftKey);
            var quote=await SaveOccasionQuoteAsync(db,tx,proposal,lines,owner,draft.Revision,null,ct);
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.OccasionQuote SET ApprovedAt=clock_timestamp() WHERE QuoteKey=@QuoteKey",
                new{quote.QuoteKey},tx,cancellationToken:ct));
            await BookOccasionAsync(db,tx,quote,buyer,subject,input.RequestId,hash,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.OccasionHotDish(OrderId) SELECT OrderId FROM dbo.OccasionOrder WHERE QuoteKey=@QuoteKey
                """,new{quote.QuoteKey},tx,cancellationToken:ct));
            if(category=="G10")
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO dbo.OccasionNoodleHandoff(OrderId,OrderedPackaging)
                    SELECT OrderId,@packaging FROM dbo.OccasionOrder WHERE QuoteKey=@QuoteKey
                    """,new{quote.QuoteKey,packaging=draft.Fields["broth"]},tx,cancellationToken:ct));
            if(category=="G11")
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO dbo.OccasionDumplingHandoff(OrderId,OrderedPieces,OrderedServing)
                    SELECT OrderId,@pieces,@serving FROM dbo.OccasionOrder WHERE QuoteKey=@QuoteKey
                    """,new{quote.QuoteKey,pieces=SampleCount(draft,"pieces_per_portion"),serving=draft.Fields["serving"]},tx,cancellationToken:ct));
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
            case "propose-change" when (order.Category is "G08" or "G09") && current.ChangeKey is null && current.ReadyKey is null:
                var name=CleaningText(input.Name,120);
                var terms=$"份量：{CleaningText(input.Portion,120)} / 食材：{CleaningText(input.Ingredients,220)} / 过敏原：{CleaningText(input.Allergens,220)}";
                Guid? changeLineKey=null;
                if(order.Category=="G09")
                {
                    var partKind=MealPartKind(input.Component) ?? throw OccasionConflict("请指定套餐中需要替换的一项。");
                    var part=lines.Length==1?schedule:lines.Single(item=>item.Kind==partKind);
                    changeLineKey=part.LineKey;
                    var original=part.CurrentTerms.Split('\n').First(row=>row.StartsWith(input.Component+"：",StringComparison.Ordinal));
                    terms=$"原{original}\n替换{input.Component}：{name}\n{terms}";
                }
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionHotDish SET ChangeKey=@Key,Replacement=@name,ReplacementTerms=@terms,ChangeLineKey=@changeLineKey WHERE OrderId=@Id
                    """,new{order.Id,input.Key,name,terms,changeLineKey},tx,cancellationToken:ct));
                break;
            case "confirm-change" when current.ChangeKey==input.Key && current.ChangeApprovedAt is null && current.ReadyKey is null:
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionHotDish SET ChangeApprovedAt=@at WHERE OrderId=@Id
                    """,new{order.Id,at},tx,cancellationToken:ct));
                break;
            case "ready" when current.ReadyKey is null && (current.ChangeKey is null || current.ChangeApprovedAt is not null)
                && at>=schedule.StartsAt.AddMinutes(-15):
                if(current.DumplingPieces is {} ordered)
                {
                    if(input.Pieces is not {} pieces || pieces<1 || pieces>ordered || input.Serving is not ("热食" or "常温" or "冷食"))
                        throw OccasionConflict("请登记实际出餐件数及出餐方式，件数不得超过成交数量。");
                    await db.ExecuteAsync(new CommandDefinition("""
                        UPDATE dbo.OccasionDumplingHandoff SET OfferedPieces=@Pieces,ActualServing=@Serving WHERE OrderId=@Id
                        """,new{order.Id,input.Pieces,input.Serving},tx,cancellationToken:ct));
                }
                if(current.OrderedPackaging is not null)
                {
                    if(input.Packaging is not ("汤面同装" or "汤面分装" or "无汤")) throw OccasionConflict("请登记实际交付的汤面包装。");
                    await db.ExecuteAsync(new CommandDefinition("""
                        UPDATE dbo.OccasionNoodleHandoff SET ActualPackaging=@Packaging WHERE OrderId=@Id
                        """,new{order.Id,input.Packaging},tx,cancellationToken:ct));
                }
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionHotDish SET ReadyKey=@Key,ReadyAt=@at WHERE OrderId=@Id
                    """,new{order.Id,input.Key,at},tx,cancellationToken:ct));
                break;
            case "pickup" when current.ReadyKey==input.Key && at>=schedule.StartsAt && current.DumplingPieces is not null:
                await ConfirmDumplingPickupAsync(db,tx,order,key,actor,input,current,lines,at,ct);
                break;
            case "pickup" when current.ReadyKey==input.Key && at>=schedule.StartsAt:
                if(current.OrderedPackaging is not null && current.OrderedPackaging!=current.ActualPackaging)
                    throw OccasionConflict("实际汤面包装与成交约定不符，请由客户确认拒收并提交复核。");
                var line=input.LineKey is {} lineKey?lines.SingleOrDefault(item=>item.LineKey==lineKey):lines.Length==1?schedule:null;
                if(line is null || line.AcceptedAt is not null) throw OccasionConflict("请选择本单尚未自取的成交明细。");
                var proof=lines.Length==1?input.Key:Guid.NewGuid();
                var changed=current.Replacement is not null && (current.ChangeLineKey is null || current.ChangeLineKey==line.LineKey);
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionHotDish SET PickedUpAt=coalesce(PickedUpAt,@at) WHERE OrderId=@Id;
                    UPDATE dbo.OccasionOrderLine SET ProofKey=@proof,UnitsDelivered=1,Evidence=@dish,
                        ReportedBy=@worker,RecordedAt=@at,AcceptedAt=@at WHERE OrderItemId=@OrderItemId
                    """,new{order.Id,proof,at,line.OrderItemId,worker=line.CurrentWorker,dish=changed?
                        $"{line.CurrentTerms}\n本单已确认换菜：{current.Replacement}\n{current.ReplacementTerms}":line.CurrentTerms},
                    tx,cancellationToken:ct));
                if(lines.Length>1)
                    await PostSampleLineAsync(db,tx,order,key,line with{ProofKey=proof,UnitsDelivered=1,AcceptedAt=at},actor,ct);
                break;
            default:
                throw OccasionConflict("请核对换菜确认、出餐时间及本单自取凭据。");
        }
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"HotDishPickup:"+action,actor,null,new{input.Key,input.LineKey,input.Pieces,input.Serving},ct);
        var updated=await ReadHotDishCoreAsync(db,tx,order.Id,ct);
        await tx.CommitAsync(ct);
        return updated;
    }

    internal async Task<HostedDisputeView> RefuseFoodHandoffAsync(Guid key,Guid buyer,Guid handoffKey,
        DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,buyer,ct);
        if(order.Category is not ("G10" or "G11")) throw OccasionMissing();
        var dumpling=order.Category=="G11";
        var current=await ReadHotDishCoreAsync(db,tx,order.Id,ct);
        var schedule=(await ReadOccasionOrderLinesAsync(db,tx,order.Id,ct))[0];
        var ordered=dumpling?current.OrderedServing:current.OrderedPackaging;
        var actual=dumpling?current.ActualServing:current.ActualPackaging;
        if(handoffKey==Guid.Empty || current.ReadyKey!=handoffKey || current.PickedUpAt is not null
            || ordered is null || actual is null || ordered==actual
            || now.UtcDateTime<schedule.StartsAt)
            throw OccasionConflict("该单没有可拒收的错交凭据。");
        var mismatch=dumpling?"水饺出餐方式":"汤面包装";
        var dispute=await ReadDisputeViewAsync(db,tx,key,buyer,ct)
            ?? await OpenDisputeCoreAsync(db,tx,key,buyer,$"{mismatch}错交拒收，成交约定{ordered}，实际交付{actual}。",ct);
        if(dispute.State!="open") throw OccasionConflict("争议已作出决定，请查看原记录。");
        if(current.RefusedAt is null)
        {
            var update=dumpling?"UPDATE dbo.OccasionDumplingHandoff SET RefusedAt=@at WHERE OrderId=@Id":
                "UPDATE dbo.OccasionNoodleHandoff SET RefusedAt=@at WHERE OrderId=@Id";
            await db.ExecuteAsync(new CommandDefinition(update,new{order.Id,at=now.UtcDateTime},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,dumpling?"RefuseDumplingHandoff":"RefuseNoodleHandoff",buyer,null,
                new{handoffKey,disputeId=dispute.Id,current.OrderedPackaging,current.ActualPackaging,current.OrderedServing,current.ActualServing},ct);
        }
        await tx.CommitAsync(ct);
        return dispute;
    }

    private static Task<HotDishState> ReadHotDishCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,CancellationToken ct)=>
        db.QuerySingleAsync<HotDishState>(new CommandDefinition("""
            SELECT ChangeKey,Replacement,ReplacementTerms,ChangeApprovedAt,ReadyKey,ReadyAt,PickedUpAt,
                (SELECT coalesce(sum(UnitsDelivered),0)::int FROM dbo.OccasionOrderLine WHERE OrderId=@id AND AcceptedAt IS NOT NULL) AS PickedUpQuantity,
                (SELECT coalesce(sum(q.Units),0)::int FROM dbo.OccasionOrderLine l JOIN dbo.OccasionQuoteLine q ON q.LineKey=l.LineKey
                    WHERE l.OrderId=@id) AS OrderedQuantity,ChangeLineKey,n.OrderedPackaging,n.ActualPackaging,coalesce(n.RefusedAt,d.RefusedAt) AS RefusedAt,
                d.OrderedPieces AS DumplingPieces,d.OfferedPieces,d.OrderedServing,d.ActualServing
            FROM dbo.OccasionHotDish h LEFT JOIN dbo.OccasionNoodleHandoff n ON n.OrderId=h.OrderId
            LEFT JOIN dbo.OccasionDumplingHandoff d ON d.OrderId=h.OrderId WHERE h.OrderId=@id
            """,new{id},tx,cancellationToken:ct));
}
