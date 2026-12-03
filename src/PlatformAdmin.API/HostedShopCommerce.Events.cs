using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record EventSessionInput(Guid SessionKey, string Category, string Title, string Location,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, int Capacity, decimal SeatPrice);
internal sealed record EventSessionView(Guid SessionKey, string Category, string Title, string Location,
    DateTime StartsAt, DateTime EndsAt, int Capacity, decimal SeatPrice, DateTime? CancelledAt, string? CancelReason);
internal sealed record EventRegistrationInput(Guid RequestId, decimal ExpectedAmount, string[] Attendees);
internal sealed record EventAdmissionInput(Guid AdmissionCode);
internal sealed record EventSeatView(Guid SeatKey, int SeatNumber, string AttendeeLabel,
    Guid? AdmissionCode, DateTime? CheckedInAt);
internal sealed record EventRegistrationView(Guid RegistrationKey, Guid SessionKey, string State, EventSeatView[] Seats, StoreOrder? Order);

public sealed partial class HostedShopCommerce
{
    private const string EventSessionColumns="""
        SessionKey,Category,Title,Location,StartsAt,EndsAt,Capacity,SeatPrice,CancelledAt,CancelReason
        """;

    internal async Task<EventSessionView> PublishEventSessionAsync(Guid actor, EventSessionInput input, DateTimeOffset now, CancellationToken ct)
    {
        if (input.SessionKey==Guid.Empty || input.Category is not ("S13" or "S14")
            || input.StartsAt<=now.AddMinutes(15) || input.EndsAt<=input.StartsAt
            || input.Capacity is <1 or >10000 || input.SeatPrice<0 || input.SeatPrice>100000
            || decimal.Round(input.SeatPrice,2)!=input.SeatPrice || input.Category=="S13" && input.SeatPrice==0)
            throw new ShopRegistrationException("请核对活动类型、报名开放时间、开始和结束时间、名额及逐席费用。",400);
        var title=CleaningText(input.Title,160);
        var location=CleaningText(input.Location,240);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var session=await db.QuerySingleOrDefaultAsync<EventSessionView>(new CommandDefinition($"""
            INSERT INTO dbo.EventSession(SessionKey,Category,Title,Location,StartsAt,EndsAt,Capacity,SeatPrice,PublishedBy)
            VALUES(@SessionKey,@Category,@title,@location,@starts,@ends,@Capacity,@SeatPrice,@actor)
            ON CONFLICT DO NOTHING RETURNING {EventSessionColumns}
            """,new{input.SessionKey,input.Category,title,location,starts=input.StartsAt.UtcDateTime,
                ends=input.EndsAt.UtcDateTime,input.Capacity,input.SeatPrice,actor},tx,cancellationToken:ct))
            ?? throw EventConflict("该场次已发布。");
        await ShopAuditWriter.WriteAsync(db,tx,"EventSession",session.SessionKey,"Publish",actor,null,session,ct);
        await tx.CommitAsync(ct);
        return session;
    }

    internal async Task<EventSessionView> ReadEventSessionAsync(Guid key,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<EventSessionView>(new CommandDefinition($"""
            SELECT {EventSessionColumns} FROM dbo.EventSession WHERE SessionKey=@key
            """,new{key},cancellationToken:ct)) ?? throw EventMissing();
    }

