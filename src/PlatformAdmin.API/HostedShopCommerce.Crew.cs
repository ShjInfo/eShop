using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record CrewQuoteInput(Guid QuoteId,string Category,Guid Buyer,string Scope,DateTimeOffset StartsAt,
    int MinutesPerWorker,decimal HourlyRate,Guid WorkerA,Guid? WorkerB,decimal? PackagePrice=null,string? ConsultationMode=null,string? WorkLocation=null);
internal sealed record CrewQuote(Guid QuoteId,string Category,string Scope,DateTime StartsAt,int MinutesPerWorker,
    decimal HourlyRate,Guid WorkerA,Guid? WorkerB,decimal WorkerCharge,string? CancellationPolicy,string? ConsultationMode,string? WorkLocation)
{
    public decimal Total => (WorkerB.HasValue?2:1)*WorkerCharge;
    public string? CancellationTerms => CancellationPolicy is null ? null :
        "预约开始前取消可全额原路退，开始后的差额按双方确认或复核的实际分钟比例结算，零交付全退。";
}
internal sealed record CrewCheckout(Guid RequestId,decimal ExpectedTotal);
internal sealed record CrewExtraInput(Guid Worker,int Minutes,string Reason);
internal sealed record CrewExtra(Guid ExtraKey,Guid Worker,int Minutes,string Reason,decimal Amount);
internal sealed record CrewExtraCheckout(Guid RequestId,Guid ExtraKey,decimal ExpectedTotal);
internal sealed record CrewReportInput(int Minutes,int ExtraMinutes,string Note);
internal sealed record CrewReport(Guid Worker,Guid ReportKey,int Minutes,int ExtraMinutes,string Note);
internal sealed record CrewAssignmentView(Guid Worker,Guid? ReportKey,int? Minutes,int? ExtraMinutes,string? Note,
    Guid? ReportedBy,DateTime? ReportedAt,DateTime? ConfirmedAt,int? SettledMinutes,int? SettledExtra,DateTime? CheckedInAt,DateTime? CheckedOutAt);
internal sealed record CrewOrderView(Guid OrderKey,string State,bool Disputed,CrewQuote Quote,CrewExtra? Extra,
    CrewAssignmentView[] Assignments);
internal sealed record CrewAccepted(Guid ReportKey,int Minutes,int ExtraMinutes);
internal sealed record CrewResolution(CrewAccepted[] Workers,string Reason);
internal sealed record CrewSettlement(decimal EarnedAmount,decimal RefundAmount,HostedShopCommerce.ServiceRefundPart[] Refunds);

public sealed partial class HostedShopCommerce
{
    private const string CrewQuoteColumns="q.QuoteId,q.Category,q.Scope,q.StartsAt,q.MinutesPerWorker,q.HourlyRate,q.WorkerA,q.WorkerB,q.WorkerCharge,q.CancellationPolicy,q.ConsultationMode,q.WorkLocation";
    private const string CrewAssignmentColumns="""
        a.Worker,a.ReportKey,a.Minutes,a.ExtraWorked AS ExtraMinutes,a.Note,a.ReportedBy,a.ReportedAt,a.ConfirmedAt,
        a.SettledMinutes,a.SettledExtra,a.CheckedInAt,a.CheckedOutAt
        """;

