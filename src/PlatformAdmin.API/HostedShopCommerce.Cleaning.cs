using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record CleaningOfferInput(Guid OfferId,string Name,string WorkScope,string AddressPrefix,Guid Worker,
    DateTimeOffset StartsAt,decimal Price,decimal ExtraPrice);
internal sealed record CleaningQuote(Guid OfferId,string Name,string WorkScope,string AddressPrefix,DateTime StartsAt,
    decimal Price,decimal ExtraPrice,int PackageMinutes,int ExtraMinutes);
internal sealed record CleaningCheckoutInput(Guid RequestId,string Address,decimal ExpectedTotal);
internal sealed record CleaningExtraCheckout(Guid RequestId,Guid ExtraKey,decimal ExpectedTotal);
internal sealed record CleaningReportInput(string Note);
internal sealed record CleaningResolution(int AcceptedMinutes,string Reason);
internal sealed record CleaningView(Guid OrderKey,string State,DateTime StartsAt,DateTime? StartedAt,DateTime? FinishedAt,
    Guid? ReportKey,int? ReportedMinutes,int? AcceptedMinutes,string? ReportNote,Guid? ExtraKey,Guid? ExtraOrderKey,
    decimal ExtraPrice,bool ExtraPaid,string WorkScope);
internal sealed record CleaningReport(Guid ReportKey,int ReportedMinutes,DateTimeOffset FinishedAt);

public sealed partial class HostedShopCommerce
{
    internal const int CleaningPackageMinutes=120;
    internal const int CleaningExtraMinutes=30;

    internal async Task<CleaningQuote?> ReadCleaningQuoteAsync(Guid offerId,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<CleaningQuote>(new CommandDefinition("""
            SELECT f.OfferId,f.Name,f.WorkScope,f.AddressPrefix,f.StartsAt,f.Price,f.ExtraPrice,
                @packageMinutes AS PackageMinutes,@extraMinutes AS ExtraMinutes
            FROM dbo.CleaningOffer f CROSS JOIN dbo.ShopInstance s WHERE f.OfferId=@offerId AND f.StartsAt>@now
                AND s.Id=1 AND s.IsActive AND (s.OwnerGlobalPersonId=f.Worker
                    OR EXISTS(SELECT 1 FROM dbo.ShopStaff WHERE GlobalPersonId=f.Worker AND IsActive))
            """,new{offerId,now,packageMinutes=CleaningPackageMinutes,extraMinutes=CleaningExtraMinutes},cancellationToken:ct));
    }

