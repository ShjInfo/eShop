using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopPurchasingWorkspace
{
    internal static RouteGroupBuilder MapShopPurchasingWorkspace(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop").RequireAuthorization();
        MapList<ShopPurchasingOption>("/purchasing/suppliers", """
            SELECT s.Id,s.Name FROM dbo.CatalogSupplier s WHERE s.IsActive
              AND (@search='' OR strpos(lower(s.Name),lower(@search))>0) ORDER BY s.Name,s.Id
            """);
        MapList<ShopPurchasingOption>("/purchasing/products", """
            SELECT p.Id,p.Name FROM dbo.Product p WHERE NOT p.Deleted
              AND (@search='' OR strpos(lower(p.Name),lower(@search))>0 OR strpos(lower(COALESCE(p.Gtin,'')),lower(@search))>0)
            ORDER BY p.Name,p.Id
            """);
        MapList<ShopPurchasingDocument>("/purchases/{parentId:long}/receipts", """
            SELECT Id,ReceiptNumber Number,Status::int Status,WarehouseId,CreatedOnUtc FROM dbo.GoodsReceipt
            WHERE PurchaseOrderId=@parentId ORDER BY Id DESC
            """);
        MapList<ShopPurchasingDocument>("/purchase-receipts/{parentId:long}/returns", """
            SELECT Id,ReturnNumber Number,Status::int Status,WarehouseId,CreatedOnUtc FROM dbo.PurchaseReturn
            WHERE GoodsReceiptId=@parentId ORDER BY Id DESC
            """);
        MapList<ShopPurchasingDocument>("/inventory/stocktakes", """
            SELECT s.Id,s.Id::text Number,s.Status::int Status,s.WarehouseId,s.CreatedOnUtc FROM dbo.Stocktake s
            WHERE (@warehouseId IS NULL OR s.WarehouseId=@warehouseId)
              AND (@productId IS NULL OR EXISTS(SELECT 1 FROM dbo.StocktakeLine l WHERE l.StocktakeId=s.Id AND l.ProductId=@productId))
            ORDER BY s.Id DESC
            """);
        MapList<ShopPurchasingDocument>("/inventory/transfers", """
            SELECT s.Id,s.Id::text Number,s.Status::int Status,s.FromWarehouseId WarehouseId,s.CreatedOnUtc FROM dbo.StockTransfer s
            WHERE (@warehouseId IS NULL OR @warehouseId IN (s.FromWarehouseId,s.ToWarehouseId))
              AND (@productId IS NULL OR EXISTS(SELECT 1 FROM dbo.StockTransferLine l WHERE l.StockTransferId=s.Id AND l.ProductId=@productId))
            ORDER BY s.Id DESC
            """);
        MapList<ShopPayableRow>("/payables", Payables, summarizePayables: true);
        MapDetail("/purchase-receipts/{id:long}", ShopProcurementReceipts.GetAsync);
        MapDetail("/purchase-returns/{id:long}", ShopProcurementReturns.GetAsync);
        MapDetail("/inventory/stocktakes/{id:long}", ShopStocktake.ReadStocktakeAsync);
        MapDetail("/inventory/transfers/{id:long}", ShopStocktake.ReadTransferAsync);
        return group;

        void MapList<T>(string path, string sql, bool summarizePayables = false) =>
            group.MapGet(path, async Task<IResult> (HttpContext context) =>
                await ShopProcurementEndpoints.ExecuteAsync(context, repository, (db, _, ct) => PageAsync<T>(db, context, sql, ct, summarizePayables)));

        void MapDetail<T>(string path, Func<NpgsqlConnection, NpgsqlTransaction, long, CancellationToken, Task<T>> read) =>
            group.MapGet(path, (HttpContext context, long id) =>
                ShopProcurementEndpoints.ExecuteAsync(context, repository, async (db, _, ct) =>
                {
                    await using var tx = await ShopProcurement.BeginAsync(db, ct, read: true);
                    var result = await read(db, tx, id, ct);
                    await tx.CommitAsync(ct);
                    return result;
                }));
    }

    private static async Task<ShopInventoryReportPage<T>> PageAsync<T>(NpgsqlConnection db, HttpContext context,
        string sql, CancellationToken ct, bool summarizePayables)
    {
        await ShopOperationGate.EnsureInventoryReadableAsync(db, ct);
        var query = context.Request.Query;
        var page = ShopProcurementEndpoints.QueryNumber<int>(query, "pageIndex") ?? 0;
        var size = ShopProcurementEndpoints.QueryNumber<int>(query, "pageSize") ?? 20;
        var warehouseId = ShopProcurementEndpoints.QueryNumber<long>(query, "warehouseId");
        var productId = ShopProcurementEndpoints.QueryNumber<long>(query, "productId");
        var supplierId = ShopProcurementEndpoints.QueryNumber<long>(query, "supplierId");
        var status = ShopProcurementEndpoints.QueryNumber<int>(query, "status");
        var search = query["search"].ToString().Trim();
        var parentId = context.Request.RouteValues.TryGetValue("parentId", out var raw) ? long.Parse(raw!.ToString()!) : (long?)null;
        if (page < 0 || size is < 1 or > 100 || warehouseId is <= 0 || productId is <= 0 ||
            supplierId is <= 0 || status is < 0 || parentId is <= 0 || search.Length > 200 || search.Contains('\0'))
            throw ShopProcurement.Invalid("筛选或分页参数无效。");
        var args = new { take = size + 1, skip = (long)page * size, parentId, warehouseId, productId, supplierId, status, search };
        if (summarizePayables)
        {
            await using var tx = await ShopProcurement.BeginAsync(db, ct, read: true);
            using var result = await db.QueryMultipleAsync(new CommandDefinition(
                $"SELECT COALESCE(sum(Amount-SettledAmount),0) FROM ({sql}) items; {sql} ORDER BY DueDate,Id LIMIT @take OFFSET @skip",
                args, tx, cancellationToken: ct));
            var net = await result.ReadSingleAsync<decimal>();
            var items = (await result.ReadAsync<T>()).ToArray();
            await tx.CommitAsync(ct);
            return new(page, size, items.Length > size, $"筛选结果未结净额 {net:N2} CNY", items.Take(size).ToArray());
        }
        var rows = (await db.QueryAsync<T>(new CommandDefinition(sql + " LIMIT @take OFFSET @skip", args,
            cancellationToken: ct))).ToArray();
        return new(page, size, rows.Length > size, "", rows.Take(size).ToArray());
    }

    private const string Payables = """
        SELECT ap.Id,ap.PayableKey,ap.SourceType,COALESCE(pr.Id,g.Id) DocumentId,
               COALESCE(pr.ReturnNumber,g.ReceiptNumber) DocumentNumber,
               po.Id PurchaseOrderId,po.OrderNumber PurchaseOrderNumber,ap.SupplierId,s.Name SupplierName,
               ap.CurrencyCode::text CurrencyCode,ap.Amount,ap.SettledAmount,
               to_char(ap.DueDate,'YYYY-MM-DD') DueDate,ap.Status::int Status,original.PayableKey OriginalPayableKey
        FROM dbo.AccountsPayable ap JOIN dbo.CatalogSupplier s ON s.Id=ap.SupplierId
        LEFT JOIN dbo.PurchaseReturn pr ON ap.SourceType='PurchaseReturn' AND pr.PurchaseReturnKey=ap.SourceId
        JOIN dbo.GoodsReceipt g ON (ap.SourceType='GoodsReceipt' AND g.GoodsReceiptKey=ap.SourceId) OR g.Id=pr.GoodsReceiptId
        JOIN dbo.PurchaseOrder po ON po.Id=g.PurchaseOrderId
        LEFT JOIN dbo.AccountsPayable original ON pr.Id IS NOT NULL AND original.SourceType='GoodsReceipt' AND original.SourceId=g.GoodsReceiptKey
        WHERE (@supplierId IS NULL OR ap.SupplierId=@supplierId) AND (@status IS NULL OR ap.Status=@status)
          AND (@search='' OR strpos(lower(s.Name),lower(@search))>0 OR strpos(lower(po.OrderNumber),lower(@search))>0
              OR strpos(lower(COALESCE(pr.ReturnNumber,g.ReceiptNumber)),lower(@search))>0)
        """;

    internal static async Task<ShopGoodsReceiptPayable?> ReadPayableAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        string type, Guid key, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<Payable>(new CommandDefinition("""
            SELECT PayableKey,CurrencyCode::text CurrencyCode,Amount,SettledAmount,to_char(DueDate,'YYYY-MM-DD') DueDate,
                   Status::int Status FROM dbo.AccountsPayable WHERE SourceType=@type AND SourceId=@key
            """, new { type, key }, tx, cancellationToken: ct));
        return row is null ? null : new(row.PayableKey, row.CurrencyCode, row.Amount, row.SettledAmount,
            DateOnly.ParseExact(row.DueDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), row.Status);
    }

    private sealed record Payable(Guid PayableKey, string CurrencyCode, decimal Amount, decimal SettledAmount, string DueDate, int Status);
}

