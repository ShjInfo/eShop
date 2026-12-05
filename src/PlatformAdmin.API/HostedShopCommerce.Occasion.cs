using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record OccasionQuoteInput(Guid QuoteKey,string Category,Guid Buyer,string Title,string Location,DateTimeOffset DueAt,OccasionLineInput[] Lines,
    Guid? DraftKey=null,DateTimeOffset? AuthorizationUntil=null,OccasionCareAccess? CareAccess=null,DateTimeOffset? MaintenancePeriodStart=null,Guid? MaintenancePreviousOrderKey=null);
internal sealed record OccasionLineInput(Guid LineKey,string Kind,string Terms,Guid Worker,DateTimeOffset StartsAt,DateTimeOffset EndsAt,
    int Units,decimal UnitPrice,string? MaterialDisposition);
internal sealed record OccasionQuoteView(Guid QuoteKey,string Category,Guid Buyer,string Title,string Location,DateTime DueAt,DateTime? ApprovedAt)
{
    public OccasionLine[] Lines { get; init; }=[];
    public MaintenanceQuoteTerms? Maintenance { get; init; }
    public decimal Total=>Lines.Sum(x=>x.Units*x.UnitPrice);
}
internal sealed record OccasionLine(Guid LineKey,string Kind,string Terms,Guid Worker,DateTime StartsAt,DateTime EndsAt,int Units,decimal UnitPrice,string? MaterialDisposition);
internal sealed record DelegationWaitTerms(int IncludedWaitMinutes,decimal WaitUnitPrice);
internal sealed record OccasionApproval(decimal ExpectedTotal);
internal sealed record OccasionCheckout(Guid RequestId,decimal ExpectedTotal);

public sealed partial class HostedShopCommerce
{
    private const string OccasionLineColumns="LineKey,Kind,Terms,Worker,StartsAt,EndsAt,Units,UnitPrice,MaterialDisposition";

