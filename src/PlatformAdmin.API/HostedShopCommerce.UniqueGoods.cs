using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record UniqueGoodInput(string CategoryCode, string UnitNumber, string Model, string ConditionNote, byte[] Photo);
internal sealed record UniqueGoodPhoto(byte[] Photo, string PhotoType);

public sealed partial class HostedShopCommerce
{
    internal async Task<StorePhysicalGood> SaveUniqueGoodAsync(int productId, Guid actor, UniqueGoodInput input, CancellationToken ct)
    {
        var number = input.UnitNumber?.Trim().ToUpperInvariant();
        var model = input.Model?.Trim();
        var condition = input.ConditionNote?.Trim();
        if (input.CategoryCode is not ("G02" or "G03") || number is not { Length: >= 4 and <= 80 }
            || number.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')
            || model is not { Length: > 0 and <= 150 } || condition is not { Length: > 0 and <= 1500 }
            || input.Photo is not { Length: >= 8 and <= 1_048_576 })
            throw new ShopRegistrationException("请填写单件编号、型号、成色和缺陷，并提供一张有效照片。", 400);
        var photoType = input.Photo.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "image/png"
            : input.Photo.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ? "image/jpeg" : null;
        if (photoType is null) throw new ShopRegistrationException("成色照片须为 JPEG 或 PNG。", 400);

        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        if (await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT Id FROM dbo.Product WHERE Id=@productId AND NOT Deleted AND TrackInventory FOR UPDATE
            """, new { productId }, tx, cancellationToken: ct)) is null)
            throw new ShopRegistrationException("请选择本店独立管理库存的商品。", 409);
        var existing = await db.QuerySingleOrDefaultAsync<UniqueGoodIdentity>(new CommandDefinition("""
            SELECT CategoryCode,UnitNumber FROM dbo.UniquePhysicalGood WHERE ProductId=@productId
            """, new { productId }, tx, cancellationToken: ct));
        if (existing is null)
        {
            if (!await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT coalesce(sum(b.QuantityOnHand),0)=1 AND coalesce(sum(b.QuantityAvailable),0)=1
                    AND NOT EXISTS(SELECT 1 FROM dbo.ShopOrderItem i WHERE i.ProductId=@productId)
                    AND NOT EXISTS(SELECT 1 FROM dbo.ShopBundleLine l WHERE l.ProductId=@productId)
                    AND NOT EXISTS(SELECT 1 FROM dbo.LocalProductTerms t WHERE t.ProductId=@productId)
                    AND NOT EXISTS(SELECT 1 FROM dbo.PosPaymentAttempt a WHERE a.State IN ('Pending','Confirmed')
                        AND jsonb_exists(a.Checkout->'Prices',CAST(@productId AS text)))
                FROM dbo.InventoryBalance b WHERE b.ProductId=@productId
                """, new { productId }, tx, cancellationToken: ct)))
                throw new ShopRegistrationException("首次登记须有且仅有一件可售库存，且没有历史订单。", 409);
            if (await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.UniquePhysicalGood(ProductId,CategoryCode,UnitNumber)
                VALUES(@productId,@CategoryCode,@number) ON CONFLICT(UnitNumber) DO NOTHING
                """, new { productId, input.CategoryCode, number }, tx, cancellationToken: ct)) == 0)
                throw new ShopRegistrationException("此单件编号已登记。", 409);
        }
        else if (existing.UnitNumber != number || existing.CategoryCode != input.CategoryCode)
            throw new ShopRegistrationException("已登记商品的实物编号及类目不得变更。", 409);

        var version = await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO dbo.UniquePhysicalGoodVersion(ProductId,Model,ConditionNote,Photo,PhotoType,CreatedBy)
            VALUES(@productId,@model,@condition,@Photo,@photoType,@actor) RETURNING Id
            """, new { productId, model, condition, input.Photo, photoType, actor }, tx, cancellationToken: ct));
        await db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM dbo.UniquePhysicalGoodVersion v WHERE v.ProductId=@productId AND v.Id<>@version
                AND NOT EXISTS(SELECT 1 FROM dbo.ShopOrderItem i WHERE i.PhysicalGoodVersionId=v.Id)
            """, new { productId, version }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return new(version, input.CategoryCode, number[^4..], model, condition);
    }

    internal async Task<UniqueGoodPhoto?> ReadUniqueGoodPhotoAsync(string subject, long versionId, bool merchant, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<UniqueGoodPhoto>(new CommandDefinition("""
            SELECT v.Photo,v.PhotoType FROM dbo.UniquePhysicalGoodVersion v JOIN dbo.Product p ON p.Id=v.ProductId
            WHERE v.Id=@versionId AND (@merchant
                OR (p.Published AND NOT p.Deleted AND v.Id=(SELECT max(x.Id) FROM dbo.UniquePhysicalGoodVersion x WHERE x.ProductId=p.Id))
                OR EXISTS(SELECT 1 FROM dbo.ShopOrderItem i JOIN dbo.HostedCheckoutRequest h ON h.ShopOrderId=i.ShopOrderId
                    WHERE i.PhysicalGoodVersionId=v.Id AND h.Subject=@subject))
            """, new { subject, versionId, merchant }, cancellationToken: ct));
    }

    internal async Task<UniqueGoodPhoto?> ReadDisputeUniqueGoodPhotoAsync(Guid orderKey, Guid reviewer, long versionId, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var order = await DisputeOrderAsync(db, tx, orderKey, null, ct);
        await RequireIndependentReviewerAsync(db, tx, order, reviewer, ct);
        await RequiredDisputeAsync(db, tx, orderKey, null, ct);
        var photo = await db.QuerySingleOrDefaultAsync<UniqueGoodPhoto>(new CommandDefinition("""
            SELECT v.Photo,v.PhotoType FROM dbo.UniquePhysicalGoodVersion v
            JOIN dbo.ShopOrderItem i ON i.PhysicalGoodVersionId=v.Id
            WHERE i.ShopOrderId=@Id AND v.Id=@versionId
            """, new { order.Id, versionId }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return photo;
    }

    private static async Task ApplyUniqueGoodsAsync(NpgsqlConnection db, NpgsqlTransaction tx, List<StoreCartLine> items, CancellationToken ct)
    {
        if (items.Count == 0) return;
        var offers = (await db.QueryAsync<UniqueGoodCartOffer>(new CommandDefinition("""
            SELECT p.Id::int AS ProductId,v.Id AS VersionId,g.CategoryCode,right(g.UnitNumber,4) AS UnitNumberSuffix,
                v.Model,v.ConditionNote,
                (p.TrackInventory AND coalesce((SELECT sum(b.QuantityOnHand) FROM dbo.InventoryBalance b WHERE b.ProductId=p.Id),0)=1
                 AND NOT EXISTS(SELECT 1 FROM dbo.ShopOrderItem i JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId
                     JOIN dbo.UniquePhysicalGoodVersion old ON old.Id=i.PhysicalGoodVersionId
                     WHERE old.ProductId=g.ProductId AND o.ConfirmedPaidAmount>o.RefundedAmount)) AS Sellable
            FROM dbo.UniquePhysicalGood g JOIN dbo.Product p ON p.Id=g.ProductId
            JOIN LATERAL (SELECT Id,Model,ConditionNote FROM dbo.UniquePhysicalGoodVersion
                WHERE ProductId=g.ProductId ORDER BY Id DESC LIMIT 1) v ON true
            WHERE g.ProductId=ANY(@ids)
            """, new { ids = items.Select(i => (long)i.ProductId).ToArray() }, tx, cancellationToken: ct))).ToDictionary(i => i.ProductId);
        var totals = items.GroupBy(i => i.ProductId).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
        for (var index = 0; index < items.Count; index++)
        {
            var line = items[index];
            if (!offers.TryGetValue(line.ProductId, out var offer)) continue;
            items[index] = line with
            {
                PhysicalGood = new(offer.VersionId, offer.CategoryCode, offer.UnitNumberSuffix, offer.Model, offer.ConditionNote),
                PricingProblem = !offer.Sellable || totals[line.ProductId] != 1 ? "此单件商品当前不可售，或购买数量超过一件。" : line.PricingProblem
            };
        }
    }

    private sealed record UniqueGoodIdentity(string CategoryCode, string UnitNumber);
    private sealed record UniqueGoodCartOffer(int ProductId, long VersionId, string CategoryCode, string UnitNumberSuffix,
        string Model, string ConditionNote, bool Sellable);
}
