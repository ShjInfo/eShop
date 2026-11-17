using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopPickup
{
    internal static byte[] EntryHash(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));
    internal static string Token() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    internal static bool TryReadCode(string? value, string kind, out int shopId, out string token)
    {
        shopId = 0;
        token = "";
        var parts = value?.Trim().Split(':');
        if (parts is not [var prefix, var shop, var code] || prefix != kind ||
            !int.TryParse(shop, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out shopId) ||
            shopId <= 0 || code.Length != 32 || !code.All(char.IsAsciiHexDigit))
            return false;
        token = code.ToLowerInvariant();
        return true;
    }

    internal static async Task<PosPickupResult> RedeemAsync(NpgsqlConnection db, Guid actor, PosPickupInput request,bool shopOpen,CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        var shop = await db.QuerySingleOrDefaultAsync<PickupShop>(Command("""
            SELECT s.GlobalShopId, w.Id AS WarehouseId
            FROM dbo.ShopInstance s JOIN dbo.PosTerminal t ON t.Id=@TerminalId AND t.Mode='platform'
            JOIN dbo.Warehouse w ON w.Id=t.WarehouseId AND w.IsActive WHERE s.Id=1
            """, request)) ?? throw new ShopOperationException("请选择本店有效终端。",400,"pickup_terminal_required");
        if(!shopOpen)throw await RejectAsync("ShopClosed",409);
        var valid = TryReadCode(request.Code, "PICKUP", out var shopId, out var token);
        if (!valid || shopId != shop.GlobalShopId)
            throw await RejectAsync(valid ? "WrongShop" : "InvalidCode", valid ? 403 : 400);

        var order = await db.QuerySingleOrDefaultAsync<PickupOrder>(Command("""
            SELECT o.Id,o.ShopOrderKey,o.OrderNumber,o.OrderStatus::int,o.PaymentStatus::int,
                   p.CompletedAt,p.RefundKey,(p.ExpiresAt>clock_timestamp()) AS IsCurrent
            FROM dbo.StorePickup p JOIN dbo.ShopOrder o ON o.Id=p.OrderId
            WHERE p.Token=@token FOR UPDATE OF o
            """, new { token }));
        if (order is null)
            throw await RejectAsync("UnknownCode",404);
        if (order.OrderStatus != 2 || order.PaymentStatus != 2 || order.CompletedAt is not null ||
            order.RefundKey is not null || order.IsCurrent != true)
            throw await RejectAsync("Unavailable",409,order.ShopOrderKey);

        await ShopSales.PostPickupAsync(db,tx,order.Id,order.ShopOrderKey,shop.WarehouseId,actor,ct);
        await db.ExecuteAsync(Command("""
            UPDATE dbo.StorePickup SET CompletedAt=clock_timestamp(),CompletedBy=@actor,TerminalId=@TerminalId
            WHERE OrderId=@Id;
            UPDATE dbo.ShopOrder SET OrderStatus=6,CompletedOnUtc=clock_timestamp(),UpdatedOnUtc=clock_timestamp(),
                RowVersion=RowVersion+1 WHERE Id=@Id
            """, new { order.Id, actor, request.TerminalId }));
        await ShopPos.IssueElectronicReceiptAsync(db,tx,order.Id,ct);
        var receipt = await db.ExecuteScalarAsync<string>(Command("""
            SELECT Token FROM dbo.PosElectronicReceipt WHERE OrderId=@Id
            """,order));
        await ShopAuditWriter.WriteAsync(db,tx,"StorePickup",order.ShopOrderKey,"Redeem",actor,null,
            new { request.TerminalId, order.OrderNumber },ct);
        await tx.CommitAsync(ct);
        return new(order.OrderNumber,receipt!);

        CommandDefinition Command(string sql,object? args) => new(sql,args,tx,cancellationToken:ct);
        async Task<ShopOperationException> RejectAsync(string reason,int status,Guid? key=null)
        {
            await ShopAuditWriter.WriteAsync(db,tx,"StorePickup",key??Guid.NewGuid(),"Reject",actor,null,
                new { reason, request.TerminalId, shop.GlobalShopId },ct);
            await tx.CommitAsync(ct);
            return new ShopOperationException("提货码无效、已使用、已过期或不属于本店。",status,"pickup_rejected");
        }
    }

    private sealed record PickupShop(int GlobalShopId,long WarehouseId);
    private sealed record PickupOrder(long Id,Guid ShopOrderKey,string OrderNumber,int OrderStatus,int PaymentStatus,
        DateTime? CompletedAt,Guid? RefundKey,bool? IsCurrent);
}