    internal async Task<OccasionQuoteView> PublishOccasionAsync(Guid actor,OccasionQuoteInput input,DateTimeOffset now,CancellationToken ct)
    {
        if(input.QuoteKey==Guid.Empty || input.Buyer==Guid.Empty || input.Buyer==actor || input.Lines is null || input.Lines.Length is <1 or >16)
            throw new ShopRegistrationException("请指定客户和具体服务明细。",400);
        var sample=IsSampleService(input.Category);
        var lines=input.Lines.Select(line=>ValidateOccasionLine(line,input.Buyer,now,input.DueAt)).ToArray();
        var kinds=lines.Select(x=>x.Kind).ToHashSet();
        var complete=input.Category switch
        {
            "S15"=>kinds.SetEquals(["Reception"]),
            "S16"=>kinds.SetEquals(["Hosting","Performance"]),
            "S17"=>kinds.SetEquals(["Coverage","Photo"]),
            "S18"=>kinds.SetEquals(["Setup","Teardown","Material"])
                && lines.Where(line=>line.Kind=="Setup").Max(line=>line.EndsAt)<=lines.Where(line=>line.Kind=="Teardown").Min(line=>line.StartsAt),
            "S19"=>kinds.SetEquals(["CleaningTask"]),
            "S20"=>lines.Length==1 && lines[0].Kind=="DelegationReceipt" && lines[0].Units==1,
            "S21"=>kinds.SetEquals(["HomeCareVisit"]) && lines.All(line=>line.Units==1),
            "S23"=>kinds.SetEquals(["InspectionPoint"]) && lines.All(line=>line.Units==1),
            "S24"=>kinds.SetEquals(["GardenVisit"]) && lines.All(line=>line.Units==1),
            "S26"=>kinds.SetEquals(["MaintenanceVisit"]) && lines.All(line=>line.Units==1),
            "S27"=>kinds.SetEquals(["BoardingDay"]) && lines.All(line=>line.Units==1),
            "S30"=>kinds.SetEquals(["Design"]) && lines.All(line=>line.Units==1),
            "S31"=>kinds.SetEquals(["MealBatch"]),
            _=>false
        };
        if(!complete || lines.Select(line=>line.LineKey).Distinct().Count()!=lines.Length
            || (!sample || input.Category is "S19" or "S21" or "S23" or "S24" or "S26") && lines.Any(line=>lines.Any(other=>other.LineKey!=line.LineKey && (other.Worker==line.Worker || input.Category is "S21" or "S24")
                && line.StartsAt<other.EndsAt && line.EndsAt>other.StartsAt)))
            throw new ShopRegistrationException("服务明细不齐、编号重复、人员时段重叠或布撤场次序不符。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var draft=sample && input.DraftKey is {} draftKey ? await ReadSampleServiceDraftAsync(db,tx,draftKey,input.Category,ct) : null;
        if(sample && draft is null || !sample && input.DraftKey.HasValue)
            throw new ShopRegistrationException("报价须关联本类可用样例草稿。",400);
        DelegationWaitTerms? waitTerms=null;
        OccasionCareAccessView? carePlan=null;
        if(input.Category=="S19")
        {
            var unit=draft!.Fields["billing"];
            var unitPrice=SamplePrice(draft,"unit_fee");
            if(lines.Sum(line=>line.Units)!=SampleCount(draft,"quantity") || lines.Any(line=>line.UnitPrice!=unitPrice)
                || unit is "台" or "区域" && (lines.Any(line=>line.Units!=1) || lines.Select(line=>line.Terms).Distinct().Count()!=lines.Length))
                throw new ShopRegistrationException("请按草稿计价单位、数量及单价报价。设备和区域须分别登记。",409);
            var scope=draft.Fields["scope"];
            var acceptance=draft.Fields["acceptance"];
            lines=lines.Select(line=>line with{Terms=$"{line.Terms} / {line.Units} {unit}\n{scope}\n验收：{acceptance}"}).ToArray();
        }
        if(input.Category=="S20")
        {
            var plan=draft!;
            if(plan.Fields["delivery"]!="递交并取得回执" || lines[0].UnitPrice!=SamplePrice(plan,"base_fee")
                || input.AuthorizationUntil is not {} until || until<input.DueAt)
                throw OccasionConflict("请核对基础费、递交回执和覆盖履约期限的授权。");
            waitTerms=new(SampleCount(plan,"wait_minutes"),SamplePrice(plan,"wait_fee"));
            var terms=$"{lines[0].Terms}\n范围：{plan.Fields["scope"]}\n授权：{plan.Fields["authorization"]}\n"
                +$"授权截止：{until.ToUniversalTime():O}\n交付：递交并取得回执\n"
                +$"含等候 {waitTerms.IncludedWaitMinutes} 分钟，超时每分钟 {waitTerms.WaitUnitPrice:F2} 元";
            lines[0]=lines[0] with{Terms=terms};
        }
        if(input.Category=="S21")
        {
            var plan=draft!;
            var minutes=SampleCount(plan,"minutes");
            var price=SamplePrice(plan,"visit_fee");
            if(lines.Length!=SampleCount(plan,"visits") || lines.Any(line=>line.UnitPrice!=price
                    || line.EndsAt-line.StartsAt!=TimeSpan.FromMinutes(minutes))
                || input.CareAccess is not {} access || access.KeyHandoffReference==Guid.Empty)
                throw OccasionConflict("请按草稿核对到访次数、每次时长、单价和钥匙交接编号。");
            carePlan=new(CleaningText(access.VisitAddress,240),access.KeyHandoffReference,plan.Fields["scope"],plan.Fields["handover"]);
            input=input with{Location="上门照护"};
            // Access details belong to the visit-access endpoint. The order keeps the agreed count and duration.
            lines=lines.Select((line,index)=>line with
            {
                Terms=$"第 {index+1} 次上门照护 / {plan.Fields["pets"]} 只宠物 / {minutes} 分钟"
            }).ToArray();
        }
        else if(input.CareAccess is not null)
            throw OccasionConflict("地址及钥匙交接仅可用于上门照护。");
        if(input.Category=="S23")
        {
            var plan=draft!;
            var price=SamplePrice(plan,"point_fee");
            var pointNames=lines.Select(line=>line.Terms.Normalize(NormalizationForm.FormKC).Trim());
            if(lines.Length!=SampleCount(plan,"points") || lines.Any(line=>line.UnitPrice!=price)
                || pointNames.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=lines.Length)
                throw OccasionConflict("请按草稿核对独立点位数和单价；同一点位只可出现在一条明细中。");
            lines=lines.Select(line=>line with
            {
                Terms=$"{line.Terms} / 1 点位\n范围：{plan.Fields["scope"]}\n档期：{plan.Fields["schedule"]}\n交付：{plan.Fields["delivery"]}"
            }).ToArray();
        }
        if(input.Category=="S24") lines=ValidateGardenPackage(draft!,input.DueAt,now,lines);
        if(input.Category=="S27") lines=ValidateBoardingQuote(draft!,input.DueAt,lines);
        if(input.Category=="S26") lines=ValidateMaintenancePeriod(draft!,input,lines);
        else if(input.MaintenancePeriodStart.HasValue || input.MaintenancePreviousOrderKey.HasValue)
            throw OccasionConflict("服务月及续单关联仅用于月度巡检。");
        if(input.Category=="S31" && (lines.Sum(line=>line.Units)<SampleCount(draft!,"minimum") ||
            lines.Sum(line=>line.Units)!=SampleCount(draft!,"quantity")))
            throw new ShopRegistrationException("请按已约定预订份数与最低起订量拆分批次。",400);
        if(input.Category=="S31" && SamplePrice(draft!,"prepayment")!=0)
            throw new ShopRegistrationException("本次隔离团餐仅支持全额确认后付款。",409);
        var owner=await CrewOwnerAsync(db,tx,ct);
        foreach(var worker in lines.Select(x=>x.Worker).Distinct())
            await RequireCrewWorkerAsync(db,tx,worker,owner,ct);
        var result=await SaveOccasionQuoteAsync(db,tx,input,lines,actor,draft?.Revision,null,ct,waitTerms,carePlan);
        if(input.Category=="S26")
            result=result with{Maintenance=await SaveMaintenanceQuoteTermsAsync(db,tx,input,draft!,ct)};
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task<OccasionQuoteView> SaveOccasionQuoteAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        OccasionQuoteInput input,OccasionLine[] lines,Guid actor,long? revision,long? parentItem,CancellationToken ct,
        DelegationWaitTerms? waitTerms=null,OccasionCareAccessView? carePlan=null)
    {
        var title=CleaningText(input.Title,160);
        var location=CleaningText(input.Location,240);
        var added=await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionQuote(QuoteKey,Category,Buyer,Title,Location,DueAt,PublishedBy,DraftKey,DraftRevision,ParentItemId,IncludedWaitMinutes,WaitUnitPrice,AuthorizationUntil,InspectionPhotoRequired)
            VALUES(@QuoteKey,@Category,@Buyer,@title,@location,@due,@actor,@DraftKey,@revision,@parentItem,@included,@waitPrice,@authorizationUntil,@photoRequired) ON CONFLICT DO NOTHING
            """,new{input.QuoteKey,input.Category,input.Buyer,title,location,due=input.DueAt.UtcDateTime,actor,input.DraftKey,revision,parentItem,
                included=waitTerms?.IncludedWaitMinutes,waitPrice=waitTerms?.WaitUnitPrice,authorizationUntil=input.Category=="S20"?input.AuthorizationUntil?.UtcDateTime:null,
                photoRequired=input.Category=="S23"},tx,cancellationToken:ct));
        if(added!=1) throw OccasionConflict("报价编号已经使用。");
        if(carePlan is {} access)
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.OccasionCareAccess(QuoteKey,VisitAddress,KeyHandoffReference,CareInstructions,HandoffInstructions)
                VALUES(@QuoteKey,@VisitAddress,@KeyHandoffReference,@CareInstructions,@HandoffInstructions)
                """,new{input.QuoteKey,access.VisitAddress,access.KeyHandoffReference,access.CareInstructions,access.HandoffInstructions},tx,cancellationToken:ct));
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.OccasionQuoteLine WHERE LineKey=ANY(@keys))
            """,new{keys=lines.Select(x=>x.LineKey).ToArray()},tx,cancellationToken:ct)))
            throw OccasionConflict("已有同编号服务明细。");
        await db.ExecuteAsync("""
            INSERT INTO dbo.OccasionQuoteLine(LineKey,QuoteKey,Kind,Terms,Worker,StartsAt,EndsAt,Units,UnitPrice,MaterialDisposition)
            VALUES(@LineKey,@QuoteKey,@Kind,@Terms,@Worker,@StartsAt,@EndsAt,@Units,@UnitPrice,@MaterialDisposition)
            """,lines.Select(line=>new{input.QuoteKey,line.LineKey,line.Kind,line.Terms,line.Worker,line.StartsAt,line.EndsAt,
                line.Units,line.UnitPrice,line.MaterialDisposition}),tx);
        var quote=await ReadOccasionQuoteCoreAsync(db,tx,input.QuoteKey,false,ct);
        await ShopAuditWriter.WriteAsync(db,tx,"OccasionQuote",quote.QuoteKey,"Publish",actor,null,new{quote.Total,quote.Category},ct);
        return quote;
    }

    internal async Task<OccasionQuoteView> ReadOccasionQuoteAsync(Guid key,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var quote=await ReadOccasionQuoteCoreAsync(db,tx,key,false,ct);
        if(quote.Buyer!=buyer) throw OccasionMissing();
        await tx.CommitAsync(ct);
        return quote;
    }

    internal async Task<OccasionQuoteView> ApproveOccasionAsync(Guid key,Guid buyer,OccasionApproval input,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var quote=await ReadOccasionQuoteCoreAsync(db,tx,key,true,ct);
        if(quote.Buyer!=buyer) throw OccasionMissing();
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT DeclinedAt IS NOT NULL FROM dbo.OccasionQuote WHERE QuoteKey=@key",new{key},tx,cancellationToken:ct)))
            throw OccasionConflict("客户已拒绝此加价。");
        ConfirmOccasionPrice(quote,input.ExpectedTotal,now);
        if(quote.ApprovedAt is null)
        {
            if(quote.Category=="S26" && quote.Lines.Any(line=>IsOccasionSupplementLine(line.Kind)))
                await RequireSampleSupplementCheckoutAsync(db,tx,quote,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.OccasionQuote SET ApprovedAt=clock_timestamp() WHERE QuoteKey=@key
                """,new{key},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"OccasionQuote",key,"Approve",buyer,null,new{quote.Total},ct);
        }
        var updated=await ReadOccasionQuoteCoreAsync(db,tx,key,false,ct);
        await tx.CommitAsync(ct);
        return updated;
    }

    internal async Task<StoreOrder> CheckoutOccasionAsync(Guid key,Guid buyer,string subject,OccasionCheckout input,
        DateTimeOffset now,CancellationToken ct)
    {
        if(input.RequestId==Guid.Empty) throw new ShopRegistrationException("订单编号无效。",400);
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{operation="OccasionCheckout",key,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var quote=await ReadOccasionQuoteCoreAsync(db,tx,key,true,ct);
            if(quote.Buyer!=buyer) throw OccasionMissing();
            ConfirmOccasionPrice(quote,input.ExpectedTotal,now);
            if(quote.ApprovedAt is null || await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.OccasionOrder WHERE QuoteKey=@key)
                """,new{key},tx,cancellationToken:ct)))
                throw OccasionConflict("报价须经客户确认，已成交报价不能重复下单。");
            await RequireSampleSupplementCheckoutAsync(db,tx,quote,ct);
            if(quote.Maintenance?.PreviousOrderKey is {} previous)
                await RequireMaintenanceRenewalCheckoutAsync(db,tx,previous,buyer,ct);
            await BookOccasionAsync(db,tx,quote,buyer,subject,input.RequestId,hash,ct);
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    private async Task BookOccasionAsync(NpgsqlConnection db,NpgsqlTransaction tx,OccasionQuoteView quote,Guid buyer,
        string subject,Guid requestId,byte[] hash,CancellationToken ct)
    {
            var owner=await CrewOwnerAsync(db,tx,ct);
            foreach(var line in quote.Lines.OrderBy(x=>x.Worker).ThenBy(x=>x.StartsAt))
            {
                await RequireCrewWorkerAsync(db,tx,line.Worker,owner,ct);
                if(!IsPreparedFood(quote.Category) && (!IsSampleService(quote.Category) || line.Kind is "PetCare" or "CleaningTask" or "DelegationReceipt" or "HomeCareVisit" or "InspectionPoint" or "GardenVisit" or "MaintenanceVisit" or "BoardingDay"))
                    await RequireWorkerSlotAsync(db,tx,line.Worker,line.StartsAt,line.EndsAt,null,ct);
            }
            if(quote.Category=="S18") await RequireOccasionVenueAsync(db,tx,quote,ct);
            var key=quote.QuoteKey;
            var id=await InsertStocklessOrderHeaderAsync(db,tx,requestId,subject,buyer,quote.Total,hash,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.OccasionOrder(OrderId,QuoteKey) VALUES(@id,@key)
                """,new{id,key},tx,cancellationToken:ct));
            foreach(var line in quote.Lines)
            {
                await db.ExecuteAsync(new CommandDefinition("""
                    WITH item AS (
                        INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal,
                            TrackInventorySnapshot,NetPaidAllocation)
                        VALUES(@id,@LineKey,@name,@UnitPrice,@Units,@UnitPrice*@Units,false,@UnitPrice*@Units) RETURNING Id
                    )
                    INSERT INTO dbo.OccasionOrderLine(OrderItemId,OrderId,LineKey,CurrentWorker,CurrentTerms,StartsAt,EndsAt)
                    SELECT Id,@id,@LineKey,@Worker,@Terms,@StartsAt,@EndsAt FROM item
                    """,new{id,line.LineKey,line.Worker,line.Terms,line.StartsAt,line.EndsAt,line.UnitPrice,line.Units,
                        name=$"{quote.Title} · {OccasionLineName(line.Kind)}"},tx,cancellationToken:ct));
            }
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",requestId,"OccasionCheckout",buyer,null,new{key,quote.Total},ct);
    }

    private static async Task RequireOccasionVenueAsync(NpgsqlConnection db,NpgsqlTransaction tx,OccasionQuoteView quote,CancellationToken ct)
    {
        var location=NormalizeReferralReference(quote.Location);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(@location,498802695))",
            new{location},tx,cancellationToken:ct));
        var others=await db.QueryAsync<OccasionVenueSlot>(new CommandDefinition("""
            SELECT q.Location,l.StartsAt,l.EndsAt FROM dbo.OccasionOrderLine l
            JOIN dbo.OccasionQuoteLine d ON l.LineKey=d.LineKey JOIN dbo.OccasionQuote q ON q.QuoteKey=d.QuoteKey
            JOIN dbo.ShopOrder o ON o.Id=l.OrderId
            WHERE d.Kind IN ('Setup','Teardown') AND o.OrderStatus IN (1,2,6) AND l.StartsAt<@end AND l.EndsAt>@start
            """,new{start=quote.Lines.Min(l=>l.StartsAt),end=quote.Lines.Max(l=>l.EndsAt)},tx,cancellationToken:ct));
        if(others.Any(other=>NormalizeReferralReference(other.Location)==location && quote.Lines.Any(line=>
            line.Kind is "Setup" or "Teardown" && line.StartsAt<other.EndsAt && line.EndsAt>other.StartsAt)))
            throw OccasionConflict("该场地已有重叠的布场或撤场安排。");
    }

    private sealed record OccasionVenueSlot(string Location,DateTime StartsAt,DateTime EndsAt);

    private static OccasionLine ValidateOccasionLine(OccasionLineInput line,Guid buyer,DateTimeOffset now,DateTimeOffset due)
    {
        if(line.LineKey==Guid.Empty || line.Worker==Guid.Empty || line.Worker==buyer || line.StartsAt<=now.AddMinutes(15)
            || line.EndsAt<=line.StartsAt || line.EndsAt>due || line.Units is <1 or >5000 || !ReferralPrice(line.UnitPrice)
            || line.Kind is not ("Reception" or "Hosting" or "Performance" or "Coverage" or "Photo" or "Setup" or "Teardown" or "Material" or "Design" or "MealBatch" or "CleaningTask" or "DelegationReceipt" or "HomeCareVisit" or "InspectionPoint" or "GardenVisit" or "MaintenanceVisit" or "BoardingDay")
            || line.Kind=="Coverage" && line.EndsAt-line.StartsAt!=TimeSpan.FromMinutes(line.Units)
            || line.Kind is "Reception" or "Hosting" or "Performance" or "Setup" or "Teardown" && line.Units!=1
            || (line.Kind=="Material"?line.MaterialDisposition is not ("Transfer" or "Rental"):line.MaterialDisposition is not null))
            throw new ShopRegistrationException("请核对服务人员、服务时间、计量单位、单价和材料归属。",400);
        return new(line.LineKey,line.Kind,CleaningText(line.Terms,500),line.Worker,line.StartsAt.UtcDateTime,
            line.EndsAt.UtcDateTime,line.Units,line.UnitPrice,line.MaterialDisposition);
    }

    private static void ConfirmOccasionPrice(OccasionQuoteView quote,decimal expected,DateTimeOffset now)
    {
        if(quote.Total!=expected || quote.Lines.Min(line=>line.StartsAt)<=now.UtcDateTime.AddMinutes(15))
            throw OccasionConflict("服务已超过下单时间或本次确认金额与报价不符。");
    }

    private static async Task<OccasionQuoteView> ReadOccasionQuoteCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,
        bool forUpdate,CancellationToken ct)
    {
        const string sql="SELECT QuoteKey,Category,Buyer,Title,Location,DueAt,ApprovedAt FROM dbo.OccasionQuote WHERE QuoteKey=@key";
        var row=await db.QuerySingleOrDefaultAsync<OccasionQuoteView>(new CommandDefinition(sql+(forUpdate?" FOR UPDATE":""),
            new{key},tx,cancellationToken:ct)) ?? throw OccasionMissing();
        var lines=await db.QueryAsync<OccasionLine>(new CommandDefinition($"""
            SELECT {OccasionLineColumns} FROM dbo.OccasionQuoteLine WHERE QuoteKey=@key ORDER BY StartsAt,LineKey
            """,new{key},tx,cancellationToken:ct));
        var maintenance=row.Category=="S26"?await ReadMaintenanceQuoteTermsAsync(db,tx,key,ct):null;
        return row with{Lines=lines.ToArray(),Maintenance=maintenance};
    }

    private static string OccasionLineName(string kind)=>kind switch
    {
        "Reception"=>"礼仪接待",
        "Hosting"=>"主持",
        "Performance"=>"节目演出",
        "Coverage"=>"现场拍摄（分钟）",
        "Photo"=>"交付作品（份）",
        "Setup"=>"布置",
        "Teardown"=>"撤场",
        "CleaningTask"=>"专项清洗",
        "DelegationReceipt"=>"代递材料及回执",
        "HomeCareVisit"=>"上门照护",
        "InspectionPoint"=>"门店巡检点位",
        "GardenVisit"=>"上门园艺养护",
        "MaintenanceVisit"=>"例行设备巡检",
        "BoardingDay"=>"宠物寄养日",
        "HotDish"=>"热菜自取（盘）",
        "RiceMeal"=>"米饭套餐自取（套）",
        "RiceMain"=>"套餐主菜",
        "RiceStaple"=>"套餐米饭",
        "RiceSide"=>"套餐配菜",
        "NoodleBowl"=>"面食自取（碗）",
        "DumplingPortion"=>"水饺自取（份）",
        "DumplingPieces"=>"水饺逐件分摊",
        "DumplingTail"=>"水饺最后一件分摊",
        "MaintenanceLabor"=>"维修人工（工时）",
        "MaintenancePart"=>"维修配件（件）",
        "Material"=>"材料",
        "Garment"=>"按件洗护",
        "Design"=>"设计交付",
        "MealBatch"=>"团餐批次",
        "PetCare"=>"宠物洗护",
        "Supplement"=>"客户确认的附加项目",
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
    private static ShopRegistrationException OccasionMissing()=>new("找不到本人可办理的礼艺报价或订单。",404);
    private static ShopRegistrationException OccasionConflict(string message)=>new(message,409);
}
