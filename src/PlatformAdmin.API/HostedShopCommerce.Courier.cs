using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record CourierOfferInput(Guid OfferId, string Name, string PickupAddress, string DropoffAddress,
    int RouteMeters, int MaxMeters, decimal Price);
internal sealed record CourierCheckout(Guid RequestId, string PickupAddress, string DropoffAddress, string ParcelNote, decimal ExpectedTotal);
internal sealed record CourierAssignment(Guid Rider);
internal sealed record CourierCancellation(string Reason);
internal sealed record CourierStep(string Action, string Evidence, Guid? Code);
internal sealed record CourierProof(Guid Id, string State, DateTime OccurredOnUtc);
internal sealed record CourierView(Guid OrderKey,string State,Guid? Rider,string PickupAddress,string DropoffAddress,
    string ParcelNote,int RouteMeters,decimal Price,Guid? RefundKey);

public sealed partial class HostedShopCommerce
{
    internal async Task<CourierOfferInput> PublishCourierAsync(CourierOfferInput input,Guid actor,CancellationToken ct)
    {
        if (input.OfferId==Guid.Empty || input.RouteMeters<=0 || input.RouteMeters>input.MaxMeters || input.MaxMeters>50000
            || input.Price is <=0 or >99999999999999m || decimal.Round(input.Price,2)!=input.Price)
            throw new ShopRegistrationException("请填写有效的固定路线、配送距离和整分服务价格。",400);
        var offer = input with {Name=CourierText(input.Name,150),PickupAddress=CourierText(input.PickupAddress,300),
            DropoffAddress=CourierText(input.DropoffAddress,300)};
        if (offer.PickupAddress==offer.DropoffAddress)
            throw new ShopRegistrationException("取件和送达地点须不同。",400);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        if (await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.CourierOffer(OfferId,Name,PickupAddress,DropoffAddress,RouteMeters,MaxMeters,Price,PublishedBy)
            VALUES(@OfferId,@Name,@PickupAddress,@DropoffAddress,@RouteMeters,@MaxMeters,@Price,@actor) ON CONFLICT DO NOTHING
            """,new{offer.OfferId,offer.Name,offer.PickupAddress,offer.DropoffAddress,offer.RouteMeters,offer.MaxMeters,offer.Price,actor},tx,cancellationToken:ct))==0)
        {
            if (await db.QuerySingleOrDefaultAsync<CourierOfferInput>(new CommandDefinition(ActiveCourierOffer,new{offer.OfferId},tx,cancellationToken:ct))!=offer)
                throw new ShopRegistrationException("该跑腿报价编号已用于其他内容。",409);
        }
        else
            await ShopAuditWriter.WriteAsync(db,tx,"CourierOffer",offer.OfferId,"Publish",actor,null,
                new {offer.Name,offer.RouteMeters,offer.MaxMeters,offer.Price},ct);
        await tx.CommitAsync(ct);
        return offer;
    }

    private const string ActiveCourierOffer = """
        SELECT OfferId,Name,PickupAddress,DropoffAddress,RouteMeters,MaxMeters,Price
        FROM dbo.CourierOffer WHERE OfferId=@offerId AND WithdrawnOnUtc IS NULL
        """;

    internal async Task<CourierOfferInput?> ReadCourierOfferAsync(Guid offerId,CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<CourierOfferInput>(new CommandDefinition(ActiveCourierOffer,new{offerId},cancellationToken:ct));
    }

    internal async Task<bool> WithdrawCourierOfferAsync(Guid offerId,Guid actor,CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        var changed=await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CourierOffer SET WithdrawnOnUtc=clock_timestamp() WHERE OfferId=@offerId AND WithdrawnOnUtc IS NULL
            """,new{offerId},tx,cancellationToken:ct))==1;
        if(changed)await ShopAuditWriter.WriteAsync(db,tx,"CourierOffer",offerId,"Withdraw",actor,null,null,ct);
        await tx.CommitAsync(ct);
        return changed;
    }

    internal async Task<StoreOrder> CheckoutCourierAsync(string subject,Guid buyer,Guid offerId,CourierCheckout input,CancellationToken ct)
    {
        if (input.RequestId==Guid.Empty) throw new ShopRegistrationException("请填写订单提交编号。",400);
        var pickup = CourierText(input.PickupAddress,300);
        var dropoff = CourierText(input.DropoffAddress,300);
        var parcel = CourierText(input.ParcelNote,200);
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{offerId,input}));
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@RequestId AS text),751028905))",
            input,tx,cancellationToken:ct));
        var prior = await db.QuerySingleOrDefaultAsync<PriorRequest>(new CommandDefinition("""
            SELECT Subject,RequestHash,ShopOrderId FROM dbo.HostedCheckoutRequest WHERE RequestId=@RequestId
            """,input,tx,cancellationToken:ct));
        if(prior is not null)
        {
            if(prior.Subject!=subject || !CryptographicOperations.FixedTimeEquals(prior.RequestHash,hash))
                throw new ShopRegistrationException("该订单提交编号已用于其他内容。",409);
        }
        else
        {
            var offer = await db.QuerySingleOrDefaultAsync<CourierOfferInput>(new CommandDefinition(
                ActiveCourierOffer+" FOR SHARE",new{offerId},tx,cancellationToken:ct))
                ?? throw new ShopRegistrationException("此路线未开放，请重新选择。",409);
            if(pickup!=offer.PickupAddress || dropoff!=offer.DropoffAddress || input.ExpectedTotal!=offer.Price)
                throw new ShopRegistrationException("取送地址或实付金额超出当前路线报价。",409);
            if(await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
                    SELECT DefaultCurrencyCode FROM dbo.ShopInstance WHERE Id=1 AND IsActive
                    """,transaction:tx,cancellationToken:ct))!="CNY")
                throw new ShopRegistrationException("本店当前无法收取人民币跑腿服务费。",409);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.Customer(GlobalPersonId) VALUES(@buyer) ON CONFLICT(GlobalPersonId) DO NOTHING
                """,new{buyer},tx,cancellationToken:ct));
            var orderId=await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
                INSERT INTO dbo.ShopOrder(ShopOrderKey,PlatformOrderGroupKey,PlatformShopOrderKey,CustomerId,GlobalPersonId,
                    OrderNumber,CurrencyCode,Subtotal,PayableAmount,OrderStatus,PaymentStatus,ShippingAddressJson,StockPaymentDeadline)
                SELECT @RequestId,@RequestId,@RequestId,c.Id,@buyer,@number,'CNY',@Price,@Price,1,0,'{}',
                    clock_timestamp()+interval '15 minutes' FROM dbo.Customer c WHERE c.GlobalPersonId=@buyer AND c.Status=1 RETURNING Id
                """,new{input.RequestId,buyer,number="R"+input.RequestId.ToString("N").ToUpperInvariant(),offer.Price},tx,cancellationToken:ct))
                ?? throw new ShopRegistrationException("当前客户不能在本店下单。",403);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal,TrackInventorySnapshot,NetPaidAllocation)
                VALUES(@orderId,@offerId,@Name,@Price,1,@Price,false,@Price);
                INSERT INTO dbo.CourierServiceOrder(OrderId,OfferId,ParcelNote) VALUES(@orderId,@offerId,@parcel);
                INSERT INTO dbo.HostedCheckoutRequest(RequestId,Subject,RequestHash,ShopOrderId) VALUES(@RequestId,@subject,@hash,@orderId)
                """,new{orderId,offerId,offer.Name,offer.Price,parcel,input.RequestId,subject,hash},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",input.RequestId,"CourierCheckout",buyer,null,
                new{offerId,offer.RouteMeters,offer.Price},ct);
        }
        var order = await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    internal async Task<CourierView?> ReadCourierAsync(Guid orderKey,Guid actor,CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<CourierView>(new CommandDefinition("""
            SELECT o.ShopOrderKey AS OrderKey,CASE WHEN o.OrderStatus=4 AND c.State='Placed' THEN 'Canceled' ELSE c.State END AS State,
                c.Rider,f.PickupAddress,f.DropoffAddress,c.ParcelNote,f.RouteMeters,f.Price,c.RefundKey
            FROM dbo.CourierServiceOrder c JOIN dbo.CourierOffer f ON f.OfferId=c.OfferId JOIN dbo.ShopOrder o ON o.Id=c.OrderId
            CROSS JOIN dbo.ShopInstance s WHERE o.ShopOrderKey=@orderKey AND s.Id=1 AND
              (o.GlobalPersonId=@actor OR s.OwnerGlobalPersonId=@actor OR (c.Rider=@actor AND EXISTS(
                  SELECT 1 FROM dbo.ShopStaff WHERE GlobalPersonId=@actor AND IsActive)))
            """,new{orderKey,actor},cancellationToken:ct));
    }

    internal async Task<CourierProof> AssignCourierAsync(Guid orderKey,Guid actor,Guid rider,CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var order = await LockPaidCourierAsync(db,tx,orderKey,ct);
        if (rider==Guid.Empty || rider==order.Buyer || !await IsCourierStaffAsync(db,tx,rider,order.Owner,ct))
            throw new ShopRegistrationException("请选择本店已授权、且不属于本单买家的执行人。",403);
        if(order.State!="Placed" || order.Disputed) throw CourierState();
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.CourierServiceOrder SET Rider=@rider WHERE OrderId=@Id",
            new{rider,order.Id},tx,cancellationToken:ct));
        var result = await WriteCourierEventAsync(db,tx,order.Id,"Assigned",actor,null,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<Guid> CourierCodeAsync(Guid orderKey,Guid buyer,CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var order=await LockPaidCourierAsync(db,tx,orderKey,ct);
        if(order.Buyer!=buyer) throw new ShopRegistrationException("找不到本人的跑腿订单。",404);
        if(order.State is not ("PickedUp" or "Returning") || (order.State=="PickedUp"&&order.Disputed)) throw CourierState();
        var code=Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CourierServiceOrder SET CodeDigest=@digest,CodeExpiresOnUtc=clock_timestamp()+interval '20 minutes' WHERE OrderId=@Id
            """,new{order.Id,digest=SHA256.HashData(code.ToByteArray())},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return code;
    }

    internal async Task<CourierProof> CancelCourierBeforePickupAsync(Guid orderKey,Guid buyer,CourierCancellation input,CancellationToken ct)
    {
        var reason=CourierText(input.Reason,500);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await LockPaidCourierAsync(db,tx,orderKey,ct);
        if(order.Buyer!=buyer) throw new ShopRegistrationException("找不到本人的跑腿订单。",404);
        if(order.State is not ("Placed" or "Assigned")) throw CourierState();
        var result=await WriteCourierEventAsync(db,tx,order.Id,"CanceledBeforePickup",buyer,reason,ct);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.HostedOrderDispute(Id,OrderId,Buyer,Reason)
            VALUES(gen_random_uuid(),@Id,@buyer,@reason) ON CONFLICT(OrderId) DO NOTHING
            """,new{order.Id,buyer,reason},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<CourierProof> AdvanceCourierAsync(Guid orderKey,Guid rider,CourierStep step,CancellationToken ct)
    {
        var evidence = CourierText(step.Evidence,500);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var order=await LockPaidCourierAsync(db,tx,orderKey,ct);
        if(order.Rider!=rider || !await IsCourierStaffAsync(db,tx,rider,order.Owner,ct))
            throw new ShopRegistrationException("仅本单已授权的执行人可记录交接。",403);
        var (required,state,usesCode)=step.Action switch
        {
            "pickup" => ("Assigned","PickedUp",false),
            "begin-return" => ("PickedUp","Returning",false),
            "deliver" => ("PickedUp","Delivered",true),
            "return" => ("Returning","Returned",true),
            _ => throw new ShopRegistrationException("不支持该交接操作。",400)
        };
        if(order.State!=required || (order.Disputed && (state is "PickedUp" or "Delivered"))) throw CourierState();
        if(usesCode && (step.Code is null || order.CodeDigest is null || !order.CodeValid
            || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(step.Code.Value.ToByteArray()),order.CodeDigest)))
            throw new ShopRegistrationException("请提供有效的一次性交接码。",409);
        var result=await WriteCourierEventAsync(db,tx,order.Id,state,rider,evidence,ct);
        if(state=="Delivered") await ShopSales.PostCourierAsync(db,tx,order.Id,orderKey,rider,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<CourierRefund> RequestCourierRefundAsync(Guid orderKey,Guid reviewer,Uri gateway,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        CourierRefund result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
            var order=await DisputeOrderAsync(db,tx,orderKey,null,ct);
            await RequireIndependentReviewerAsync(db,tx,order,reviewer,ct);
            var dispute=await RequiredDisputeAsync(db,tx,orderKey,null,ct);
            var existing=await db.QuerySingleOrDefaultAsync<CourierRefund>(new CommandDefinition("""
                SELECT c.RefundKey,d.ApprovedRefund AS Amount FROM dbo.CourierServiceOrder c
                JOIN dbo.HostedOrderDispute d ON d.OrderId=c.OrderId
                WHERE c.OrderId=@Id AND c.RefundKey IS NOT NULL
                """,new{order.Id},tx,cancellationToken:ct));
            if(existing is not null) result=existing;
            else
            {
                result=await db.QuerySingleOrDefaultAsync<CourierRefund>(new CommandDefinition("""
                    UPDATE dbo.CourierServiceOrder c SET RefundKey=gen_random_uuid(),NextRefundAttempt=clock_timestamp()
                    FROM dbo.ShopOrder o,dbo.HostedOrderDispute d
                    WHERE c.OrderId=@orderId AND o.Id=c.OrderId AND d.OrderId=c.OrderId AND d.Id=@disputeId
                        AND c.State IN ('Returned','CanceledBeforePickup') AND c.RefundKey IS NULL AND o.OrderStatus=2 AND o.PaymentStatus=2
                        AND o.RefundedAmount=0 AND d.ApprovedRefund=o.ConfirmedPaidAmount AND d.ApprovedRefund>0
                        AND EXISTS(SELECT 1 FROM dbo.CourierServiceEvent e WHERE e.OrderId=c.OrderId AND e.State=c.State)
                        AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p WHERE p.ShopOrderId=o.Id AND p.Status='Applied')
                    RETURNING c.RefundKey,d.ApprovedRefund AS Amount
                    """,new{orderId=order.Id,disputeId=dispute.Id},tx,cancellationToken:ct))
                    ?? throw new ShopRegistrationException("尚无取消或退件凭据及全额退款决定。",409);
                await ShopAuditWriter.WriteAsync(db,tx,"CourierRefund",result.RefundKey,"Request",reviewer,null,
                    new{orderKey,result.Amount,DisputeId=dispute.Id},ct);
            }
            await tx.CommitAsync(ct);
        }
        await ProcessCourierRefundsAsync(db,gateway,ct,orderKey);
        return result;
    }

    internal static async Task ProcessCourierRefundsAsync(NpgsqlConnection db,Uri gateway,CancellationToken ct,Guid? orderKey=null)
    {
        for(var i=0;i<(orderKey.HasValue?1:8);i++)
        {
            HostedRefundDispatch? refund;
            await using(var tx=await db.BeginTransactionAsync(ct))
            {
                ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
                refund=await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH next AS (
                        SELECT c.OrderId,p.PaymentKey,o.ConfirmedPaidAmount AS Amount
                        FROM dbo.CourierServiceOrder c JOIN dbo.ShopOrder o ON o.Id=c.OrderId
                        JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE c.State IN ('Returned','CanceledBeforePickup') AND c.RefundKey IS NOT NULL AND c.NextRefundAttempt<=clock_timestamp()
                            AND o.OrderStatus=2 AND o.RefundedAmount=0 AND (@orderKey::uuid IS NULL OR o.ShopOrderKey=@orderKey)
                        ORDER BY c.NextRefundAttempt,c.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED
                    )
                    UPDATE dbo.CourierServiceOrder c SET NextRefundAttempt=clock_timestamp()+interval '1 minute'
                    FROM next n WHERE c.OrderId=n.OrderId RETURNING c.RefundKey,n.PaymentKey,n.Amount
                    """,new{orderKey},tx,cancellationToken:ct));
                await tx.CommitAsync(ct);
            }
            if(refund is null) return;
            await SendHostedRefundAsync(db, gateway,refund,ct);
        }
    }

    internal sealed record CourierRefund(Guid RefundKey,decimal Amount);

    private static async Task<PaidCourierOrder> LockPaidCourierAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid orderKey,CancellationToken ct)
    {
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        var order=await DisputeOrderAsync(db,tx,orderKey,null,ct);
        return await db.QuerySingleOrDefaultAsync<PaidCourierOrder>(new CommandDefinition("""
            SELECT o.Id,o.GlobalPersonId AS Buyer,s.OwnerGlobalPersonId AS Owner,c.Rider,c.State,c.CodeDigest,
                coalesce(c.CodeExpiresOnUtc>clock_timestamp(),false) AS CodeValid,
                EXISTS(SELECT 1 FROM dbo.HostedOrderDispute d WHERE d.OrderId=o.Id) AS Disputed
            FROM dbo.CourierServiceOrder c JOIN dbo.ShopOrder o ON o.Id=c.OrderId CROSS JOIN dbo.ShopInstance s
            WHERE o.Id=@Id AND s.Id=1 AND o.OrderStatus=2 AND o.PaymentStatus=2
                AND o.ConfirmedPaidAmount=o.PayableAmount AND o.RefundedAmount=0 AND c.RefundKey IS NULL
            """,new{order.Id},tx,cancellationToken:ct)) ?? throw CourierState();
    }

    private static Task<bool> IsCourierStaffAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid person,Guid? owner,CancellationToken ct) =>
        person==owner ? Task.FromResult(true) : db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.ShopStaff WHERE GlobalPersonId=@person AND IsActive)
            """,new{person},tx,cancellationToken:ct));

    private static Task<CourierProof> WriteCourierEventAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,
        string state,Guid actor,string? evidence,CancellationToken ct) => db.QuerySingleAsync<CourierProof>(new CommandDefinition("""
            UPDATE dbo.CourierServiceOrder SET State=@state,CodeDigest=NULL,CodeExpiresOnUtc=NULL WHERE OrderId=@orderId;
            INSERT INTO dbo.CourierServiceEvent(Id,OrderId,State,Actor,Evidence)
            VALUES(gen_random_uuid(),@orderId,@state,@actor,@evidence) RETURNING Id,State,OccurredOnUtc
            """,new{orderId,state,actor,evidence},tx,cancellationToken:ct));

    private static string CourierText(string? value,int limit)
    {
        var text=value?.Trim();
        return !string.IsNullOrEmpty(text) && text.Length<=limit && !text.Any(char.IsControl) ? text
            : throw new ShopRegistrationException("请填写有效的路线、物品或交接说明。",400);
    }

    private static ShopRegistrationException CourierState() => new("跑腿订单尚未支付、状态已变化或存在未处理争议。",409);
    private sealed record PaidCourierOrder(long Id,Guid Buyer,Guid? Owner,Guid? Rider,string State,byte[]? CodeDigest,bool CodeValid,bool Disputed);
}
