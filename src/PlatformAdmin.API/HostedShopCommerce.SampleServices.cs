using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record SampleServiceOffer(string Title,string Category,decimal Price,int MaxUnits,long Revision,DateTimeOffset? Slot);
internal sealed record SampleServiceCheckout(Guid RequestId,decimal ExpectedTotal,int Units,long ExpectedRevision,string Location,DateTimeOffset? ExpectedSlot=null);
internal sealed record SampleServiceHandoffInput(Guid Key,string Label,string Note);
internal sealed record SampleServiceWorkInput(Guid Key,string Note,Guid[]? MaintenanceCharges=null);
internal sealed record SampleServiceHandoff(Guid HandoffKey,string Label,string ConditionNote,DateTime HandoffAt,
    DateTime? ConfirmedAt,Guid? WorkKey,string? WorkNote,DateTime? WorkedAt,DateTime? PostedAt);
internal sealed record SampleServiceSupplementInput(Guid QuoteKey,decimal Amount,string Terms,int? WaitMinutes=null,
    MaintenanceChargeInput[]? MaintenanceCharges=null);
internal sealed record OccasionCareAccess(string VisitAddress,Guid KeyHandoffReference);
internal sealed record OccasionCareAccessView(string VisitAddress,Guid KeyHandoffReference,string CareInstructions,string HandoffInstructions)
{
    public int AvailableMilliseconds { get; init; }
}

public sealed partial class HostedShopCommerce
{
    internal static bool IsSampleService(string category)=>IsPreparedFood(category) || category is "S19" or "S20" or "S21" or "S22" or "S23" or "S24" or "S26" or "S27" or "S29" or "S30" or "S31" or "S32";
    private static bool DirectSample(string category)=>category is "S29" or "S32";
    private static bool SettlesSampleLines(string category)=>category is "S21" or "S23" or "S24" or "S27" or "S30" or "S31" || AllowsSampleSupplement(category);
    private static bool AllowsSampleSupplement(string category)=>category is "S19" or "S20" or "S26" || DirectSample(category);
    private static bool IsOccasionSupplementLine(string kind)=>kind is "Supplement" or "MaintenanceLabor" or "MaintenancePart";

    internal async Task<OccasionCareAccessView> ReadCareVisitAccessAsync(Guid key,Guid lineKey,Guid actor,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        if(order.Category!="S21" || order.State!="Open") throw OccasionMissing();
        var line=await RequiredOccasionLineAsync(db,tx,order.Id,lineKey,ct);
        if(actor!=order.Buyer && (actor!=line.CurrentWorker || now.UtcDateTime<line.StartsAt
            || now.UtcDateTime>=line.EndsAt || await EventDisputedAsync(db,tx,order.Id,ct)))
            throw OccasionMissing();
        if(actor!=order.Buyer)
            await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var access=await db.QuerySingleOrDefaultAsync<OccasionCareAccessView>(new CommandDefinition("""
            SELECT a.VisitAddress,a.KeyHandoffReference,a.CareInstructions,a.HandoffInstructions FROM dbo.OccasionCareAccess a
            WHERE a.QuoteKey=@QuoteKey AND EXISTS(
                SELECT 1 FROM dbo.ShopOrder o WHERE o.Id=@Id AND o.OrderStatus=2 AND o.PaymentStatus=2
            )
            """,new{order.QuoteKey,order.Id},tx,cancellationToken:ct)) ?? throw OccasionMissing();
        await tx.CommitAsync(ct);
        var remaining = actor == order.Buyer ? 60_000 : (line.EndsAt - now.UtcDateTime).TotalMilliseconds;
        return access with { AvailableMilliseconds = (int)Math.Clamp(remaining, 0, 60_000) };
    }

    private sealed record SampleDraftRow(string Title,long Revision,string FieldsJson);
    private sealed record SampleDraft(string Title,long Revision,Dictionary<string,string> Fields);

    private static async Task<SampleDraft> ReadSampleServiceDraftAsync(NpgsqlConnection db,NpgsqlTransaction? tx,
        Guid key,string category,CancellationToken ct)
    {
        var row=await db.QuerySingleOrDefaultAsync<SampleDraftRow>(new CommandDefinition("""
            SELECT Title,Revision,FieldValues::text AS FieldsJson FROM dbo.ShopListingDraft
            WHERE DraftKey=@key AND TemplateCode=@category FOR SHARE
            """,new{key,category},tx,cancellationToken:ct)) ?? throw OccasionMissing();
        var fields=JsonSerializer.Deserialize<Dictionary<string,string>>(row.FieldsJson)!;
        var template=ListingTemplateCatalog.Templates.Single(t=>t.Code==category);
        if(ListingTemplateCatalog.Missing(template,fields).Length!=0)
            throw OccasionConflict("请补齐店铺草稿的服务协议字段。");
        return new(row.Title,row.Revision,fields);
    }

