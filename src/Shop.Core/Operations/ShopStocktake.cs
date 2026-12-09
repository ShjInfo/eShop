using System.Globalization;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopStocktake
{
    private const decimal Limit = 100_000_000_000_000m;

    internal static async Task<ShopStocktakeDocument> CreateAsync(NpgsqlConnection db, Guid actor,
        ShopStocktakeCreateRequest input, CancellationToken ct)
    {
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        if (input.StocktakeKey == Guid.Empty || input.WarehouseId <= 0 ||
            input.Lines is not { Length: > 0 and <= 200 } ||
            input.Lines.Any(line => line is null || !Valid(line.CountedQuantity) ||
                line.GainUnitCost is { } cost && !Valid(cost)))
            throw ShopProcurement.Invalid("盘点单需要有效仓库和 1 至 200 行明细，数量和成本最多 4 位小数。");
        var ids = ProductIds(input.Lines.Select(line => line.ProductId));
        var operation = ShopProcurement.Request<ShopStocktakeDocument>.Create("StocktakeCreate", input.StocktakeKey.ToString("D"),
            new { input.WarehouseId, Lines = input.Lines.Select(line => new { line.ProductId,
                CountedQuantity = DecimalKey(line.CountedQuantity), GainUnitCost = line.GainUnitCost is { } cost ? DecimalKey(cost) : null }) });
        if (await operation.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        await LockWarehousesAsync(db, tx, [input.WarehouseId], ct);
        await LockProductsAsync(db, tx, ids, ct);
        var id = await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
            INSERT INTO dbo.Stocktake(StocktakeKey,WarehouseId,CreatedBy) VALUES(@StocktakeKey,@WarehouseId,@actor)
            ON CONFLICT(StocktakeKey) DO NOTHING RETURNING Id
            """, new { input.StocktakeKey, input.WarehouseId, actor }, tx, ct)) ?? throw ShopProcurement.Duplicate();
        foreach (var line in input.Lines)
        {
            var snapshot = await SnapshotAsync(db, tx, line.ProductId, input.WarehouseId, ct);
            await db.ExecuteAsync(Cmd("""
                INSERT INTO dbo.StocktakeLine(StocktakeId,ProductId,ExpectedQuantity,CountedQuantity,GainUnitCost,SnapshotLedgerId)
                VALUES(@id,@ProductId,@Quantity,@CountedQuantity,@GainUnitCost,@LedgerId)
                """, new { id, line.ProductId, snapshot.Quantity, line.CountedQuantity, line.GainUnitCost, snapshot.LedgerId }, tx, ct));
        }
        var result = await ReadStocktakeAsync(db, tx, id, ct);
        await FinishAsync(db, tx, "Stocktake", input.StocktakeKey, "Create", actor, null,
            new { id, result.WarehouseId, result.Status, result.Lines }, operation, result, ct);
        return result;
    }

    internal static async Task<ShopStocktakeDocument> PostAsync(NpgsqlConnection db, long id, Guid actor, string key,
        CancellationToken ct)
    {
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        var operation = ShopProcurement.Request<ShopStocktakeDocument>.Create("StocktakePost", key, new { id });
        if (await operation.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        var header = await ReadStocktakeHeaderAsync(db, tx, id, ct, locked: true);
        EnsureDraft(header.Status);
        var lines = await db.QueryAsync<StocktakeLine>(Cmd("""
            SELECT Id,LineKey,ProductId,ExpectedQuantity,CountedQuantity,Difference,GainUnitCost,SnapshotLedgerId
            FROM dbo.StocktakeLine WHERE StocktakeId=@id ORDER BY ProductId FOR UPDATE
            """, new { id }, tx, ct));
        await LockWarehousesAsync(db, tx, [header.WarehouseId], ct);
        await LockProductsAsync(db, tx, lines.Select(line => line.ProductId).ToArray(), ct);
        foreach (var line in lines)
        {
            var current = await SnapshotAsync(db, tx, line.ProductId, header.WarehouseId, ct);
            if (current.Quantity != line.ExpectedQuantity || current.LedgerId != line.SnapshotLedgerId)
                throw new ShopOperationException("盘点期间库存已变动，请重新盘点。", 409, "stocktake_stale");
            if (line.Difference == 0)
                continue;
            var cost = line.Difference > 0 ? line.GainUnitCost ?? current.AverageCost : (decimal?)null;
            var posting = await PostLedgerAsync(db, tx, line.ProductId, header.WarehouseId, line.Difference, cost,
                "Stocktake", header.StocktakeKey, line.LineKey, actor, null, ct);
            await db.ExecuteAsync(Cmd("UPDATE dbo.StocktakeLine SET LedgerId=@LedgerId WHERE Id=@Id",
                new { line.Id, posting.LedgerId }, tx, ct));
        }
        await db.ExecuteAsync(Cmd("UPDATE dbo.Stocktake SET Status=1,PostedOnUtc=CURRENT_TIMESTAMP WHERE Id=@id",
            new { id }, tx, ct));
        var result = await ReadStocktakeAsync(db, tx, id, ct);
        await ShopPostingRules.StockAsync(db, tx, actor, "Stocktake", header.StocktakeKey, result.PostedOnUtc!.Value, ct);
        await FinishAsync(db, tx, "Stocktake", header.StocktakeKey, "Post", actor, new { header.Status },
            new { id, result.WarehouseId, result.Status, result.Lines }, operation, result, ct);
        return result;
    }

    internal static async Task<ShopStockTransferDocument> CreateTransferAsync(NpgsqlConnection db, Guid actor,
        ShopStockTransferCreateRequest input, CancellationToken ct)
    {
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        if (input.StockTransferKey == Guid.Empty || input.FromWarehouseId <= 0 || input.ToWarehouseId <= 0 ||
            input.FromWarehouseId == input.ToWarehouseId || input.Lines is not { Length: > 0 and <= 200 } ||
            input.Lines.Any(line => line is null || line.Quantity <= 0 || !Valid(line.Quantity)))
            throw ShopProcurement.Invalid("调拨单需要不同的源仓和目标仓，以及 1 至 200 行正数数量明细。");
        var ids = ProductIds(input.Lines.Select(line => line.ProductId));
        var operation = ShopProcurement.Request<ShopStockTransferDocument>.Create("StockTransferCreate", input.StockTransferKey.ToString("D"),
            new { input.FromWarehouseId, input.ToWarehouseId,
                Lines = input.Lines.Select(line => new { line.ProductId, Quantity = DecimalKey(line.Quantity) }) });
        if (await operation.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        await LockWarehousesAsync(db, tx, [input.FromWarehouseId, input.ToWarehouseId], ct);
        await LockProductsAsync(db, tx, ids, ct);
        var id = await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
            INSERT INTO dbo.StockTransfer(StockTransferKey,FromWarehouseId,ToWarehouseId,CreatedBy)
            VALUES(@StockTransferKey,@FromWarehouseId,@ToWarehouseId,@actor)
            ON CONFLICT(StockTransferKey) DO NOTHING RETURNING Id
            """, new { input.StockTransferKey, input.FromWarehouseId, input.ToWarehouseId, actor }, tx, ct))
            ?? throw ShopProcurement.Duplicate();
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.StockTransferLine(StockTransferId,ProductId,Quantity) VALUES(@id,@ProductId,@Quantity)
            """, input.Lines.Select(line => new { id, line.ProductId, line.Quantity }), tx, ct));
        var result = await ReadTransferAsync(db, tx, id, ct);
        await FinishAsync(db, tx, "StockTransfer", input.StockTransferKey, "Create", actor, null,
            new { id, result.FromWarehouseId, result.ToWarehouseId, result.Status, result.Lines }, operation, result, ct);
        return result;
    }

    internal static async Task<ShopStockTransferDocument> PostTransferAsync(NpgsqlConnection db, long id, Guid actor,
        string key, CancellationToken ct)
    {
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        var operation = ShopProcurement.Request<ShopStockTransferDocument>.Create("StockTransferPost", key, new { id });
        if (await operation.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        var header = await ReadTransferHeaderAsync(db, tx, id, ct, locked: true);
        EnsureDraft(header.Status);
        var lines = await db.QueryAsync<ShopStockTransferLine>(Cmd("""
            SELECT LineKey,ProductId,Quantity,UnitCost,Amount,OutLedgerId,InLedgerId
            FROM dbo.StockTransferLine WHERE StockTransferId=@id ORDER BY ProductId FOR UPDATE
            """, new { id }, tx, ct));
        await LockWarehousesAsync(db, tx, [header.FromWarehouseId, header.ToWarehouseId], ct);
        await LockProductsAsync(db, tx, lines.Select(line => line.ProductId).ToArray(), ct);
        foreach (var line in lines)
        {
            var outgoing = await PostLedgerAsync(db, tx, line.ProductId, header.FromWarehouseId, -line.Quantity,
                null, "TransferOut", header.StockTransferKey, line.LineKey, actor, null, ct);
            var amount = -outgoing.Amount;
            var incoming = await PostLedgerAsync(db, tx, line.ProductId, header.ToWarehouseId, line.Quantity,
                outgoing.UnitCost, "TransferIn", header.StockTransferKey, line.LineKey, actor, amount, ct);
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.StockTransferLine SET UnitCost=@UnitCost,Amount=@amount,OutLedgerId=@outId,InLedgerId=@inId
                WHERE StockTransferId=@id AND LineKey=@LineKey
                """, new { id, line.LineKey, outgoing.UnitCost, amount, outId = outgoing.LedgerId, inId = incoming.LedgerId }, tx, ct));
        }

        await db.ExecuteAsync(Cmd("UPDATE dbo.StockTransfer SET Status=1,PostedOnUtc=CURRENT_TIMESTAMP WHERE Id=@id",
            new { id }, tx, ct));
        var result = await ReadTransferAsync(db, tx, id, ct);
        await ShopPostingRules.StockAsync(db, tx, actor, "StockTransfer", header.StockTransferKey, result.PostedOnUtc!.Value, ct);
        await FinishAsync(db, tx, "StockTransfer", header.StockTransferKey, "Post", actor, new { header.Status },
            new { id, result.FromWarehouseId, result.ToWarehouseId, result.Status, result.Lines }, operation, result, ct);
        return result;
    }

    internal static async Task<ShopStocktakeDocument> ReadStocktakeAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long id, CancellationToken ct)
    {
        var header = await ReadStocktakeHeaderAsync(db, tx, id, ct);
        var lines = await db.QueryAsync<ShopStocktakeLine>(Cmd("""
            SELECT LineKey,ProductId,ExpectedQuantity,CountedQuantity,Difference,GainUnitCost,LedgerId
            FROM dbo.StocktakeLine WHERE StocktakeId=@id ORDER BY Id
            """, new { id }, tx, ct));
        return new(id, header.StocktakeKey, header.WarehouseId, header.Status, header.CreatedBy,
            header.CreatedOnUtc, header.PostedOnUtc, lines.ToArray());
    }

    internal static async Task<ShopStockTransferDocument> ReadTransferAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long id, CancellationToken ct)
    {
        var header = await ReadTransferHeaderAsync(db, tx, id, ct);
        var lines = await db.QueryAsync<ShopStockTransferLine>(Cmd("""
            SELECT LineKey,ProductId,Quantity,UnitCost,Amount,OutLedgerId,InLedgerId
            FROM dbo.StockTransferLine WHERE StockTransferId=@id ORDER BY Id
            """, new { id }, tx, ct));
        return new(id, header.StockTransferKey, header.FromWarehouseId, header.ToWarehouseId, header.Status,
            header.CreatedBy, header.CreatedOnUtc, header.PostedOnUtc, lines.ToArray());
    }

    private static async Task<StocktakeHeader> ReadStocktakeHeaderAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long id, CancellationToken ct, bool locked = false) =>
        await db.QuerySingleOrDefaultAsync<StocktakeHeader>(Cmd("""
            SELECT StocktakeKey,WarehouseId,Status::int Status,CreatedBy,CreatedOnUtc,PostedOnUtc
            FROM dbo.Stocktake WHERE Id=@id
            """ + (locked ? " FOR UPDATE" : ""), new { id }, tx, ct)) ?? throw Missing("盘点单不存在。");

    private static async Task<TransferHeader> ReadTransferHeaderAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long id, CancellationToken ct, bool locked = false) =>
        await db.QuerySingleOrDefaultAsync<TransferHeader>(Cmd("""
            SELECT StockTransferKey,FromWarehouseId,ToWarehouseId,Status::int Status,CreatedBy,CreatedOnUtc,PostedOnUtc
            FROM dbo.StockTransfer WHERE Id=@id
            """ + (locked ? " FOR UPDATE" : ""), new { id }, tx, ct)) ?? throw Missing("调拨单不存在。");

    private static Task<Snapshot> SnapshotAsync(NpgsqlConnection db, NpgsqlTransaction tx, long productId,
        long warehouseId, CancellationToken ct) => db.QuerySingleAsync<Snapshot>(Cmd("""
            SELECT COALESCE(b.QuantityOnHand,0) Quantity,COALESCE(b.AverageCost,0) AverageCost,
                COALESCE((SELECT max(Id) FROM dbo.InventoryLedger WHERE ProductId=@productId AND WarehouseId=@warehouseId),0) LedgerId
            FROM (SELECT 1) anchor LEFT JOIN dbo.InventoryBalance b ON b.ProductId=@productId AND b.WarehouseId=@warehouseId
            """, new { productId, warehouseId }, tx, ct));

    private static Task<Posting> PostLedgerAsync(NpgsqlConnection db, NpgsqlTransaction tx, long productId, long warehouseId,
        decimal quantity, decimal? unitCost, string sourceType, Guid sourceId, Guid lineKey, Guid actor,
        decimal? carriedAmount, CancellationToken ct) => db.QuerySingleAsync<Posting>(Cmd("""
            SELECT ledger_id LedgerId,cost_used UnitCost,amount FROM dbo.inventory_post(
                @productId,@warehouseId,@quantity,@unitCost,@sourceType,@sourceId,@lineKey,@ledgerKey,@actor,NULL,@carriedAmount)
            """, new { productId, warehouseId, quantity, unitCost, sourceType, sourceId, lineKey,
                ledgerKey = $"{sourceType}:{sourceId:D}:{lineKey:D}", actor, carriedAmount }, tx, ct));

    private static async Task LockWarehousesAsync(NpgsqlConnection db, NpgsqlTransaction tx, long[] ids, CancellationToken ct)
    {
        var rows = (await db.QueryAsync<bool>(Cmd(
            "SELECT IsActive FROM dbo.Warehouse WHERE Id=ANY(@ids) ORDER BY Id FOR SHARE", new { ids }, tx, ct))).ToArray();
        if (rows.Length != ids.Length)
            throw Missing("仓库不存在。");
        if (rows.Any(active => !active))
            throw new ShopOperationException("仓库已停用。", 409, "warehouse_inactive");
    }

    private static async Task LockProductsAsync(NpgsqlConnection db, NpgsqlTransaction tx, long[] ids, CancellationToken ct)
    {
        var rows = (await db.QueryAsync<bool>(Cmd("""
            SELECT TrackInventory FROM dbo.Product WHERE Id=ANY(@ids) AND NOT Deleted ORDER BY Id FOR UPDATE
            """, new { ids }, tx, ct))).ToArray();
        if (rows.Length != ids.Length)
            throw Missing("商品不存在。");
        if (rows.Any(tracked => !tracked))
            throw new ShopOperationException("商品未启用库存跟踪。", 409, "invalid_state");
    }

    private static async Task FinishAsync<T>(NpgsqlConnection db, NpgsqlTransaction tx, string entity, Guid entityId,
        string action, Guid actor, object? before, object after, ShopProcurement.Request<T> request, T result, CancellationToken ct)
        where T : class
    {
        await ShopAuditWriter.WriteAsync(db, tx, entity, entityId, action, actor, before, after, ct);
        await request.SaveAsync(db, tx, result, ct);
        await tx.CommitAsync(ct);
    }

    private static long[] ProductIds(IEnumerable<long> products)
    {
        var ids = products.ToArray();
        if (ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw ShopProcurement.Invalid("商品编号无效或重复。");
        return ids;
    }

    private static void EnsureDraft(int status)
    {
        if (status != 0)
            throw new ShopOperationException("只有草稿单可以过账。", 409, "invalid_status");
    }

    private static bool Valid(decimal value) => value >= 0 && value < Limit && Math.Round(value, 4) == value;
    private static string DecimalKey(decimal value) => value.ToString("G29", CultureInfo.InvariantCulture);
    private static ShopOperationException Missing(string message) => new(message, 404, "not_found");
    private static CommandDefinition Cmd(string sql, object args, NpgsqlTransaction tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);

    private sealed record Snapshot(decimal Quantity, decimal AverageCost, long LedgerId);
    private sealed record Posting(long LedgerId, decimal UnitCost, decimal Amount);
    private sealed record StocktakeHeader(Guid StocktakeKey, long WarehouseId, int Status, Guid CreatedBy,
        DateTime CreatedOnUtc, DateTime? PostedOnUtc);
    private sealed record TransferHeader(Guid StockTransferKey, long FromWarehouseId, long ToWarehouseId,
        int Status, Guid CreatedBy, DateTime CreatedOnUtc, DateTime? PostedOnUtc);
    private sealed record StocktakeLine(long Id, Guid LineKey, long ProductId, decimal ExpectedQuantity,
        decimal CountedQuantity, decimal Difference, decimal? GainUnitCost, long SnapshotLedgerId);
}

