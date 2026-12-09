using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopInventoryReports
{
    private const string LedgerBasis = "库存台账，UTC 区间左闭右开，出库数量和金额以正数显示。";
    private const string AgeBasis = "按仓库和商品以台账 FIFO 估算剩余入库层，库龄从该仓入库日计算，调拨入视为新入库。批次号仅在可追溯收货行时显示。";

    internal static Task<ShopInventoryReportPage<ShopStockSummaryRow>> SummaryAsync(NpgsqlConnection db, Filter filter,
        CancellationToken ct) => ReadAsync<ShopStockSummaryRow>(db, filter, LedgerBasis, """
        WITH summary AS (
            SELECT l.ProductId,l.WarehouseId,
              COALESCE(sum(l.Quantity) FILTER (WHERE l.OccurredOnUtc < @FromUtc),0) OpeningQuantity,
              COALESCE(sum(l.Quantity) FILTER (WHERE l.Quantity>0 AND (CAST(@FromUtc AS timestamptz) IS NULL OR l.OccurredOnUtc>=@FromUtc)),0) InQuantity,
              COALESCE(-sum(l.Quantity) FILTER (WHERE l.Quantity<0 AND (CAST(@FromUtc AS timestamptz) IS NULL OR l.OccurredOnUtc>=@FromUtc)),0) OutQuantity,
              sum(l.Quantity) ClosingQuantity,
              COALESCE(sum(l.Amount) FILTER (WHERE l.OccurredOnUtc < @FromUtc),0) OpeningAmount,
              COALESCE(sum(l.Amount) FILTER (WHERE l.Quantity>0 AND (CAST(@FromUtc AS timestamptz) IS NULL OR l.OccurredOnUtc>=@FromUtc)),0) InAmount,
              COALESCE(-sum(l.Amount) FILTER (WHERE l.Quantity<0 AND (CAST(@FromUtc AS timestamptz) IS NULL OR l.OccurredOnUtc>=@FromUtc)),0) OutAmount,
              sum(l.Amount) ClosingAmount
            FROM dbo.InventoryLedger l
            WHERE (CAST(@ToUtc AS timestamptz) IS NULL OR l.OccurredOnUtc < @ToUtc)
              AND (@WarehouseId IS NULL OR l.WarehouseId=@WarehouseId)
              AND (@ProductId IS NULL OR l.ProductId=@ProductId)
            GROUP BY l.ProductId,l.WarehouseId
        )
        SELECT s.ProductId,p.Name ProductName,s.WarehouseId,w.Name WarehouseName,
               s.OpeningQuantity,s.InQuantity,s.OutQuantity,s.ClosingQuantity,
               s.OpeningAmount,s.InAmount,s.OutAmount,s.ClosingAmount
        FROM summary s JOIN dbo.Product p ON p.Id=s.ProductId JOIN dbo.Warehouse w ON w.Id=s.WarehouseId
        ORDER BY s.ProductId,s.WarehouseId
        """, ct);

    internal static Task<ShopInventoryReportPage<ShopStockMovementRow>> MovementAsync(NpgsqlConnection db, Filter filter,
        CancellationToken ct) => ReadAsync<ShopStockMovementRow>(db, filter, LedgerBasis, """
        SELECT l.ProductId,p.Name ProductName,l.WarehouseId,w.Name WarehouseName,l.SourceType,
            COALESCE(sum(l.Quantity) FILTER (WHERE l.Quantity>0),0) InQuantity,
            COALESCE(-sum(l.Quantity) FILTER (WHERE l.Quantity<0),0) OutQuantity,
            COALESCE(sum(l.Amount) FILTER (WHERE l.Quantity>0),0) InAmount,
            COALESCE(-sum(l.Amount) FILTER (WHERE l.Quantity<0),0) OutAmount,count(*) Entries
        FROM dbo.InventoryLedger l JOIN dbo.Product p ON p.Id=l.ProductId JOIN dbo.Warehouse w ON w.Id=l.WarehouseId
        WHERE (CAST(@FromUtc AS timestamptz) IS NULL OR l.OccurredOnUtc>=@FromUtc) AND (CAST(@ToUtc AS timestamptz) IS NULL OR l.OccurredOnUtc<@ToUtc)
          AND (@WarehouseId IS NULL OR l.WarehouseId=@WarehouseId) AND (@ProductId IS NULL OR l.ProductId=@ProductId)
          AND (@SourceType IS NULL OR l.SourceType=@SourceType)
        GROUP BY l.ProductId,p.Name,l.WarehouseId,w.Name,l.SourceType
        ORDER BY l.ProductId,l.WarehouseId,l.SourceType
        """, ct);

    internal static Task<ShopInventoryReportPage<ShopLowStockRow>> LowAsync(NpgsqlConnection db, Filter filter,
        CancellationToken ct) => ReadAsync<ShopLowStockRow>(db, filter, "可用量低于补货点，仅含启用仓库和库存跟踪商品。", """
        SELECT b.ProductId,p.Name ProductName,b.WarehouseId,w.Name WarehouseName,
               b.QuantityOnHand,b.QuantityReserved,b.QuantityAvailable,b.ReorderPoint
        FROM dbo.InventoryBalance b JOIN dbo.Product p ON p.Id=b.ProductId JOIN dbo.Warehouse w ON w.Id=b.WarehouseId
        WHERE w.IsActive AND p.TrackInventory AND NOT p.Deleted AND b.QuantityAvailable<b.ReorderPoint
          AND (@WarehouseId IS NULL OR b.WarehouseId=@WarehouseId) AND (@ProductId IS NULL OR b.ProductId=@ProductId)
        ORDER BY b.ProductId,b.WarehouseId
        """, ct);

    internal static Task<ShopInventoryReportPage<ShopStockAgeRow>> AgeAsync(NpgsqlConnection db, Filter filter,
        CancellationToken ct) => ReadAsync<ShopStockAgeRow>(db, filter, AgeBasis, RemainingLayers + """
        , bucketed AS (
            SELECT r.*,CASE WHEN r.AgeDays<=30 THEN '0-30' WHEN r.AgeDays<=60 THEN '31-60'
                WHEN r.AgeDays<=90 THEN '61-90' ELSE '91+' END AgeBucket FROM remaining r
        )
        SELECT r.ProductId,p.Name ProductName,r.WarehouseId,w.Name WarehouseName,r.Id InboundLedgerId,
               r.OccurredOnUtc InboundOnUtc,gl.BatchNo,r.AgeDays,r.AgeBucket,r.RemainingQuantity
        FROM bucketed r JOIN dbo.Product p ON p.Id=r.ProductId JOIN dbo.Warehouse w ON w.Id=r.WarehouseId
        LEFT JOIN dbo.GoodsReceipt g ON r.SourceType='PurchaseReceipt' AND g.GoodsReceiptKey=r.SourceId
        LEFT JOIN dbo.GoodsReceiptLine gl ON gl.GoodsReceiptId=g.Id AND gl.LineKey=r.SourceLineId
        WHERE @AgeBucket IS NULL OR r.AgeBucket=@AgeBucket
        ORDER BY r.ProductId,r.WarehouseId,r.OccurredOnUtc,r.Id
        """, ct);

    private const string RemainingLayers = """
        WITH history AS (
            SELECT l.Id,l.ProductId,l.WarehouseId,l.OccurredOnUtc,l.Quantity,l.UnitCost,l.SourceType,l.SourceId,l.SourceLineId
            FROM dbo.InventoryLedger l
            WHERE l.OccurredOnUtc < COALESCE(@ToUtc,CURRENT_TIMESTAMP)
              AND (@WarehouseId IS NULL OR l.WarehouseId=@WarehouseId) AND (@ProductId IS NULL OR l.ProductId=@ProductId)
        ), flows AS (
            SELECT h.*,
                sum(GREATEST(h.Quantity,0)) OVER (
                    PARTITION BY h.ProductId,h.WarehouseId ORDER BY h.OccurredOnUtc,h.Id ROWS UNBOUNDED PRECEDING
                ) CumulativeIn,
                sum(GREATEST(-h.Quantity,0)) OVER (PARTITION BY h.ProductId,h.WarehouseId) TotalOut
            FROM history h
        ), remaining AS (
            SELECT f.*,LEAST(f.Quantity,GREATEST(0,f.CumulativeIn-f.TotalOut)) RemainingQuantity,
                (COALESCE(@ToUtc,CURRENT_TIMESTAMP) AT TIME ZONE 'UTC')::date -
                  (f.OccurredOnUtc AT TIME ZONE 'UTC')::date AgeDays
            FROM flows f WHERE f.Quantity>0 AND f.CumulativeIn>f.TotalOut
        )
        """;

    internal static Task<ShopInventoryReportPage<ShopExpiryRow>> ExpiryAsync(NpgsqlConnection db, Filter filter,
        CancellationToken ct) => ReadAsync<ShopExpiryRow>(db, filter, "按 FIFO 估算剩余数量，仅列出可追溯的收货批次。",
        RemainingLayers + """
        , dated AS (
            SELECT r.ProductId,p.Name ProductName,r.WarehouseId,w.Name WarehouseName,gl.BatchNo,
                to_char(gl.ProductionDate,'YYYY-MM-DD') ProductionDate,to_char(gl.ExpiryDate,'YYYY-MM-DD') ExpiryDate,
                r.RemainingQuantity,r.UnitCost,round(r.RemainingQuantity*p.Price,4) RetailValue,
                gl.ExpiryDate-(CURRENT_TIMESTAMP AT TIME ZONE 'Asia/Shanghai')::date DaysToExpiry,
                p.ExpiryWarningDays,p.ExpiryCriticalDays,g.ReceivedOnUtc LastReceiptOnUtc,r.Id
            FROM remaining r JOIN dbo.Product p ON p.Id=r.ProductId JOIN dbo.Warehouse w ON w.Id=r.WarehouseId
            JOIN dbo.GoodsReceipt g ON r.SourceType='PurchaseReceipt' AND g.GoodsReceiptKey=r.SourceId AND g.Status=1
            JOIN dbo.GoodsReceiptLine gl ON gl.GoodsReceiptId=g.Id AND gl.LineKey=r.SourceLineId
            WHERE gl.ExpiryDate IS NOT NULL
        )
        SELECT ProductId,ProductName,WarehouseId,WarehouseName,BatchNo,ProductionDate,ExpiryDate,
            RemainingQuantity,UnitCost,RetailValue,DaysToExpiry,
            CASE WHEN DaysToExpiry<=0 THEN 'Expired' WHEN DaysToExpiry<=ExpiryCriticalDays THEN 'Critical' ELSE 'Warning' END Level,LastReceiptOnUtc
        FROM dated WHERE DaysToExpiry<=LEAST(@Days,ExpiryWarningDays) ORDER BY DaysToExpiry,Id
        """, ct);

    internal static async Task<ShopProductExpirySettings> ReadExpirySettingsAsync(NpgsqlConnection db,
        long id, CancellationToken ct, NpgsqlTransaction? transaction = null) =>
        await db.QuerySingleOrDefaultAsync<ShopProductExpirySettings>(new CommandDefinition("""
            SELECT IsPerishable,ShelfLifeDays,ExpiryWarningDays,ExpiryCriticalDays
            FROM dbo.Product WHERE Id=@id AND NOT Deleted
            """ + (transaction is null ? "" : " FOR UPDATE"), new { id }, transaction, cancellationToken: ct))
        ?? throw new ShopOperationException("商品不存在。", 404, "product_not_found");

    internal static async Task<ShopProductExpirySettings> WriteExpirySettingsAsync(NpgsqlConnection db,
        long id, Guid actor, ShopProductExpirySettings settings, CancellationToken ct)
    {
        if (settings.ShelfLifeDays is < 1 or > 3650 ||
            settings.ExpiryWarningDays is < 0 or > 3650 || settings.ExpiryCriticalDays < 0 ||
            settings.ExpiryCriticalDays > settings.ExpiryWarningDays)
            throw ShopProcurement.Invalid("保质期或临期提醒天数无效。");

        await using var transaction = await ShopProcurement.BeginAsync(db, ct);
        var before = await ReadExpirySettingsAsync(db, id, ct, transaction);
        if (before != settings)
        {
            var key = await db.QuerySingleAsync<Guid>(new CommandDefinition("""
                UPDATE dbo.Product SET IsPerishable=@IsPerishable,ShelfLifeDays=@ShelfLifeDays,
                    ExpiryWarningDays=@ExpiryWarningDays,ExpiryCriticalDays=@ExpiryCriticalDays
                WHERE Id=@id RETURNING ProductKey
                """, new { id, settings.IsPerishable, settings.ShelfLifeDays, settings.ExpiryWarningDays,
                    settings.ExpiryCriticalDays }, transaction, cancellationToken: ct));
            await ShopAuditWriter.WriteAsync(db, transaction, "Product", key, "UpdateExpirySettings", actor,
                before, settings, ct);
        }
        await transaction.CommitAsync(ct);
        return settings;
    }

    private static async Task<ShopInventoryReportPage<T>> ReadAsync<T>(NpgsqlConnection db, Filter filter, string basis,
        string sql, CancellationToken ct)
    {
        await ShopOperationGate.EnsureInventoryReadableAsync(db, ct);
        var rows = (await db.QueryAsync<T>(new CommandDefinition(sql + " LIMIT @take OFFSET @skip", new
        {
            filter.FromUtc, filter.ToUtc, filter.WarehouseId, filter.ProductId, filter.SourceType, filter.AgeBucket, filter.Days,
            take = filter.PageSize + 1, skip = (long)filter.PageIndex * filter.PageSize
        }, cancellationToken: ct))).ToArray();
        return new(filter.PageIndex, filter.PageSize, rows.Length > filter.PageSize, basis,
            rows.Take(filter.PageSize).ToArray());
    }

    internal sealed record Filter(DateTime? FromUtc, DateTime? ToUtc, long? WarehouseId, long? ProductId,
        string? SourceType, string? AgeBucket, int PageIndex, int PageSize, int Days = 30);
}