    private static decimal SamplePrice(SampleDraft draft,string key)=>
        decimal.Parse(draft.Fields[key],CultureInfo.InvariantCulture);
    private static int SampleCount(SampleDraft draft,string key)=>
        int.Parse(draft.Fields[key],CultureInfo.InvariantCulture);
    private static SampleServiceOffer SampleOffer(SampleDraft draft,string category,DateTimeOffset? petSlot)=>new(draft.Title,category,
        SamplePrice(draft,category=="S29"?"unit_fee":"fee"),category=="S29"?Math.Min(10,SampleCount(draft,"quantity")):1,
        draft.Revision,category=="S32"?petSlot:null);

    internal async Task<SampleServiceOffer> ReadSampleServiceOfferAsync(Guid draftKey,string category,DateTimeOffset? petSlot,CancellationToken ct)
    {
        if(!DirectSample(category)) throw OccasionMissing();
        await using var db=await OpenAsync(ct);
        return SampleOffer(await ReadSampleServiceDraftAsync(db,null,draftKey,category,ct),category,petSlot);
    }

    internal async Task<ShopListingGalleryRepository.GalleryAsset?> ReadSampleServiceCoverAsync(
        Guid draftKey,string category,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<ShopListingGalleryRepository.GalleryAsset>(new CommandDefinition("""
            SELECT a.MimeType,a.Content FROM dbo.ShopListingDraft d JOIN dbo.ShopListingGallery g ON g.ScopeKey=@scope
            JOIN dbo.ShopListingGalleryItem i ON i.ScopeKey=g.ScopeKey AND i.ImageKey=g.PrimaryImageKey
            JOIN dbo.ShopListingGalleryAsset a ON a.ImageKey=i.ImageKey
            WHERE d.DraftKey=@draftKey AND d.TemplateCode=@category
            """,new{draftKey,category,scope=$"draft:{draftKey:D}"},cancellationToken:ct));
    }

