using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public enum ShopWriteMode { Normal = 0, Opening = 1, ReadOnly = 2 }

public sealed record ShopWriteState(ShopWriteMode WriteMode, bool InventoryEnabled);

public sealed class ShopWritePausedException()
    : ShopOperationException("店铺处于维护模式，暂不能写入。", 423, "shop_write_paused");

public static class ShopOperationGate
{
    public static async Task<ShopWriteMode> GetModeAsync(NpgsqlConnection db, CancellationToken ct) =>
        (await ReadAsync(db, null, "", ct)).WriteMode;

    public static async Task<ShopWriteState> EnsureWritableAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        CancellationToken ct)
    {
        RequireTransaction(db, tx);
        var state = await ReadAsync(db, tx, "FOR SHARE", ct);
        if (state.WriteMode != ShopWriteMode.Normal)
            throw new ShopWritePausedException();
        return state;
    }

    public static async Task<ShopWriteState> LockOpeningAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        CancellationToken ct)
    {
        RequireTransaction(db, tx);
        var state = await ReadAsync(db, tx, "FOR UPDATE", ct);
        if (state.WriteMode != ShopWriteMode.Opening)
            throw new ShopOperationException("请先将店铺切换到期初模式。", 409, "opening_mode_required");
        return state;
    }

    internal static async Task EnsureInventoryReadableAsync(NpgsqlConnection db, CancellationToken ct) =>
        EnsureInventoryEnabled(await ReadAsync(db, null, "", ct));

    internal static void EnsureInventoryEnabled(ShopWriteState state)
    {
        if (!state.InventoryEnabled)
            throw new ShopOperationException("请先完成开店设置并启用库存。", 409, "inventory_not_enabled");
    }

    private static async Task<ShopWriteState> ReadAsync(NpgsqlConnection db, NpgsqlTransaction? tx, string rowLock,
        CancellationToken ct)
    {
        // The lock clause is chosen only by the gate, never by the request.
        var row = await db.QuerySingleOrDefaultAsync<ShopRow>(new CommandDefinition(
            "SELECT WriteMode, InventoryEnabled, IsActive FROM dbo.ShopInstance WHERE Id=1 " + rowLock,
            transaction: tx, cancellationToken: ct));
        if (row is null)
            throw new ShopOperationException("无法确认店铺状态。", 503, "platform_unavailable");
        if (!row.IsActive)
            throw new ShopOperationException("店铺已停用。", 423, "shop_disabled");
        return new ShopWriteState((ShopWriteMode)row.WriteMode, row.InventoryEnabled);
    }

    private static void RequireTransaction(NpgsqlConnection db, NpgsqlTransaction tx)
    {
        ArgumentNullException.ThrowIfNull(tx);
        if (tx.Connection != db)
            throw new InvalidOperationException("Shop write gating requires the active business transaction.");
    }

    private sealed record ShopRow(short WriteMode, bool InventoryEnabled, bool IsActive);
}
