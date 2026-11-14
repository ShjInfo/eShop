using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopInventory
{
    private const string BalanceColumns = """
        p.Id AS ProductId, p.ProductKey, p.Name, p.Sku, b.WarehouseId,
        b.QuantityOnHand, b.QuantityReserved, b.QuantityAvailable, b.AverageCost, b.ReorderPoint, b.UpdatedOnUtc
        """;
    private const decimal MaxQuantityOrCost = 99_999_999_999_999.9999m;

    public static async Task<ShopWarehouseDto[]> GetWarehousesAsync(NpgsqlConnection db, CancellationToken ct) =>
        (await db.QueryAsync<ShopWarehouseDto>(new CommandDefinition("""
            SELECT Id, Code, Name, IsDefault, IsActive FROM dbo.Warehouse ORDER BY IsDefault DESC, Code, Id
            """, cancellationToken: ct))).ToArray();

    public static async Task<ShopInventoryBalancePage> GetBalancesAsync(NpgsqlConnection db, long? warehouseId,
        string? search, bool? lowStock, int pageIndex, int pageSize, CancellationToken ct)
    {
        ValidateId(warehouseId);
        (pageIndex, pageSize, var offset) = Page(pageIndex, pageSize);
        const string predicate = """
            FROM dbo.InventoryBalance b JOIN dbo.Product p ON p.Id=b.ProductId
            WHERE NOT p.Deleted AND (@warehouseId IS NULL OR b.WarehouseId=@warehouseId)
              AND (@search IS NULL OR strpos(lower(p.Name),lower(@search))>0
                   OR strpos(lower(p.Sku),lower(@search))>0)
              AND (NOT @lowStock OR (b.ReorderPoint>0 AND b.QuantityAvailable<=b.ReorderPoint))
            """;
        using var result = await db.QueryMultipleAsync(new CommandDefinition(
            "SELECT count(*) " + predicate + "; SELECT " + BalanceColumns + " " + predicate +
            " ORDER BY p.Name,p.Id,b.WarehouseId OFFSET @offset LIMIT @pageSize",
            new { warehouseId, search = string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
                lowStock = lowStock == true, offset, pageSize }, cancellationToken: ct));
        var count = await result.ReadSingleAsync<long>();
        return new(pageIndex, pageSize, count, (await result.ReadAsync<ShopInventoryBalanceDto>()).ToArray());
    }

    public static async Task<ShopInventoryLedgerPage> GetLedgerAsync(NpgsqlConnection db, long productId,
        long? warehouseId, DateTimeOffset? from, DateTimeOffset? to, int pageIndex, int pageSize, CancellationToken ct)
    {
        ValidateId(productId);
        ValidateId(warehouseId);
        if (from > to)
            throw Invalid("开始时间不得晚于结束时间。");
        (pageIndex, pageSize, var offset) = Page(pageIndex, pageSize);
        const string predicate = """
            FROM dbo.InventoryLedger l JOIN dbo.Product p ON p.Id=l.ProductId
            WHERE l.ProductId=@productId AND (@warehouseId IS NULL OR l.WarehouseId=@warehouseId)
              AND (@fromUtc IS NULL OR l.OccurredOnUtc>=@fromUtc)
              AND (@toUtc IS NULL OR l.OccurredOnUtc<=@toUtc)
            """;
        using var result = await db.QueryMultipleAsync(new CommandDefinition(
            "SELECT count(*) " + predicate + """
            ; SELECT l.Id,l.OccurredOnUtc,l.ProductId,p.ProductKey,p.Name,l.WarehouseId,
                     l.Quantity,l.UnitCost,l.Amount,l.BalanceAfter,l.SourceType,l.SourceId,l.Remark
            """ + " " + predicate + " ORDER BY l.Id DESC OFFSET @offset LIMIT @pageSize",
            new { productId, warehouseId, fromUtc = from?.ToUniversalTime(), toUtc = to?.ToUniversalTime(), offset, pageSize },
            cancellationToken: ct));
        var count = await result.ReadSingleAsync<long>();
        return new(pageIndex, pageSize, count, (await result.ReadAsync<ShopInventoryLedgerDto>()).ToArray());
    }

    public static async Task<ShopInventoryReservationPage> GetReservationsAsync(NpgsqlConnection db, int? status,
        int pageIndex, int pageSize, CancellationToken ct)
    {
        if (status is < 0 or > 3)
            throw Invalid("无效的库存预留状态。");
        (pageIndex, pageSize, var offset) = Page(pageIndex, pageSize);
        const string predicate = " FROM dbo.InventoryReservation WHERE (@status IS NULL OR Status=@status)";
        using var result = await db.QueryMultipleAsync(new CommandDefinition(
            "SELECT count(*)" + predicate + """
            ; SELECT Id,ShopOrderId,ProductId,WarehouseId,Quantity,Status::int AS Status,ExpiresOnUtc,CreatedOnUtc
            """ + predicate + " ORDER BY Id DESC OFFSET @offset LIMIT @pageSize",
            new { status, offset, pageSize }, cancellationToken: ct));
        var count = await result.ReadSingleAsync<long>();
        return new(pageIndex, pageSize, count, (await result.ReadAsync<ShopInventoryReservationDto>()).ToArray());
    }

    public static async Task<ShopInventoryAdjustmentResult> AdjustAsync(NpgsqlConnection db,
        ShopInventoryAdjustmentRequest request, Guid operatorId, CancellationToken ct)
    {
        var key = ValidateKey(request.IdempotencyKey);
        ValidateId(request.WarehouseId);
        if (request.Remark?.Length > 500 || request.Lines is not { Count: >= 1 and <= 100 }
            || request.Lines.Any(line => line is null || line.ProductId <= 0 || line.Quantity == 0
                || line.Quantity < -MaxQuantityOrCost || line.Quantity > MaxQuantityOrCost
                || decimal.Round(line.Quantity, 4) != line.Quantity
                || (line.UnitCost is { } cost && (cost < 0 || cost > MaxQuantityOrCost || decimal.Round(cost, 4) != cost)))
            || request.Lines.Select(line => line.ProductId).Distinct().Count() != request.Lines.Count)
            throw Invalid("请提供 1 至 100 条不重复的有效调整明细，数量和成本最多保留四位小数。");

        const string operation = "InventoryAdjustment";
        var warehouseId = request.WarehouseId;
        var lines = request.Lines.OrderBy(line => line.ProductId).ToArray();
        var fingerprint = Hash(JsonSerializer.Serialize(new
        {
            warehouseId,
            request.Remark,
            Lines = lines.Select(line => new
            {
                line.ProductId,
                Quantity = CanonicalDecimal(line.Quantity),
                UnitCost = line.UnitCost is { } cost ? CanonicalDecimal(cost) : null
            })
        }));
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        var prior = await LockRequestAsync(db, tx, operation, key, fingerprint, ct);
        if (prior is not null)
        {
            var replay = JsonSerializer.Deserialize<ShopInventoryAdjustmentResult>(prior)!;
            await tx.CommitAsync(ct);
            return replay;
        }

        var active = await db.ExecuteScalarAsync<bool?>(new CommandDefinition(
            "SELECT IsActive FROM dbo.Warehouse WHERE Id=@warehouseId", new { warehouseId }, tx, cancellationToken: ct));
        if (active is null)
            throw new ShopOperationException("仓库不存在。", 404, "not_found");
        if (!active.Value)
            throw new ShopOperationException("仓库已停用。", 409, "invalid_state");

        var sourceId = OperationId(operation, key);
        var keyHash = Hash(key);
        var before = new List<BalanceAudit>(lines.Length);
        var balances = new List<ShopInventoryBalanceDto>(lines.Length);
        foreach (var line in lines)
        {
            var productId = line.ProductId;
            var product = await db.QuerySingleOrDefaultAsync<ProductRow>(new CommandDefinition("""
                SELECT ProductKey, TrackInventory FROM dbo.Product WHERE Id=@productId AND NOT Deleted FOR UPDATE
                """, new { productId }, tx, cancellationToken: ct));
            if (product is null)
                throw new ShopOperationException("商品不存在。", 404, "not_found");
            if (!product.TrackInventory)
                throw new ShopOperationException("商品未启用库存跟踪。", 409, "invalid_state");

            // The product lock serializes balance changes, including writes from other inventory functions.
            var snapshot = await ReadBalanceAsync(db, tx, productId, warehouseId, ct);
            var onHand = snapshot?.QuantityOnHand ?? 0;
            var reserved = snapshot?.QuantityReserved ?? 0;
            if (onHand + line.Quantity < reserved)
                throw reserved > 0
                    ? new ShopOperationException("调整后库存不足以覆盖预留，请先处理预留或取消订单。", 409, "reserved_stock_conflict")
                    : new ShopOperationException("库存不足。", 409, "insufficient_stock");

            before.Add(new BalanceAudit(productId, onHand, reserved, snapshot?.AverageCost ?? 0));
            await db.ExecuteAsync(new CommandDefinition("""
                SELECT * FROM dbo.inventory_post(@productId,@warehouseId,@quantity,@unitCost,'Adjustment',
                    @sourceId,@productKey,@ledgerKey,@operatorId,@remark)
                """, new
                {
                    productId, warehouseId, line.Quantity, line.UnitCost, sourceId, product.ProductKey,
                    ledgerKey = $"Adjust:{keyHash}:{productId}", operatorId, request.Remark
                }, tx, cancellationToken: ct));
            balances.Add((await ReadBalanceAsync(db, tx, productId, warehouseId, ct))!);
        }

        var result = new ShopInventoryAdjustmentResult(key, balances);
        await ShopAuditWriter.WriteAsync(db, tx, "InventoryAdjustment", sourceId, "Post", operatorId,
            new { warehouseId, Balances = before },
            new { warehouseId, Balances = balances.Select(b =>
                new BalanceAudit(b.ProductId, b.QuantityOnHand, b.QuantityReserved, b.AverageCost)) }, ct);
        await SaveResultAsync(db, tx, operation, key, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public static async Task<ShopInventoryExpirationResult> ExpireAsync(NpgsqlConnection db, string? idempotencyKey,
        Guid operatorId, CancellationToken ct)
    {
        const string operation = "InventoryExpiration";
        var key = ValidateKey(idempotencyKey);
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        var prior = await LockRequestAsync(db, tx, operation, key, Hash(operation), ct);
        if (prior is not null)
        {
            var replay = JsonSerializer.Deserialize<ShopInventoryExpirationResult>(prior)!;
            await tx.CommitAsync(ct);
            return replay;
        }

        var count = await db.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT dbo.inventory_expire(CURRENT_TIMESTAMP, 200, true)", transaction: tx, cancellationToken: ct));
        var result = new ShopInventoryExpirationResult(count);
        await ShopAuditWriter.WriteAsync(db, tx, operation, OperationId(operation, key), "Expire", operatorId,
            null, result, ct);
        await SaveResultAsync(db, tx, operation, key, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task<string?> LockRequestAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        string operation, string key, string fingerprint, CancellationToken ct)
    {
        var inserted = await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopOperationRequest(Operation,RequestKey,RequestHash) VALUES(@operation,@key,@fingerprint)
            ON CONFLICT (Operation,RequestKey) DO NOTHING
            """, new { operation, key, fingerprint }, tx, cancellationToken: ct));
        if (inserted != 0)
            return null;

        var prior = await db.QuerySingleAsync<RequestRow>(new CommandDefinition("""
            SELECT RequestHash,ResultJson::text AS ResultJson FROM dbo.ShopOperationRequest
            WHERE Operation=@operation AND RequestKey=@key FOR UPDATE
            """, new { operation, key }, tx, cancellationToken: ct));
        if (!string.Equals(prior.RequestHash, fingerprint, StringComparison.Ordinal))
            throw new ShopOperationException("幂等键已用于不同的请求。", 409, "duplicate_request");
        return prior.ResultJson ?? throw new InvalidDataException("Committed inventory request has no result.");
    }

    private static Task SaveResultAsync<T>(NpgsqlConnection db, NpgsqlTransaction tx, string operation,
        string key, T result, CancellationToken ct) =>
        db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ShopOperationRequest SET ResultJson=CAST(@json AS jsonb)
            WHERE Operation=@operation AND RequestKey=@key
            """, new { operation, key, json = JsonSerializer.Serialize(result) }, tx, cancellationToken: ct));

    private static Task<ShopInventoryBalanceDto?> ReadBalanceAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long productId, long warehouseId, CancellationToken ct) =>
        db.QuerySingleOrDefaultAsync<ShopInventoryBalanceDto>(new CommandDefinition("SELECT " + BalanceColumns + """
             FROM dbo.InventoryBalance b JOIN dbo.Product p ON p.Id=b.ProductId
             WHERE b.ProductId=@productId AND b.WarehouseId=@warehouseId
            """, new { productId, warehouseId }, tx, cancellationToken: ct));

    private static (int Index, int Size, long Offset) Page(int index, int size)
    {
        if (index < 0)
            throw Invalid("页码不能小于零。");
        size = Math.Clamp(size, 1, 100);
        return (index, size, (long)index * size);
    }

    private static void ValidateId(long? id)
    {
        if (id is <= 0)
            throw Invalid("商品或仓库编号无效。");
    }

    private static string ValidateKey(string? key) =>
        string.IsNullOrWhiteSpace(key) || key.Length > 160 || key.Any(char.IsControl)
            ? throw Invalid("请输入有效的幂等键，最多 160 字。")
            : key;

    private static string CanonicalDecimal(decimal value) => value.ToString("G29", CultureInfo.InvariantCulture);

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static Guid OperationId(string operation, string key)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(operation + ":" + key));
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes.AsSpan(0, 16), bigEndian: true);
    }

    private static ShopOperationException Invalid(string message) => new(message, 400);

    private sealed record ProductRow(Guid ProductKey, bool TrackInventory);
    private sealed record RequestRow(string RequestHash, string? ResultJson);
    private sealed record BalanceAudit(long ProductId, decimal QuantityOnHand, decimal QuantityReserved, decimal AverageCost);
}