    internal async Task<StoreOrder> CheckoutSampleServiceAsync(Guid draftKey,string category,Guid buyer,string subject,
        SampleServiceCheckout input,DateTimeOffset now,DateTimeOffset? petSlot,CancellationToken ct)
    {
        if(!DirectSample(category) || input.RequestId==Guid.Empty) throw OccasionMissing();
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{operation="SampleServiceCheckout",draftKey,category,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var draft=await ReadSampleServiceDraftAsync(db,tx,draftKey,category,ct);
            var offer=SampleOffer(draft,category,petSlot);
            var owner=await CrewOwnerAsync(db,tx,ct);
            if(owner==buyer || input.Units<1 || input.Units>offer.MaxUnits ||
                offer.Revision!=input.ExpectedRevision || offer.Price*input.Units!=input.ExpectedTotal ||
                offer.Slot!=input.ExpectedSlot)
                throw OccasionConflict("请核对当前服务版本、件数、档期及应付金额。");
            var start=category=="S29"?now.AddMinutes(30):petSlot??throw OccasionConflict("未配置宠物洗护预约档期。");
            if(start<=now.AddMinutes(15)) throw OccasionConflict("服务档期已超过预约时限。");
            var end=start.AddHours(1);
            var due=category=="S29"?start.AddDays(2):end;
            var kind=category=="S29"?"Garment":"PetCare";
            var terms=CleaningText(string.Join(" / ",draft.Fields["scope"],draft.Fields["handover"],
                draft.Fields[category=="S29"?"delivery":"acceptance"]),1200);
            var quoteInput=new OccasionQuoteInput(Guid.NewGuid(),category,buyer,offer.Title,input.Location,due,[],draftKey);
            var lines=Enumerable.Range(1,input.Units)
                .Select(n=>new OccasionLine(Guid.NewGuid(),kind,$"{n:00} · {terms}",owner,start.UtcDateTime,end.UtcDateTime,1,offer.Price,null))
                .ToArray();
            var quote=await SaveOccasionQuoteAsync(db,tx,quoteInput,lines,owner,draft.Revision,null,ct);
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.OccasionQuote SET ApprovedAt=clock_timestamp() WHERE QuoteKey=@QuoteKey",
                new{quote.QuoteKey},tx,cancellationToken:ct));
            await BookOccasionAsync(db,tx,quote,buyer,subject,input.RequestId,hash,ct);
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    internal async Task<OccasionQuoteView> ProposeSampleSupplementAsync(Guid key,Guid lineKey,Guid actor,
        SampleServiceSupplementInput input,DateTimeOffset now,CancellationToken ct)
    {
        if(input.QuoteKey==Guid.Empty || !ReferralPrice(input.Amount))
            throw new ShopRegistrationException("加价编号或金额无效。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,null,ct);
        var line=await RequiredOccasionLineAsync(db,tx,order.Id,lineKey,ct);
        var handoff=await ReadSampleHandoffAsync(db,tx,line.OrderItemId,ct);
        if(!AllowsSampleSupplement(order.Category) || IsOccasionSupplementLine(line.Kind) || line.CurrentWorker!=actor || actor==order.Buyer ||
            handoff is not {ConfirmedAt:not null,WorkKey:null} || now.UtcDateTime.AddMinutes(20)>=order.DueAt ||
            order.Category=="S26" && now.UtcDateTime>=line.EndsAt ||
            await EventDisputedAsync(db,tx,order.Id,ct))
            throw OccasionConflict("只有已确认交接且尚未作业的本单明细可以加价。");
        var terms=CleaningText(input.Terms,500);
        if(order.Category=="S20")
        {
            var waitTerms=await db.QuerySingleAsync<DelegationWaitTerms>(new CommandDefinition("""
                SELECT IncludedWaitMinutes,WaitUnitPrice FROM dbo.OccasionQuote WHERE QuoteKey=@QuoteKey
                """,new{order.QuoteKey},tx,cancellationToken:ct));
            var waited=(now.UtcDateTime-handoff.HandoffAt).TotalMinutes;
            if(input.WaitMinutes is not >0 || input.WaitMinutes>Math.Floor(waited)-waitTerms.IncludedWaitMinutes
                || input.Amount!=input.WaitMinutes*waitTerms.WaitUnitPrice)
                throw OccasionConflict("超时分钟数与已确认交接、已含等候或成交单价不一致。");
            terms=$"{terms} / 超时 {input.WaitMinutes} 分钟 × {waitTerms.WaitUnitPrice:F2} 元";
        }
        else if(input.WaitMinutes.HasValue)
            throw OccasionConflict("此服务的加项不按代办超时计费。");
        if(order.Category!="S26" && input.MaintenanceCharges is not null)
            throw OccasionConflict("维修人工及配件明细仅用于月度巡检。");
        var start=now.AddMinutes(16);
        var addLines=order.Category=="S26"?BuildMaintenanceCharges(input,terms,actor,start)
            :new[]{new OccasionLine(Guid.NewGuid(),"Supplement",terms,actor,start.UtcDateTime,start.AddMinutes(1).UtcDateTime,1,input.Amount,null)};
        var quoteInput=new OccasionQuoteInput(input.QuoteKey,order.Category,order.Buyer,"追加服务",$"原单 {key:D}",new(order.DueAt),[]);
        var quote=await SaveOccasionQuoteAsync(db,tx,quoteInput,addLines,actor,null,line.OrderItemId,ct);
        await tx.CommitAsync(ct);
        return quote;
    }

    private static async Task RequireSampleSupplementCheckoutAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        OccasionQuoteView quote,CancellationToken ct)
    {
        if(!DirectSample(quote.Category) && !(AllowsSampleSupplement(quote.Category) && quote.Lines.Any(line=>IsOccasionSupplementLine(line.Kind)))) return;
        var parent=await db.QuerySingleOrDefaultAsync<SampleParentRow>(new CommandDefinition("""
            SELECT b.OrderId,b.OrderItemId,o.ShopOrderKey FROM dbo.OccasionQuote q JOIN dbo.OccasionOrderLine b ON b.OrderItemId=q.ParentItemId
            JOIN dbo.ShopOrder o ON o.Id=b.OrderId WHERE q.QuoteKey=@QuoteKey FOR UPDATE OF o
            """,new{quote.QuoteKey},tx,cancellationToken:ct));
        if(parent is null) throw OccasionConflict("固定价主单须从对应样品直接购买。");
        var order=await LockOccasionOrderAsync(db,tx,parent.ShopOrderKey,quote.Buyer,ct);
        if(await EventDisputedAsync(db,tx,order.Id,ct) ||
            await ReadSampleHandoffAsync(db,tx,parent.OrderItemId,ct) is not {ConfirmedAt:not null,WorkKey:null})
            throw OccasionConflict("原服务已开始或有争议，不能补收加价。");
    }