    internal async Task<CleaningOfferInput> PublishCleaningAsync(CleaningOfferInput input,Guid actor,DateTimeOffset now,CancellationToken ct)
    {
        var offer=input with
        {
            Name=CleaningText(input.Name,150),WorkScope=CleaningText(input.WorkScope,600),
            AddressPrefix=CleaningText(input.AddressPrefix,120),StartsAt=input.StartsAt.ToUniversalTime()
        };
        if(offer.OfferId==Guid.Empty || offer.Worker==Guid.Empty || offer.StartsAt<=now ||
           !CleaningPrice(offer.Price) || !CleaningPrice(offer.ExtraPrice))
            throw new ShopRegistrationException("请选择未来档期、服务人员及按分计价的套餐与加项。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        if(!await IsCourierStaffAsync(db,tx,offer.Worker,actor,ct))
            throw new ShopRegistrationException("请选择本店有效的服务人员。",409);
        if(await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.CleaningOffer(OfferId,Name,WorkScope,AddressPrefix,Worker,StartsAt,Price,ExtraPrice,PublishedBy)
            VALUES(@OfferId,@Name,@WorkScope,@AddressPrefix,@Worker,@StartsAt,@Price,@ExtraPrice,@actor) ON CONFLICT DO NOTHING
            """,new{offer.OfferId,offer.Name,offer.WorkScope,offer.AddressPrefix,offer.Worker,offer.StartsAt,offer.Price,offer.ExtraPrice,actor},
            tx,cancellationToken:ct))!=1)
            throw new ShopRegistrationException("该档期报价编号已登记。",409);
        await ShopAuditWriter.WriteAsync(db,tx,"CleaningOffer",offer.OfferId,"Publish",actor,null,
            new{offer.Worker,offer.StartsAt,offer.Price,offer.ExtraPrice},ct);
        await tx.CommitAsync(ct);
        return offer;
    }

    internal async Task<StoreOrder> CheckoutCleaningAsync(string subject,Guid buyer,Guid offerId,CleaningCheckoutInput input,
        DateTimeOffset now,CancellationToken ct)
    {
        var address=CleaningText(input.Address,300);
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{offerId,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var offer=await db.QuerySingleOrDefaultAsync<CleaningOfferRow>(new CommandDefinition("""
                SELECT OfferId,Name,AddressPrefix,Worker,StartsAt,Price FROM dbo.CleaningOffer WHERE OfferId=@offerId
                """,new{offerId},tx,cancellationToken:ct))
                ?? throw new ShopRegistrationException("该保洁档期不存在。",404);
            if(offer.StartsAt<=now.UtcDateTime || offer.Worker==buyer || offer.Price!=input.ExpectedTotal
                || !address.StartsWith(offer.AddressPrefix,StringComparison.Ordinal))
                throw new ShopRegistrationException("请重新确认上门范围、价格和可预约时段。",409);
            await RequireWorkerSlotAsync(db,tx,offer.Worker,offer.StartsAt,offer.StartsAt.AddMinutes(CleaningPackageMinutes),null,ct);
            var owner=await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1",
                transaction:tx,cancellationToken:ct));
            if(!await IsCourierStaffAsync(db,tx,offer.Worker,owner,ct))
                throw new ShopRegistrationException("该档期服务人员已变化，请另选时段。",409);
            var orderId=await InsertStocklessServiceOrderAsync(db,tx,input.RequestId,subject,buyer,offerId,offer.Name,
                offer.Price,CleaningPackageMinutes,hash,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.CleaningBooking(OrderId,OfferId,Address) VALUES(@orderId,@offerId,@address)
                """,new{orderId,offerId,address},tx,cancellationToken:ct));
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    internal async Task<StoreOrder> CheckoutCleaningExtraAsync(string subject,Guid buyer,Guid orderKey,CleaningExtraCheckout input,
        DateTimeOffset now,CancellationToken ct)
    {
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{orderKey,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var booking=await LockCleaningAsync(db,tx,orderKey,ct);
            var end=booking.StartsAt.AddMinutes(CleaningPackageMinutes);
            if(booking.Buyer!=buyer) throw new ShopRegistrationException("找不到本人的保洁订单。",404);
            if(booking.State!="Working" || booking.Disputed || booking.ExtraKey!=input.ExtraKey || input.ExtraKey==Guid.Empty
                || booking.ExtraOrderId.HasValue || booking.ExtraPrice!=input.ExpectedTotal || now.UtcDateTime>=end)
                throw new ShopRegistrationException("加项报价已变化或不能确认，请重新核对。",409);
            await RequireWorkerSlotAsync(db,tx,booking.Worker,end,end.AddMinutes(CleaningExtraMinutes),booking.Id,ct);
            var extraOrder=await InsertStocklessServiceOrderAsync(db,tx,input.RequestId,subject,buyer,booking.OfferId,
                "保洁延时半小时",booking.ExtraPrice,CleaningExtraMinutes,hash,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.CleaningBooking SET ExtraOrderId=@extraOrder WHERE OrderId=@Id;
                UPDATE dbo.ShopOrder SET StockPaymentDeadline=least(StockPaymentDeadline,@end) WHERE Id=@extraOrder
                """,new{booking.Id,extraOrder,end},tx,cancellationToken:ct));
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    private static async Task<bool> StocklessCheckoutReplayAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid requestId,
        string subject,byte[] hash,CancellationToken ct)
    {
        if(requestId==Guid.Empty) throw new ShopRegistrationException("请填写订单提交编号。",400);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@requestId AS text),751028905))",
            new{requestId},tx,cancellationToken:ct));
        var prior=await db.QuerySingleOrDefaultAsync<PriorRequest>(new CommandDefinition("""
            SELECT Subject,RequestHash,ShopOrderId FROM dbo.HostedCheckoutRequest WHERE RequestId=@requestId
            """,new{requestId},tx,cancellationToken:ct));
        if(prior is null) return false;
        if(prior.Subject!=subject || !CryptographicOperations.FixedTimeEquals(prior.RequestHash,hash))
            throw new ShopRegistrationException("该订单提交编号已用于其他内容。",409);
        return true;
    }

    private static async Task<long> InsertStocklessServiceOrderAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid requestId,string subject,
        Guid buyer,Guid offerId,string name,decimal price,int minutes,byte[] hash,CancellationToken ct,
        string auditAction="CleaningCheckout")
    {
        var id=await InsertStocklessOrderHeaderAsync(db,tx,requestId,subject,buyer,price,hash,ct);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal,TrackInventorySnapshot,NetPaidAllocation)
            VALUES(@id,@offerId,@name,round(@price/@minutes,4),@minutes,@price,false,@price)
            """,new{id,offerId,name,price,minutes},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",requestId,auditAction,buyer,null,new{offerId,Quantity=minutes,price},ct);
        return id;
    }

    private static async Task<long> InsertStocklessOrderHeaderAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        Guid requestId,string subject,Guid buyer,decimal price,byte[] hash,CancellationToken ct)
    {
        if(await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
                SELECT DefaultCurrencyCode FROM dbo.ShopInstance WHERE Id=1 AND IsActive
                """,transaction:tx,cancellationToken:ct))!="CNY")
            throw new ShopRegistrationException("本店当前无法收取人民币服务费。",409);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.Customer(GlobalPersonId) VALUES(@buyer) ON CONFLICT(GlobalPersonId) DO NOTHING
            """,new{buyer},tx,cancellationToken:ct));
        var id=await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
            INSERT INTO dbo.ShopOrder(ShopOrderKey,PlatformOrderGroupKey,PlatformShopOrderKey,CustomerId,GlobalPersonId,
                OrderNumber,CurrencyCode,Subtotal,PayableAmount,OrderStatus,PaymentStatus,ShippingAddressJson,StockPaymentDeadline)
            SELECT @requestId,@requestId,@requestId,c.Id,@buyer,@number,'CNY',@price,@price,1,0,'{}',
                clock_timestamp()+interval '15 minutes' FROM dbo.Customer c WHERE c.GlobalPersonId=@buyer AND c.Status=1 RETURNING Id
            """,new{requestId,buyer,number="C"+requestId.ToString("N").ToUpperInvariant(),price},tx,cancellationToken:ct))
            ?? throw new ShopRegistrationException("当前客户不能在本店下单。",403);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.HostedCheckoutRequest(RequestId,Subject,RequestHash,ShopOrderId) VALUES(@requestId,@subject,@hash,@id)
            """,new{id,requestId,subject,hash},tx,cancellationToken:ct));
        return id;
    }

    private static async Task RequireWorkerSlotAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid worker,
        DateTime start,DateTime end,long? excluded,CancellationToken ct,long? excludedCrew=null,long? excludedOccasionLine=null)
    {
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@worker AS text),751028907))",
            new{worker},tx,cancellationToken:ct));
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.CleaningBooking b JOIN dbo.CleaningOffer f ON f.OfferId=b.OfferId
                JOIN dbo.ShopOrder o ON o.Id=b.OrderId LEFT JOIN dbo.ShopOrder x ON x.Id=b.ExtraOrderId
                WHERE f.Worker=@worker AND (@excluded::bigint IS NULL OR b.OrderId<>@excluded)
                AND (o.OrderStatus IN (2,6) OR (o.OrderStatus=1 AND o.StockPaymentDeadline>clock_timestamp()))
                AND f.StartsAt<@end AND f.StartsAt+interval '120 minutes'+CASE WHEN x.OrderStatus IN (2,6)
                    OR (x.OrderStatus=1 AND x.StockPaymentDeadline>clock_timestamp()) THEN interval '30 minutes'
                    ELSE interval '0 minutes' END>@start)
            OR EXISTS(SELECT 1 FROM dbo.CrewAssignment a JOIN dbo.CrewOrder b ON b.OrderId=a.OrderId
                JOIN dbo.CrewQuote q ON q.QuoteId=b.QuoteId JOIN dbo.ShopOrder o ON o.Id=b.OrderId
                LEFT JOIN dbo.ShopOrder e ON e.Id=b.ExtraOrderId
                WHERE a.Worker=@worker AND (@excludedCrew::bigint IS NULL OR b.OrderId<>@excludedCrew)
                AND (o.OrderStatus IN (2,6) OR (o.OrderStatus=1 AND o.StockPaymentDeadline>clock_timestamp()))
                AND q.StartsAt<@end AND q.StartsAt+make_interval(mins=>q.MinutesPerWorker+CASE WHEN b.ExtraWorker=@worker
                    AND (e.OrderStatus IN (2,6) OR (e.OrderStatus=1 AND e.StockPaymentDeadline>clock_timestamp()))
                    THEN b.ExtraMinutes ELSE 0 END)>@start)
            OR EXISTS(SELECT 1 FROM dbo.OccasionOrderLine a JOIN dbo.ShopOrder o ON o.Id=a.OrderId
                JOIN dbo.OccasionQuoteLine l ON l.LineKey=a.LineKey
                WHERE a.CurrentWorker=@worker AND (@excludedOccasionLine::bigint IS NULL OR a.OrderItemId<>@excludedOccasionLine)
                AND l.Kind NOT IN ('Garment','Design','MealBatch','Supplement','MaintenanceLabor','MaintenancePart','HotDish','RiceMeal','RiceMain','RiceStaple','RiceSide','NoodleBowl','DumplingPortion','DumplingPieces','DumplingTail')
                AND a.StartsAt<@end AND a.EndsAt>@start AND a.GardenReleasedAt IS NULL
                AND o.OrderStatus IN (1,2,6)
                AND (l.Kind NOT IN ('PetCare','CleaningTask','DelegationReceipt','HomeCareVisit','InspectionPoint','GardenVisit','MaintenanceVisit','BoardingDay') OR o.OrderStatus<>1 OR o.StockPaymentDeadline>clock_timestamp())
                AND NOT (l.Kind='BoardingDay' AND EXISTS(SELECT 1 FROM dbo.OccasionBoardingCustody c
                    WHERE c.OrderId=a.OrderId AND c.ReturnConfirmedAt IS NOT NULL AND c.ReturnOfferedAt<=@start)))
            """,new{worker,start,end,excluded,excludedCrew,excludedOccasionLine},tx,cancellationToken:ct)))
            throw new ShopRegistrationException("服务人员在该时段已有预约，请另选档期。",409);
    }

    private static bool CleaningPrice(decimal value) => value is >0 and <=99999999999999m && decimal.Round(value,2)==value;
    private static string CleaningText(string? value,int limit)
    {
        var text=value?.Trim();
        return !string.IsNullOrEmpty(text) && text.Length<=limit && !text.Any(char.IsControl) ? text
            : throw new ShopRegistrationException("请填写有效的上门地址、服务内容或履约说明。",400);
    }
    private sealed record CleaningOfferRow(Guid OfferId,string Name,string AddressPrefix,Guid Worker,DateTime StartsAt,decimal Price);
}
