using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record BoardingPickupInput(Guid AuthorizationKey,Guid DelegatePersonId,DateTimeOffset AuthorizedUntil);
internal sealed record BoardingPickupView(Guid AuthorizationKey,Guid DelegatePersonId,DateTime AuthorizedUntil);
internal sealed record BoardingPickupReceipt(Guid TransferKey,Guid PetKey,string Condition,Guid EvidenceKey,DateTime? ConfirmedAt,
    DateTime AuthorizedUntil,bool HasPhoto)
{
    public int AvailableMilliseconds { get; init; }
}

public sealed partial class HostedShopCommerce
{
    internal async Task<BoardingPickupView> AuthorizeBoardingPickupAsync(Guid key,Guid buyer,BoardingPickupInput input,bool activeDelegate,
        DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,buyer,ct);
        var first=await FirstBoardingDayAsync(db,tx,order,ct);
        var custody=await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct);
        if(!activeDelegate || input.AuthorizationKey==Guid.Empty || input.DelegatePersonId==buyer || input.DelegatePersonId==first.CurrentWorker
            || input.DelegatePersonId==await CrewOwnerAsync(db,tx,ct) || input.AuthorizedUntil<=now
            || input.AuthorizedUntil.UtcDateTime>custody.AuthorizedUntil || custody.IntakeConfirmedAt is null || custody.ReturnKey is not null)
            throw OccasionConflict("请在接管确认后、发出归还前指定有期限的独立代接人。");
        if(await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionBoardingPickupAuthorization(AuthorizationKey,OrderId,DelegatePersonId,AuthorizedAt,AuthorizedUntil)
            VALUES(@AuthorizationKey,@Id,@DelegatePersonId,@at,@until) ON CONFLICT DO NOTHING
            """,new{order.Id,input.AuthorizationKey,input.DelegatePersonId,at=now.UtcDateTime,until=input.AuthorizedUntil.UtcDateTime},
            tx,cancellationToken:ct))!=1)
            throw OccasionConflict("请先撤销本单已有的代接授权，再确认新授权。");
        var view=new BoardingPickupView(input.AuthorizationKey,input.DelegatePersonId,input.AuthorizedUntil.UtcDateTime);
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"AuthorizeBoardingPickup",buyer,null,view,ct);
        await tx.CommitAsync(ct);
        return view;
    }

    internal async Task<Guid> RevokeBoardingPickupAsync(Guid key,Guid authorizationKey,Guid buyer,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,buyer,ct);
        if(order.Category!="S27") throw OccasionMissing();
        var custody=await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct);
        if(custody.ReturnConfirmedAt.HasValue) throw OccasionConflict("归还已经签收，不能撤销授权。");
        if(await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.OccasionBoardingPickupAuthorization SET RevokedAt=@at
            WHERE OrderId=@Id AND AuthorizationKey=@authorizationKey AND RevokedAt IS NULL
            """,new{order.Id,authorizationKey,at=now.UtcDateTime},tx,cancellationToken:ct))!=1) throw OccasionMissing();
        var withdrawn=custody.ReturnPickupAuthorizationKey==authorizationKey;
        if(withdrawn)
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.OccasionBoardingCustody SET ReturnKey=NULL,ReturnCondition=NULL,ReturnEvidenceKey=NULL,
                    ReturnOfferedAt=NULL,ReturnPickupAuthorizationKey=NULL WHERE OrderId=@Id
                """,new{order.Id},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"RevokeBoardingPickup",buyer,null,new{authorizationKey,
            withdrawnTransfer=withdrawn?custody.ReturnKey:null,withdrawnEvidence=withdrawn?custody.ReturnEvidenceKey:null},ct);
        await tx.CommitAsync(ct);
        return authorizationKey;
    }

    internal async Task<BoardingPickupReceipt> ReadOrConfirmBoardingPickupAsync(Guid key,Guid transferKey,Guid actor,
        DateTimeOffset now,bool confirm,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted,ct);
        if(confirm) await RequireCrewWritesAsync(db,tx,ct);
        var order=confirm?await LockOccasionOrderAsync(db,tx,key,null,ct):await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        if(order.Category!="S27") throw OccasionMissing();
        var receipt=await RequireBoardingPickupAsync(db,tx,order.Id,transferKey,actor,now,ct);
        if(confirm && receipt.ConfirmedAt is null)
        {
            var custody=await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct);
            await RecordBoardingReturnAsync(db,tx,key,order,custody,actor,now,ct);
            receipt=receipt with{ConfirmedAt=now.UtcDateTime};
        }
        await tx.CommitAsync(ct);
        return receipt with { AvailableMilliseconds = (int)Math.Clamp((receipt.AuthorizedUntil - now.UtcDateTime).TotalMilliseconds, 0, 60_000) };
    }

    private static async Task<BoardingPickupReceipt> RequireBoardingPickupAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        long orderId,Guid transferKey,Guid actor,DateTimeOffset now,CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<BoardingPickupReceipt>(new CommandDefinition("""
            SELECT c.ReturnKey AS TransferKey,c.PetKey,c.ReturnCondition AS Condition,c.ReturnEvidenceKey AS EvidenceKey,
                c.ReturnConfirmedAt AS ConfirmedAt,a.AuthorizedUntil,
                EXISTS (SELECT 1 FROM dbo.OccasionBoardingTransferPhoto p
                    WHERE p.OrderId=c.OrderId AND p.TransferKey=c.ReturnKey AND p.PhotoKey=c.ReturnEvidenceKey) AS HasPhoto
            FROM dbo.OccasionBoardingCustody c JOIN dbo.OccasionBoardingPickupAuthorization a
            ON a.OrderId=c.OrderId AND a.AuthorizationKey=c.ReturnPickupAuthorizationKey
            WHERE c.OrderId=@orderId AND c.ReturnKey=@transferKey AND a.DelegatePersonId=@actor AND a.RevokedAt IS NULL
            AND a.AuthorizedUntil>@at
            """,new{orderId,transferKey,actor,at=now.UtcDateTime},tx,cancellationToken:ct)) ?? throw OccasionMissing();

    private static Task<BoardingPickupView?> ActiveBoardingPickupAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        long orderId,Guid authorizationKey,DateTimeOffset now,CancellationToken ct)=>
        db.QuerySingleOrDefaultAsync<BoardingPickupView>(new CommandDefinition("""
            SELECT AuthorizationKey,DelegatePersonId,AuthorizedUntil FROM dbo.OccasionBoardingPickupAuthorization
            WHERE OrderId=@orderId AND AuthorizationKey=@authorizationKey AND RevokedAt IS NULL AND AuthorizedUntil>@at
            """,new{orderId,authorizationKey,at=now.UtcDateTime},tx,cancellationToken:ct));

    private static async Task RecordBoardingReturnAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,
        OccasionOrderCore order,BoardingCustodyView custody,Guid actor,DateTimeOffset now,CancellationToken ct)
    {
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.OccasionBoardingCustody SET ReturnConfirmedAt=@at,ReturnConfirmedBy=@actor WHERE OrderId=@Id
            """,new{order.Id,actor,at=now.UtcDateTime},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ConfirmBoardingReturn",actor,null,
            new{transferKey=custody.ReturnKey,custody.PetKey,custody.ReturnPickupAuthorizationKey},ct);
        if(!await EventDisputedAsync(db,tx,order.Id,ct))
        {
            var lines=await ReadOccasionOrderLinesAsync(db,tx,order.Id,ct);
            foreach(var line in lines.Where(line=>line.AcceptedAt.HasValue && line.EndsAt<=custody.ReturnOfferedAt))
                await PostSampleLineAsync(db,tx,order,key,line,actor,ct);
        }
    }

    private static async Task<HashSet<long>> ReadPostedBoardingItemsAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,CancellationToken ct)=>
        (await db.QueryAsync<long>(new CommandDefinition("""
            SELECT d.ShopOrderItemId FROM dbo.SalesDeliveryItem d JOIN dbo.SalesDelivery h ON h.Id=d.SalesDeliveryId
            WHERE h.ShopOrderId=@id AND h.Status=1
            """,new{id},tx,cancellationToken:ct))).ToHashSet();
}