    private sealed record SampleParentRow(long OrderId,long OrderItemId,Guid ShopOrderKey);

    internal async Task<SampleServiceHandoff> RecordSampleHandoffAsync(Guid key,Guid lineKey,Guid actor,
        SampleServiceHandoffInput input,DateTimeOffset now,CancellationToken ct,string? requiredCategory=null)
    {
        if(input.Key==Guid.Empty) throw new ShopRegistrationException("交接凭据编号无效。",400);
        var label=CleaningText(input.Label,100);
        var note=CleaningText(input.Note,1000);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var (order,line)=await LockSampleLineAsync(db,tx,key,lineKey,actor,seller:true,ct);
        if(requiredCategory is not null && order.Category!=requiredCategory) throw OccasionMissing();
        if(now.UtcDateTime>order.DueAt || order.Category is "S20" or "S32" && now.UtcDateTime<line.StartsAt)
            throw OccasionConflict("当前时间与约定交接档期不符。");
        if(order.Category is "S21" or "S24" or "S26" && (now.UtcDateTime<line.StartsAt || now.UtcDateTime>=line.EndsAt))
            throw OccasionConflict("到访签到须在本次预约时段内登记。");
        if(order.Category is "S20" or "S21" or "S24" or "S26")
            await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var count=await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionServiceHandoff(OrderItemId,HandoffKey,Label,ConditionNote,HandoffAt)
            VALUES(@OrderItemId,@Key,@label,@note,@at) ON CONFLICT DO NOTHING
            """,new{line.OrderItemId,input.Key,label,note,at=now.UtcDateTime},tx,cancellationToken:ct));
        if(count!=1) throw OccasionConflict("本明细或原件编号已登记，不能重复收取。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ServiceHandoff",actor,null,new{lineKey,input.Key,label,note},ct);
        var handoff=(await ReadSampleHandoffAsync(db,tx,line.OrderItemId,ct))!;
        await tx.CommitAsync(ct);
        return handoff;
    }

    internal async Task<SampleServiceHandoff> ReadSampleHandoffAsync(Guid key,Guid lineKey,Guid actor,bool seller,CancellationToken ct,bool review=false)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        var line=await RequiredOccasionLineAsync(db,tx,order.Id,lineKey,ct);
        if(!IsSampleService(order.Category) || seller && line.CurrentWorker!=actor)
            throw OccasionMissing();
        if(!seller) await RequireOccasionReadAsync(db,tx,key,order.Buyer,actor,review,ct);
        var handoff=await ReadSampleHandoffAsync(db,tx,line.OrderItemId,ct) ?? throw OccasionMissing();
        await tx.CommitAsync(ct);
        return handoff;
    }

    internal async Task<Guid> ConfirmSampleHandoffAsync(Guid key,Guid lineKey,Guid buyer,Guid handoffKey,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var (order,line)=await LockSampleLineAsync(db,tx,key,lineKey,buyer,seller:false,ct);
        if(order.Category=="S20" && now.UtcDateTime>order.DueAt)
            throw OccasionConflict("本单委托履约期限已过。");
        if(order.Category=="S20" && await DelegationDeadlineAsync(db,tx,order,ct) is not null
            && !await HasDelegationFileAsync(db,tx,order.Id,"material",null,ct))
            throw OccasionConflict("请由原客户上传本单材料并授权承办人查看，再确认交接。");
        if(order.Category is "S21" or "S24" or "S26" && now.UtcDateTime>=line.EndsAt)
            throw OccasionConflict("本次到访已超过约定时段。");
        var changed=await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.OccasionServiceHandoff SET ConfirmedAt=clock_timestamp()
            WHERE OrderItemId=@OrderItemId AND HandoffKey=@handoffKey AND ConfirmedAt IS NULL
            """,new{line.OrderItemId,handoffKey},tx,cancellationToken:ct));
        if(changed!=1) throw OccasionConflict("请确认本件现有交接凭据。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ConfirmServiceHandoff",buyer,null,new{lineKey,handoffKey},ct);
        await tx.CommitAsync(ct);
        return handoffKey;
    }

    internal async Task<Guid> RecordSampleWorkAsync(Guid key,Guid lineKey,Guid actor,SampleServiceWorkInput input,DateTimeOffset now,
        CancellationToken ct,string? requiredCategory=null)
    {
        if(input.Key==Guid.Empty) throw new ShopRegistrationException("作业凭据编号无效。",400);
        var note=CleaningText(input.Note,1000);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var (order,line)=await LockSampleLineAsync(db,tx,key,lineKey,actor,seller:true,ct);
        if(requiredCategory is not null && order.Category!=requiredCategory) throw OccasionMissing();
        if(order.Category=="S20" && now.UtcDateTime>order.DueAt)
            throw OccasionConflict("本单委托履约期限已过。");
        if(order.Category is "S21" or "S24" or "S26" && now.UtcDateTime>=line.EndsAt)
            throw OccasionConflict("本次到访已超过约定时段。");
        if(order.Category is "S20" or "S21" or "S24" or "S26")
            await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var supplement=await ReadSampleSupplementAsync(db,tx,line.OrderItemId,ct);
        if(supplement is not null && (supplement.Paid!=supplement.Total || supplement.Total is null || supplement.Refunded!=0))
            throw OccasionConflict("已提出的加价须经客户确认并付款后才可登记作业。");
        if(order.Category=="S26") await RequireMaintenanceWorkChargesAsync(db,tx,supplement,input.MaintenanceCharges,ct);
        else if(input.MaintenanceCharges is not null) throw OccasionConflict("维修人工及配件明细仅用于月度巡检。");
        int changed;
        try
        {
            changed=await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.OccasionServiceHandoff SET WorkKey=@Key,WorkNote=@note,WorkedAt=clock_timestamp()
                WHERE OrderItemId=@OrderItemId AND ConfirmedAt IS NOT NULL AND WorkKey IS NULL
                """,new{line.OrderItemId,input.Key,note},tx,cancellationToken:ct));
        }
        catch(PostgresException error) when(error.SqlState==PostgresErrorCodes.UniqueViolation)
        {
            throw OccasionConflict("此作业凭据编号已在其他明细使用。");
        }
        if(changed!=1) throw OccasionConflict("交接尚未确认或已提交作业记录。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ServiceWork",actor,null,new{lineKey,input.Key,note,input.MaintenanceCharges},ct);
        await tx.CommitAsync(ct);
        return input.Key;
    }

    private static async Task<(OccasionOrderCore Order,OccasionOrderLine Line)> LockSampleLineAsync(
        NpgsqlConnection db,NpgsqlTransaction tx,Guid key,Guid lineKey,Guid actor,bool seller,CancellationToken ct)
    {
        var order=await LockOccasionOrderAsync(db,tx,key,seller?null:actor,ct);
        var line=await RequiredOccasionLineAsync(db,tx,order.Id,lineKey,ct);
        if(!IsSampleService(order.Category) || IsPreparedFood(order.Category) || order.Category=="S27" || IsOccasionSupplementLine(line.Kind) || seller && line.CurrentWorker!=actor) throw OccasionMissing();
        if(await EventDisputedAsync(db,tx,order.Id,ct)) throw OccasionConflict("争议期间暂停作业和验收。");
        return (order,line);
    }

    private static async Task<SampleServiceHandoff?> ReadSampleHandoffAsync(NpgsqlConnection db,NpgsqlTransaction tx,long itemId,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<SampleServiceHandoff>(new CommandDefinition("""
            SELECT HandoffKey,Label,ConditionNote,HandoffAt,ConfirmedAt,WorkKey,WorkNote,WorkedAt,PostedAt
            FROM dbo.OccasionServiceHandoff WHERE OrderItemId=@itemId
            """,new{itemId},tx,cancellationToken:ct));

    private static async Task<SampleSupplement?> ReadSampleSupplementAsync(NpgsqlConnection db,NpgsqlTransaction tx,long itemId,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<SampleSupplement>(new CommandDefinition("""
            SELECT o.Id,o.ShopOrderKey,o.PayableAmount AS Total,o.ConfirmedPaidAmount AS Paid,o.RefundedAmount AS Refunded,
                a.State FROM dbo.OccasionQuote q LEFT JOIN dbo.OccasionOrder a ON a.QuoteKey=q.QuoteKey
            LEFT JOIN dbo.ShopOrder o ON o.Id=a.OrderId
            WHERE q.ParentItemId=@itemId AND q.DeclinedAt IS NULL
            """,new{itemId},tx,cancellationToken:ct));

    private sealed record SampleSupplement(long? Id,Guid? ShopOrderKey,decimal? Total,decimal? Paid,decimal? Refunded,string? State);

    private static async Task PostSampleLineAsync(NpgsqlConnection db,NpgsqlTransaction tx,OccasionOrderCore order,
        Guid orderKey,OccasionOrderLine line,Guid actor,CancellationToken ct,bool settleSupplement=true)
    {
        await ShopSales.PostStocklessItemsAsync(db,tx,order.Id,orderKey,
            [new(line.OrderItemId,line.UnitsDelivered!.Value)],IsPreparedFood(order.Category)?"确认单份餐饮自取":"确认交还服务明细",
            false,actor,ct,line.LineKey);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.OccasionServiceHandoff SET PostedAt=clock_timestamp() WHERE OrderItemId=@OrderItemId
            """,new{line.OrderItemId},tx,cancellationToken:ct));
        if(settleSupplement) await PostSampleSupplementAsync(db,tx,line.OrderItemId,actor,ct);
    }

    private static async Task PostSampleSupplementAsync(NpgsqlConnection db,NpgsqlTransaction tx,long itemId,Guid actor,CancellationToken ct)
    {
        var supplement=await ReadSampleSupplementAsync(db,tx,itemId,ct);
        if(supplement is {Id:{ } id,ShopOrderKey:{ } key,State:"Open",Paid:>0})
        {
            var items=(await db.QueryAsync<ShopSalesDeliveryRequestLine>(new CommandDefinition("""
                SELECT l.OrderItemId,i.Quantity FROM dbo.OccasionOrderLine l JOIN dbo.ShopOrderItem i ON i.Id=l.OrderItemId
                WHERE l.OrderId=@id ORDER BY l.OrderItemId
                """,new{id},tx,cancellationToken:ct))).ToArray();
            await ShopSales.PostStocklessItemsAsync(db,tx,id,key,items,"确认追加项目随原服务交付",true,actor,ct);
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.OccasionOrder SET State='Complete' WHERE OrderId=@id",
                new{id},tx,cancellationToken:ct));
        }
    }

    private static async Task<decimal> ResolveSampleSupplementsAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        OccasionOrderLine[] lines,HashSet<Guid> retained,Guid? disputeId,Guid actor,CancellationToken ct)
    {
        decimal total=0;
        foreach(var line in lines)
        {
            var supplement=await ReadSampleSupplementAsync(db,tx,line.OrderItemId,ct);
            if(supplement is not {Id:{ } id,State:"Open"}) continue;
            var paid=await db.ExecuteScalarAsync<decimal>(new CommandDefinition("""
                SELECT ConfirmedPaidAmount FROM dbo.ShopOrder WHERE Id=@id FOR UPDATE
                """,new{id},tx,cancellationToken:ct));
            if(paid==0)
            {
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.ShopOrder SET OrderStatus=4,UpdatedOnUtc=clock_timestamp(),RowVersion=RowVersion+1
                    WHERE Id=@id AND OrderStatus=1 AND PaymentStatus=0
                    """,new{id},tx,cancellationToken:ct));
                continue;
            }
            if(retained.Contains(line.LineKey) || disputeId is null)
                throw OccasionConflict("请先核对本件的加价交付和争议凭据。");
            var refundKey=Guid.NewGuid();
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.OccasionRefund(OrderId,DisputeId,RefundKey,Amount) VALUES(@id,@disputeId,@refundKey,@paid);
                UPDATE dbo.OccasionOrder SET State='RefundPending' WHERE OrderId=@id
                """,new{id,disputeId,refundKey,paid},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"OccasionRefund",refundKey,"ApproveSupplementRefund",actor,null,new{line.LineKey,paid,disputeId},ct);
            total+=paid;
        }
        return total;
    }

    internal async Task<Guid> DeclineSampleSupplementAsync(Guid quoteKey,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var changed=await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.OccasionQuote SET DeclinedAt=clock_timestamp()
            WHERE QuoteKey=@quoteKey AND Buyer=@buyer AND ParentItemId IS NOT NULL AND ApprovedAt IS NULL AND DeclinedAt IS NULL
            """,new{quoteKey,buyer},tx,cancellationToken:ct));
        if(changed!=1) throw OccasionConflict("加价已处理或不属于当前客户。");
        await ShopAuditWriter.WriteAsync(db,tx,"OccasionQuote",quoteKey,"DeclineServiceSupplement",buyer,null,null,ct);
        await tx.CommitAsync(ct);
        return quoteKey;
    }
}