    internal async Task<EventRegistrationView> RegisterEventAsync(Guid key,Guid buyer,string subject,EventRegistrationInput input,
        DateTimeOffset now,bool hasGateway,CancellationToken ct)
    {
        if(input.RequestId==Guid.Empty || input.Attendees is null || input.Attendees.Length is <1 or >20)
            throw new ShopRegistrationException("请登记每位参加人，每笔最多 20 席。",400);
        var labels=input.Attendees.Select(label=>CleaningText(label,80)).ToArray();
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{key,input.ExpectedAmount,labels}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        await LockEventRegistrationRequestAsync(db,tx,input.RequestId,ct);
        var session=await LockEventSessionAsync(db,tx,key,ct);
        var existing=await db.QuerySingleOrDefaultAsync<EventRegistrationRow>(new CommandDefinition($"""
            SELECT {EventRegistrationColumns} FROM dbo.EventRegistration WHERE RegistrationKey=@RequestId
            """,new{input.RequestId},tx,cancellationToken:ct));
        if(existing is null)
        {
            var total=session.SeatPrice*labels.Length;
            if(session.CancelledAt.HasValue || session.StartsAt<=now.UtcDateTime.AddMinutes(15)
                || input.ExpectedAmount!=total)
                throw EventConflict("活动已停止报名或席位费用已发生变化，请重新核对。");
            if(total>0 && !hasGateway) throw new ShopRegistrationException("本店线上收付款暂不可用。",503);
            await db.ExecuteAsync(new CommandDefinition("""
                SELECT o.Id FROM dbo.EventRegistration r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
                WHERE r.SessionKey=@key AND r.State='Open' AND o.OrderStatus=1 ORDER BY o.Id FOR UPDATE OF o
                """,new{key},tx,cancellationToken:ct));
            var reserved=await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT count(*)::int FROM dbo.EventRegistration r
                JOIN dbo.EventSeat s ON s.RegistrationKey=r.RegistrationKey
                LEFT JOIN dbo.ShopOrder o ON o.Id=r.OrderId
                WHERE r.SessionKey=@key AND r.State IN ('Open','Complete') AND
                    (r.OrderId IS NULL OR o.OrderStatus IN (2,6) OR (o.OrderStatus=1 AND o.StockPaymentDeadline>clock_timestamp()))
                """,new{key},tx,cancellationToken:ct));
            if(reserved+labels.Length>session.Capacity) throw EventConflict("本场次剩余座位不足。");
            long? orderId=null;
            if(total>0)
            {
                if(await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
                    throw EventConflict("报名编号已用于其他订单。");
                orderId=await InsertStocklessServiceOrderAsync(db,tx,input.RequestId,subject,buyer,key,session.Title,
                    total,labels.Length,hash,ct,"EventRegistration");
            }
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.EventRegistration(RegistrationKey,SessionKey,Buyer,OrderId,RequestHash)
                VALUES(@RequestId,@key,@buyer,@orderId,@hash)
                """,new{input.RequestId,key,buyer,orderId,hash},tx,cancellationToken:ct));
            var seats=labels.Select((label,index)=>new{input.RequestId,number=index+1,key=Guid.NewGuid(),code=Guid.NewGuid(),label});
            await db.ExecuteAsync("""
                INSERT INTO dbo.EventSeat(RegistrationKey,SeatNumber,SeatKey,AdmissionCode,AttendeeLabel)
                VALUES(@RequestId,@number,@key,@code,@label)
                """,seats,tx);
            await ShopAuditWriter.WriteAsync(db,tx,"EventRegistration",input.RequestId,"Register",buyer,null,new{key,total,Seats=labels.Length},ct);
            existing=new(input.RequestId,key,buyer,orderId,hash,"Open");
        }
        if(existing.Buyer!=buyer || !CryptographicOperations.FixedTimeEquals(existing.RequestHash,hash))
            throw EventConflict("该报名编号已用于其他操作。");
        var result=await ReadEventRegistrationCoreAsync(db,tx,existing,subject,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<EventRegistrationView> ReadEventRegistrationAsync(Guid key,Guid buyer,string subject,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var registration=await ReadEventRegistrationRowAsync(db,tx,key,ct);
        if(registration.Buyer!=buyer) throw EventMissing();
        var result=await ReadEventRegistrationCoreAsync(db,tx,registration,subject,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<EventSeatView> CheckInEventSeatAsync(Guid key,Guid seat,Guid actor,EventAdmissionInput input,
        DateTimeOffset now,CancellationToken ct)
    {
        if(input.AdmissionCode==Guid.Empty) throw new ShopRegistrationException("请扫描该席位的核销码。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var first=await ReadEventRegistrationRowAsync(db,tx,key,ct);
        var session=await LockEventSessionAsync(db,tx,first.SessionKey,ct);
        if(first.OrderId.HasValue)
        {
            var order=await DisputeOrderAsync(db,tx,key,null,ct);
            if(order.ConfirmedPaidAmount<=0 || await EventDisputedAsync(db,tx,order.Id,ct))
                throw EventConflict("票款未到账或该报名存在待处理的争议。");
        }
        var registration=await ReadEventRegistrationRowAsync(db,tx,key,ct);
        if(registration.Buyer==actor) throw new ShopRegistrationException("不能核销本人购买的席位。",403);
        if(registration.State!="Open" || session.CancelledAt.HasValue || now.UtcDateTime<session.StartsAt || now.UtcDateTime>=session.EndsAt)
            throw EventConflict("当前场次没有开放核销。");
        var entry=await db.QuerySingleOrDefaultAsync<EventSeatView>(new CommandDefinition("""
            UPDATE dbo.EventSeat SET CheckedInAt=@when,CheckedInBy=@actor
            WHERE RegistrationKey=@key AND SeatKey=@seat AND AdmissionCode=@AdmissionCode AND CheckedInAt IS NULL
            RETURNING SeatKey,SeatNumber,AttendeeLabel,null::uuid AS AdmissionCode,CheckedInAt
            """,new{key,seat,input.AdmissionCode,actor,when=now.UtcDateTime},tx,cancellationToken:ct))
            ?? throw EventConflict("该席位核销码无效或已核销。");
        await ShopAuditWriter.WriteAsync(db,tx,"EventRegistration",key,"CheckInSeat",actor,null,new{entry.SeatKey,entry.CheckedInAt},ct);
        await tx.CommitAsync(ct);
        return entry;
    }

    private static Task LockEventRegistrationRequestAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid requestKey,CancellationToken ct)=>
        db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@requestKey AS text),498802693))",
            new{requestKey},tx,cancellationToken:ct));

    private static async Task<EventSessionView> LockEventSessionAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<EventSessionView>(new CommandDefinition($"""
            SELECT {EventSessionColumns} FROM dbo.EventSession WHERE SessionKey=@key FOR UPDATE
            """,new{key},tx,cancellationToken:ct)) ?? throw EventMissing();

    private const string EventRegistrationColumns="RegistrationKey,SessionKey,Buyer,OrderId,RequestHash,State";
    private static async Task<EventRegistrationRow> ReadEventRegistrationRowAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<EventRegistrationRow>(new CommandDefinition($"""
            SELECT {EventRegistrationColumns} FROM dbo.EventRegistration WHERE RegistrationKey=@key
            """,new{key},tx,cancellationToken:ct)) ?? throw EventMissing();

    private static async Task<EventRegistrationView> ReadEventRegistrationCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        EventRegistrationRow registration,string subject,CancellationToken ct)
    {
        var order=registration.OrderId is null?null:await ReadOrderAsync(db,tx,subject,registration.RegistrationKey,ct);
        if(registration.OrderId.HasValue && order is null) throw EventMissing();
        var active=registration.State=="Open" && (order is null || order.PaymentStatus==2)
            && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.EventSession WHERE SessionKey=@SessionKey AND CancelledAt IS NULL)
                """,new{registration.SessionKey},tx,cancellationToken:ct));
        var seats=(await db.QueryAsync<EventSeatView>(new CommandDefinition("""
            SELECT SeatKey,SeatNumber,AttendeeLabel,CASE WHEN @active AND CheckedInAt IS NULL THEN AdmissionCode END AS AdmissionCode,CheckedInAt
            FROM dbo.EventSeat WHERE RegistrationKey=@RegistrationKey ORDER BY SeatNumber
            """,new{registration.RegistrationKey,active},tx,cancellationToken:ct))).ToArray();
        return new(registration.RegistrationKey,registration.SessionKey,registration.State,seats,order);
    }

    private static Task<bool> EventDisputedAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,CancellationToken ct)=>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.HostedOrderDispute WHERE OrderId=@orderId
                AND (Decision IS NULL OR ApprovedRefund>0 AND RefundKey IS NULL))
            """,new{orderId},tx,cancellationToken:ct));

    private static ShopRegistrationException EventMissing()=>new("找不到该活动场次或本人报名。",404);
    private static ShopRegistrationException EventConflict(string message)=>new(message,409);
    private sealed record EventRegistrationRow(Guid RegistrationKey,Guid SessionKey,Guid Buyer,long? OrderId,byte[] RequestHash,string State);
}