    internal async Task<CrewQuote> PublishCrewAsync(CrewQuoteInput input,Guid actor,DateTimeOffset now,CancellationToken ct)
    {
        var scope=CleaningText(input.Scope,500);
        var consultation=input.Category=="S07";
        var validConsultation=input.Buyer==Guid.Empty && input.WorkerB is null && input.MinutesPerWorker==30
            && input.PackagePrice is >=0.50m and <=5000m && decimal.Round(input.PackagePrice.Value,2)==input.PackagePrice
            && input.ConsultationMode is "remote" or "onSite";
        var validCrew=input.Category is "S05" or "S06" && input.Buyer!=Guid.Empty && input.Buyer!=actor
            && input.WorkerB is {} b && b!=Guid.Empty && b!=input.WorkerA && input.Buyer!=input.WorkerA && input.Buyer!=b
            && input.MinutesPerWorker is >=30 and <=480 && input.PackagePrice is null && input.ConsultationMode is null;
        if(input.QuoteId==Guid.Empty || input.WorkerA==Guid.Empty || input.StartsAt<=now
            || !(consultation?validConsultation:validCrew)
            || (!consultation && (input.HourlyRate is <1 or >10000 || decimal.Round(input.HourlyRate,2)!=input.HourlyRate)))
            throw new ShopRegistrationException("请核对商品类目、人员、预约档期及计费条款。",400);
        var hourlyRate=consultation?input.PackagePrice!.Value*2:input.HourlyRate;
        var location=!consultation || input.ConsultationMode=="onSite" ? CleaningText(input.WorkLocation,300) : null;
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var owner=await CrewOwnerAsync(db,tx,ct);
        await RequireCrewWorkerAsync(db,tx,input.WorkerA,owner,ct);
        if(input.WorkerB is {} other) await RequireCrewWorkerAsync(db,tx,other,owner,ct);
        var approval=consultation ? await RequireConsultantAsync(db,tx,input.WorkerA,input.StartsAt.UtcDateTime.AddMinutes(30),ct) : (Guid?)null;
        var quote=await db.QuerySingleOrDefaultAsync<CrewQuote>(new CommandDefinition($"""
            INSERT INTO dbo.CrewQuote AS q(QuoteId,Category,Buyer,Scope,StartsAt,MinutesPerWorker,HourlyRate,WorkerA,WorkerB,
                CancellationPolicy,ConsultationMode,WorkLocation)
            VALUES(@QuoteId,@Category,@buyer,@scope,@startsAt,@MinutesPerWorker,@hourlyRate,@WorkerA,@WorkerB,
                @policy,@ConsultationMode,@location)
            ON CONFLICT DO NOTHING RETURNING {CrewQuoteColumns}
            """,new{input.QuoteId,input.Category,buyer=consultation?(Guid?)null:input.Buyer,scope,startsAt=input.StartsAt.UtcDateTime,
                input.MinutesPerWorker,hourlyRate,input.WorkerA,input.WorkerB,policy=consultation?ConsultationPolicy:null,input.ConsultationMode,location},tx,cancellationToken:ct)) ?? throw CrewConflict("报价编号已使用。");
        await ShopAuditWriter.WriteAsync(db,tx,"CrewQuote",quote.QuoteId,"Publish",actor,null,new{quote,approval},ct);
        await tx.CommitAsync(ct);
        return quote;
    }

    internal async Task<CrewQuote?> ReadCrewQuoteAsync(Guid quoteId,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<CrewQuote>(new CommandDefinition($"""
            SELECT {CrewQuoteColumns} FROM dbo.CrewQuote q WHERE q.QuoteId=@quoteId AND (q.Buyer=@buyer OR q.Buyer IS NULL AND q.WorkerA<>@buyer)
                AND (q.Category<>'S07' OR EXISTS(SELECT 1 FROM dbo.ConsultationProvider p WHERE p.Worker=q.WorkerA
                    AND p.Active AND p.ApprovedUntil>=q.StartsAt+interval '30 minutes'))
            """,new{quoteId,buyer},cancellationToken:ct));
    }

