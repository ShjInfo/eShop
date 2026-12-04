using System.Security.Cryptography;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    private static async Task InsertBoardingPhotoAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId,
        Guid orderKey, Guid actor, BoardingTransferInput input, byte[] photo, bool returning, DateTimeOffset now,
        WitnessStorageProtection protection, CancellationToken ct)
    {
        var phase = returning ? "return" : "intake";
        var digest = Convert.ToHexStringLower(SHA256.HashData(photo));
        var cipher = protection.Protect("boarding-transfer-photo", orderKey, input.Key, 0, photo);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionBoardingTransferPhoto(TransferKey,OrderId,Phase,PhotoKey,MediaType,ProtectedContent,Digest,AddedBy,AddedAt)
            VALUES(@Key,@orderId,@phase,@EvidenceKey,@PhotoMediaType,@cipher,@digest,@actor,@at)
            """, new { input.Key, orderId, phase, input.EvidenceKey, input.PhotoMediaType, cipher, digest, actor, at = now.UtcDateTime },
            tx, cancellationToken: ct));
    }

    internal async Task<OccasionFileDownload> ReadBoardingPhotoAsync(Guid key, Guid transfer, Guid actor,
        DateTimeOffset now, WitnessStorageProtection protection, CancellationToken ct, bool pickup = false, bool review = false, bool merchant = false)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var order = await ReadOccasionOrderCoreAsync(db, tx, key, ct);
        var first = await FirstBoardingDayAsync(db, tx, order, ct);
        if (pickup)
            _ = await RequireBoardingPickupAsync(db, tx, order.Id, transfer, actor, now, ct);
        else if (review)
        {
            await RequireOccasionReadAsync(db, tx, key, order.Buyer, actor, review, ct);
            if ((await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct)).ReturnConfirmedBy==actor)
                throw new ShopRegistrationException("归还签收人不能复核本单。",403);
        }
        else if (merchant)
            await RequiredDisputeAsync(db, tx, key, null, ct);
        else if (actor == first.CurrentWorker)
            await RequireCrewWorkerAsync(db, tx, actor, await CrewOwnerAsync(db, tx, ct), ct);
        else
            await RequireOccasionReadAsync(db, tx, key, order.Buyer, actor, review, ct);

        var file = await db.QuerySingleOrDefaultAsync<InspectionPhotoAsset>(new CommandDefinition("""
            SELECT p.MediaType,p.ProtectedContent
            FROM dbo.OccasionBoardingTransferPhoto p JOIN dbo.OccasionBoardingCustody c ON c.OrderId=p.OrderId
            WHERE p.OrderId=@Id AND p.TransferKey=@transfer
            AND ((p.Phase='return' AND c.ReturnKey=@transfer AND c.ReturnEvidenceKey=p.PhotoKey)
              OR (NOT @pickup AND p.Phase='intake' AND c.IntakeKey=@transfer AND c.IntakeEvidenceKey=p.PhotoKey))
            """, new { order.Id, transfer, pickup }, tx, cancellationToken: ct)) ?? throw OccasionMissing();
        var data = protection.Unprotect("boarding-transfer-photo", key, transfer, 0, file.ProtectedContent);
        await tx.CommitAsync(ct);
        return new(file.MediaType, file.MediaType == "image/jpeg" ? "boarding-transfer.jpg" : "boarding-transfer.png", data);
    }
}