    internal async Task<StoreOrder> CheckoutCrewAsync(Guid quoteId,Guid buyer,string subject,CrewCheckout input,
        DateTimeOffset now,CancellationToken ct)
    {
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{operation="CrewCheckout",quoteId,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var quote=await db.QuerySingleOrDefaultAsync<CrewQuote>(new CommandDefinition($"""
                SELECT {CrewQuoteColumns} FROM dbo.CrewQuote q WHERE q.QuoteId=@quoteId AND (q.Buyer=@buyer OR q.Buyer IS NULL AND q.WorkerA<>@buyer) FOR UPDATE
                """,new{quoteId,buyer},tx,cancellationToken:ct)) ?? throw CrewMissing();
            if(quote.Total!=input.ExpectedTotal || quote.StartsAt<=now.UtcDateTime || await db.ExecuteScalarAsync<bool>(
                new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.CrewOrder WHERE QuoteId=@quoteId)",
                    new{quoteId},tx,cancellationToken:ct)))
                throw CrewConflict("请核对预付上限、可购买档期和原报价。");
            var owner=await CrewOwnerAsync(db,tx,ct);
            var workers=quote.WorkerB is {} other ? new[]{quote.WorkerA,other}.Order().ToArray() : [quote.WorkerA];
            var approval=quote.Category=="S07"
                ? await RequireConsultantAsync(db,tx,quote.WorkerA,quote.StartsAt.AddMinutes(quote.MinutesPerWorker),ct) : (Guid?)null;
            foreach(var worker in workers)
            {
                await RequireCrewWorkerAsync(db,tx,worker,owner,ct);
                await RequireWorkerSlotAsync(db,tx,worker,quote.StartsAt,quote.StartsAt.AddMinutes(quote.MinutesPerWorker),null,ct);
            }
            var id=await InsertStocklessOrderHeaderAsync(db,tx,input.RequestId,subject,buyer,quote.Total,hash,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrder SET StockPaymentDeadline=least(StockPaymentDeadline,@StartsAt) WHERE Id=@id;
                INSERT INTO dbo.CrewOrder(OrderId,QuoteId,ProviderApprovalKey) VALUES(@id,@quoteId,@approval)
                """,new{id,quoteId,quote.StartsAt,approval},tx,cancellationToken:ct));
            var assignments=await db.QueryAsync<CrewItem>(new CommandDefinition("""
                INSERT INTO dbo.CrewAssignment(OrderId,Worker) SELECT @id,unnest(@workers) RETURNING Worker,ItemKey
                """,new{id,workers},tx,cancellationToken:ct));
            foreach(var a in assignments)
                await InsertCrewItemAsync(db,tx,id,a.ItemKey,quote.Scope+(quote.Category=="S07"?" · 咨询分钟":" · 人工分钟"),
                    quote.MinutesPerWorker,quote.WorkerCharge,ct);
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",input.RequestId,"CrewCheckout",buyer,null,quote,ct);
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    internal async Task<CrewOrderView> ReadCrewAsync(Guid key,Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var order=await ReadCrewBookingAsync(db,tx,key,ct);
        if(actor!=order.Buyer && actor!=order.Owner && actor!=order.WorkerA && actor!=order.WorkerB) throw CrewMissing();
        if(actor!=order.Buyer && !await IsCourierStaffAsync(db,tx,actor,order.Owner,ct)) throw CrewMissing();
        var assignments=await ReadCrewAssignmentsAsync(db,tx,order.Id,ct);
        var view=new CrewOrderView(key,order.State,order.Disputed,new(order.QuoteId,order.Category,order.Scope,order.StartsAt,
            order.MinutesPerWorker,order.HourlyRate,order.WorkerA,order.WorkerB,order.WorkerCharge,order.CancellationPolicy,order.ConsultationMode,order.WorkLocation),
            order.ExtraKey is {} extra ? new(extra,order.ExtraWorker!.Value,order.ExtraMinutes,order.ExtraReason!,order.ExtraCharge) : null,
            actor==order.Buyer || actor==order.Owner ? assignments : assignments.Where(a=>a.Worker==actor).ToArray());
        await tx.CommitAsync(ct);
        return view;
    }

    internal async Task<CrewExtra> ProposeCrewExtraAsync(Guid key,Guid actor,CrewExtraInput input,DateTimeOffset now,CancellationToken ct)
    {
        var reason=CleaningText(input.Reason,500);
        if(input.Minutes is <1 or >180) throw new ShopRegistrationException("请填写有效的加项分钟数。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockPaidCrewAsync(db,tx,key,ct);
        if(order.Category=="S07" || order.Disputed || order.ExtraKey.HasValue || !order.Includes(input.Worker)
            || now.UtcDateTime<order.StartsAt || now.UtcDateTime>=order.EndsAt)
            throw CrewConflict("只能在已付款班次的履约时段内提出指定人员的延时加项。");
        var extra=new CrewExtra(Guid.NewGuid(),input.Worker,input.Minutes,reason,CrewMoney(order.HourlyRate*input.Minutes/60));
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CrewOrder SET ExtraKey=@ExtraKey,ExtraWorker=@Worker,ExtraMinutes=@Minutes,ExtraReason=@Reason WHERE OrderId=@Id
            """,new{order.Id,extra.ExtraKey,extra.Worker,extra.Minutes,extra.Reason},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"CrewExtraOffer",actor,null,extra,ct);
        await tx.CommitAsync(ct);
        return extra;
    }

    internal async Task<StoreOrder> CheckoutCrewExtraAsync(Guid key,Guid buyer,string subject,CrewExtraCheckout input,
        DateTimeOffset now,CancellationToken ct)
    {
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{operation="CrewExtraCheckout",key,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var order=await LockPaidCrewAsync(db,tx,key,ct);
            if(order.Buyer!=buyer) throw CrewMissing();
            if(order.Disputed || order.ExtraOrderId.HasValue || order.ExtraKey!=input.ExtraKey
                || order.ExtraWorker is not {} worker || order.ExtraCharge!=input.ExpectedTotal || now.UtcDateTime>=order.EndsAt)
                throw CrewConflict("请核对客户确认的加项及预付金额。");
            await RequireCrewWorkerAsync(db,tx,worker,order.Owner,ct);
            await RequireWorkerSlotAsync(db,tx,worker,order.EndsAt,order.EndsAt.AddMinutes(order.ExtraMinutes),null,ct,order.Id);
            var id=await InsertStocklessOrderHeaderAsync(db,tx,input.RequestId,subject,buyer,order.ExtraCharge,hash,ct);
            await InsertCrewItemAsync(db,tx,id,input.ExtraKey,"用工延时加项 · 人工分钟",order.ExtraMinutes,order.ExtraCharge,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrder SET StockPaymentDeadline=least(StockPaymentDeadline,@EndsAt) WHERE Id=@id;
                UPDATE dbo.CrewOrder SET ExtraOrderId=@id WHERE OrderId=@baseId
                """,new{id,baseId=order.Id,order.EndsAt},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",input.RequestId,"CrewExtraCheckout",buyer,null,
                new{key,input.ExtraKey,input.ExpectedTotal,worker},ct);
        }
        var result=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return result!;
    }

    internal async Task<DateTime> StampCrewAsync(Guid key,Guid worker,bool checkout,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockPaidCrewAsync(db,tx,key,ct);
        if(!order.Includes(worker)) throw CrewMissing();
        await RequireCrewWorkerAsync(db,tx,worker,order.Owner,ct);
        if(order.Category=="S07") await RequireConsultantAsync(db,tx,worker,order.EndsAt,ct);
        var extraPaid=worker==order.ExtraWorker && await CrewExtraPaidAsync(db,tx,order,ct);
        var stamp=now.UtcDateTime;
        var endsAt=order.EndsAt.AddMinutes(extraPaid?order.ExtraMinutes:0);
        if(stamp<order.StartsAt || (!checkout && stamp>=endsAt))
            throw CrewConflict("签到须在本人已付款的预约时段内。");
        var recorded=await db.ExecuteScalarAsync<DateTime?>(new CommandDefinition(checkout ? """
            UPDATE dbo.CrewAssignment SET CheckedOutAt=@stamp WHERE OrderId=@Id AND Worker=@worker
                AND CheckedInAt<@stamp AND CheckedOutAt IS NULL AND ReportKey IS NULL RETURNING CheckedOutAt
            """ : """
            UPDATE dbo.CrewAssignment SET CheckedInAt=@stamp WHERE OrderId=@Id AND Worker=@worker
                AND CheckedInAt IS NULL AND ReportKey IS NULL RETURNING CheckedInAt
            """,new{order.Id,worker,stamp},tx,cancellationToken:ct))
            ?? throw CrewConflict("已有签到、签退记录，或签退时间未晚于签到。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,checkout?"CrewCheckOut":"CrewCheckIn",worker,null,new{recorded},ct);
        await tx.CommitAsync(ct);
        return recorded;
    }

    internal async Task<CrewReport> ReportCrewAsync(Guid key,Guid actor,Guid worker,CrewReportInput input,bool absent,
        DateTimeOffset now,CancellationToken ct)
    {
        var note=CleaningText(input.Note,1000);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockPaidCrewAsync(db,tx,key,ct);
        if(!order.Includes(worker) || (!absent && actor!=worker)) throw CrewMissing();
        if(!absent)
        {
            await RequireCrewWorkerAsync(db,tx,actor,order.Owner,ct);
            if(order.Category=="S07") await RequireConsultantAsync(db,tx,worker,order.EndsAt,ct);
        }
        var paidExtra=worker==order.ExtraWorker && await CrewExtraPaidAsync(db,tx,order,ct);
        var attendance=await db.QuerySingleAsync<CrewAttendance>(new CommandDefinition("""
            SELECT CheckedInAt,CheckedOutAt FROM dbo.CrewAssignment WHERE OrderId=@Id AND Worker=@worker
            """,new{order.Id,worker},tx,cancellationToken:ct));
        if(input.Minutes<0 || input.Minutes>order.MinutesPerWorker || input.ExtraMinutes<0
            || input.ExtraMinutes>(paidExtra?order.ExtraMinutes:0))
            throw CrewConflict("申报超过对应人员已付款的分钟上限。");
        if(absent)
        {
            if(attendance.CheckedInAt is not null) throw CrewConflict("已有本人签到，缺员须另核实。");
        }
        else
        {
            if(attendance.CheckedInAt is not {} checkIn || attendance.CheckedOutAt is not {} checkOut)
                throw CrewConflict("先完成本人签到和签退，再提交工时。");
            var reservedEnd=order.EndsAt.AddMinutes(paidExtra?order.ExtraMinutes:0);
            var billableEnd=checkOut<reservedEnd?checkOut:reservedEnd;
            var baseMinutes=Math.Max(0,((billableEnd<order.EndsAt?billableEnd:order.EndsAt)-checkIn).TotalMinutes);
            var extraMinutes=Math.Max(0,(billableEnd-(checkIn>order.EndsAt?checkIn:order.EndsAt)).TotalMinutes);
            if(input.Minutes>baseMinutes || input.ExtraMinutes>extraMinutes)
                throw CrewConflict("申报工时超过本人签到签退凭据对应的分钟数。");
        }
        if(now.UtcDateTime<order.EndsAt.AddMinutes(paidExtra?order.ExtraMinutes:0))
            throw CrewConflict("请在该人员的预约时段结束后提交工时。");
        if(worker==order.ExtraWorker && !paidExtra && order.ExtraOrderId is {} unpaid)
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrder SET OrderStatus=4,UpdatedOnUtc=clock_timestamp(),RowVersion=RowVersion+1
                WHERE Id=@unpaid AND OrderStatus=1 AND PaymentStatus=0
                """,new{unpaid},tx,cancellationToken:ct));
        var report=await db.QuerySingleOrDefaultAsync<CrewReport>(new CommandDefinition("""
            UPDATE dbo.CrewAssignment SET ReportKey=@reportKey,Minutes=@Minutes,ExtraWorked=@ExtraMinutes,Note=@note,
                ReportedBy=@actor,ReportedAt=clock_timestamp()
            WHERE OrderId=@Id AND Worker=@worker AND ReportKey IS NULL
            RETURNING Worker,ReportKey,Minutes,ExtraWorked AS ExtraMinutes,Note
            """,new{order.Id,worker,reportKey=Guid.NewGuid(),input.Minutes,input.ExtraMinutes,note,actor},tx,cancellationToken:ct))
            ?? throw CrewConflict("工时已提交，请通过原报告或争议处理。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,absent?"CrewReportAbsent":"CrewReport",actor,null,report,ct);
        await tx.CommitAsync(ct);
        return report;
    }

    internal async Task<Guid> ConfirmCrewAsync(Guid key,Guid buyer,Guid reportKey,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockPaidCrewAsync(db,tx,key,ct);
        if(order.Buyer!=buyer) throw CrewMissing();
        if(order.Disputed) throw CrewConflict("工时存在争议，待独立复核。");
        if(await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CrewAssignment SET ConfirmedAt=coalesce(ConfirmedAt,clock_timestamp()) WHERE OrderId=@Id AND ReportKey=@reportKey
            """,new{order.Id,reportKey},tx,cancellationToken:ct))!=1)
            throw CrewConflict("请核对本人订单的指定工时报告。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"CrewConfirmHours",buyer,null,new{reportKey},ct);
        await tx.CommitAsync(ct);
        return reportKey;
    }

    private static async Task<CrewBooking> LockPaidCrewAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)
    {
        await RequireCrewWritesAsync(db,tx,ct);
        await DisputeOrderAsync(db,tx,key,null,ct);
        var order=await ReadCrewBookingAsync(db,tx,key,ct);
        if(!order.Paid || order.State!="Booked") throw CrewConflict("班次尚未付清或已结算。");
        return order;
    }

    private static async Task<CrewBooking> ReadCrewBookingAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<CrewBooking>(new CommandDefinition($"""
            SELECT o.Id,o.GlobalPersonId AS Buyer,s.OwnerGlobalPersonId AS Owner,b.State,{CrewQuoteColumns},b.ExtraKey,b.ExtraWorker,
                coalesce(b.ExtraMinutes,0) AS ExtraMinutes,b.ExtraReason,b.ExtraOrderId,e.ShopOrderKey AS ExtraOrderKey,b.CancelledAt,
                (o.OrderStatus=2 AND o.PaymentStatus=2 AND o.ConfirmedPaidAmount=o.PayableAmount AND o.RefundedAmount=0) AS Paid,
                EXISTS(SELECT 1 FROM dbo.HostedOrderDispute d WHERE d.OrderId=b.OrderId AND d.Decision IS NULL) AS Disputed
            FROM dbo.CrewOrder b JOIN dbo.ShopOrder o ON o.Id=b.OrderId JOIN dbo.CrewQuote q ON q.QuoteId=b.QuoteId
            LEFT JOIN dbo.ShopOrder e ON e.Id=b.ExtraOrderId CROSS JOIN dbo.ShopInstance s
            WHERE s.Id=1 AND o.ShopOrderKey=@key
            """,new{key},tx,cancellationToken:ct)) ?? throw CrewMissing();

    private static async Task<CrewAssignmentView[]> ReadCrewAssignmentsAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,CancellationToken ct)=>
        (await db.QueryAsync<CrewAssignmentView>(new CommandDefinition($"""
            SELECT {CrewAssignmentColumns} FROM dbo.CrewAssignment a WHERE a.OrderId=@id ORDER BY a.Worker
            """,new{id},tx,cancellationToken:ct))).ToArray();

    private static Task InsertCrewItemAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,Guid key,string name,int minutes,
        decimal charge,CancellationToken ct)=>db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductKey,ProductName,Quantity,UnitPrice,LineTotal,TrackInventorySnapshot,NetPaidAllocation)
            VALUES(@id,@key,@name,@minutes,round(@charge/@minutes,4),@charge,false,@charge)
            """,new{id,key,name,minutes,charge},tx,cancellationToken:ct));

    private static Task<Guid> CrewOwnerAsync(NpgsqlConnection db,NpgsqlTransaction tx,CancellationToken ct)=>
        db.ExecuteScalarAsync<Guid>(new CommandDefinition("SELECT OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1",
            transaction:tx,cancellationToken:ct));

    private static async Task RequireCrewWorkerAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid worker,Guid owner,CancellationToken ct)
    {
        if(!await IsCourierStaffAsync(db,tx,worker,owner,ct))
            throw new ShopRegistrationException("该人员未获本店有效派工权限。",403);
    }

    private static async Task RequireCrewWritesAsync(NpgsqlConnection db,NpgsqlTransaction tx,CancellationToken ct)=>
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));

    private static async Task<bool> CrewExtraPaidAsync(NpgsqlConnection db,NpgsqlTransaction tx,CrewBooking order,CancellationToken ct)=>
        order.ExtraOrderId is {} extra && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT OrderStatus=2 AND PaymentStatus=2 AND ConfirmedPaidAmount=@ExtraCharge AND RefundedAmount=0
            FROM dbo.ShopOrder WHERE Id=@extra FOR UPDATE
            """,new{extra,order.ExtraCharge},tx,cancellationToken:ct));

    private static decimal CrewMoney(decimal value)=>decimal.Round(value,2,MidpointRounding.AwayFromZero);
    private static ShopRegistrationException CrewConflict(string message)=>new(message,409);
    private static ShopRegistrationException CrewMissing()=>new("找不到本人的用工报价或订单。",404);

    private sealed record CrewItem(Guid Worker,Guid ItemKey);
    private sealed record CrewAttendance(DateTime? CheckedInAt,DateTime? CheckedOutAt);
    private sealed record CrewBooking(long Id,Guid Buyer,Guid Owner,string State,Guid QuoteId,string Category,string Scope,
        DateTime StartsAt,int MinutesPerWorker,decimal HourlyRate,Guid WorkerA,Guid? WorkerB,decimal WorkerCharge,
        string? CancellationPolicy,string? ConsultationMode,string? WorkLocation,Guid? ExtraKey,Guid? ExtraWorker,int ExtraMinutes,string? ExtraReason,
        long? ExtraOrderId,Guid? ExtraOrderKey,DateTime? CancelledAt,bool Paid,bool Disputed)
    {
        public DateTime EndsAt=>StartsAt.AddMinutes(MinutesPerWorker);
        public decimal ExtraCharge=>CrewMoney(HourlyRate*ExtraMinutes/60);
        public bool Includes(Guid worker)=>worker==WorkerA || worker==WorkerB;
    }
}
