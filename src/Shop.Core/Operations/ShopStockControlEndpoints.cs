using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopStockControlEndpoints
{
    internal static RouteGroupBuilder MapShopStockControl(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop").RequireAuthorization();
        group.MapPost("/inventory/stocktakes", async Task<IResult> (HttpContext context) =>
            await WriteAsync(context, repository, async (db, actor, ct) => await ShopStocktake.CreateAsync(db, actor,
                await ShopProcurementEndpoints.BodyAsync<ShopStocktakeCreateRequest>(context, ct), ct)));
        group.MapPost("/inventory/stocktakes/{id:long}/post", (HttpContext context, long id) =>
            WriteAsync(context, repository, (db, actor, ct) => ShopStocktake.PostAsync(db, id, actor, Key(context), ct)));
        group.MapPost("/inventory/transfers", async Task<IResult> (HttpContext context) =>
            await WriteAsync(context, repository, async (db, actor, ct) => await ShopStocktake.CreateTransferAsync(db, actor,
                await ShopProcurementEndpoints.BodyAsync<ShopStockTransferCreateRequest>(context, ct), ct)));
        group.MapPost("/inventory/transfers/{id:long}/post", (HttpContext context, long id) =>
            WriteAsync(context, repository, (db, actor, ct) => ShopStocktake.PostTransferAsync(db, id, actor, Key(context), ct)));

        MapReport<ShopStockSummaryRow>("stock-summary", ShopInventoryReports.SummaryAsync);
        MapReport<ShopStockMovementRow>("movement", ShopInventoryReports.MovementAsync);
        MapReport<ShopLowStockRow>("low-stock", ShopInventoryReports.LowAsync);
        MapReport<ShopStockAgeRow>("age", ShopInventoryReports.AgeAsync);
        group.MapGet("/inventory/expiry", async Task<IResult> (HttpContext context) =>
            await ShopProcurementEndpoints.ExecuteAsync(context, repository, (db, _, ct) =>
                ShopInventoryReports.ExpiryAsync(db, Filter(context.Request.Query, "expiry"), ct),
                readRoles: ["Owner", "Warehouse", "Purchaser"]));
        group.MapGet("/inventory/expiry/export", async Task<IResult> (HttpContext context) =>
            await ShopProcurementEndpoints.ExecuteAsync(context, repository,
                (db, _, ct) => ExportExpiryAsync(context, db, ct),
                readRoles: ["Owner", "Warehouse", "Purchaser"]));
        group.MapGet("/inventory/expiry/products/{id:long}", (HttpContext context, long id) =>
            ShopProcurementEndpoints.ExecuteAsync(context, repository,
                (db, _, ct) => ShopInventoryReports.ReadExpirySettingsAsync(db, id, ct),
                readRoles: ["Owner", "Warehouse", "Purchaser"]));
        group.MapPut("/inventory/expiry/products/{id:long}", (HttpContext context, long id) =>
            ShopProcurementEndpoints.ExecuteAsync(context, repository, async (db, actor, ct) =>
                await ShopInventoryReports.WriteExpirySettingsAsync(db, id, actor,
                    await ShopProcurementEndpoints.BodyAsync<ShopProductExpirySettings>(context, ct), ct)));
        group.MapGet("/products/purchase-warehouses", async Task<IResult> (HttpContext context) =>
            await ShopProcurementEndpoints.ExecuteAsync(context, repository,
                (db, _, ct) => ShopInventory.GetWarehousesAsync(db, ct), readRoles: ["Owner"]));
        group.MapGet("/products/{id:long}/purchase-readiness", (HttpContext context, long id) =>
            ShopProcurementEndpoints.ExecuteAsync(context, repository,
                (db, _, ct) => ShopProductMetadata.ReadPurchaseReadinessAsync(db, id, ct),
                readRoles: ["Owner", "Purchaser", "Warehouse", "Viewer"]));
        group.MapGet("/products/{id:long}/purchase-details", (HttpContext context, long id) =>
            ShopProcurementEndpoints.ExecuteAsync(context, repository,
                (db, _, ct) => ShopProductMetadata.ReadPurchaseDetailsAsync(db, id, ct),
                readRoles: ["Owner"]));
        return group;

        void MapReport<T>(string name,
            Func<NpgsqlConnection, ShopInventoryReports.Filter, CancellationToken, Task<ShopInventoryReportPage<T>>> report) =>
            group.MapGet("/reports/inventory/" + name, async Task<IResult> (HttpContext context) =>
                await ShopProcurementEndpoints.ExecuteAsync(context, repository, (db, _, ct) =>
                    report(db, Filter(context.Request.Query, name), ct)));
    }

    private static async Task<IResult> ExportExpiryAsync(HttpContext context, NpgsqlConnection db, CancellationToken ct)
    {
        var format = OptionalText(context.Request.Query, "format");
        var mediaType = format switch
        {
            "csv" => "text/csv; charset=utf-8",
            "xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            _ => throw ShopProcurement.Invalid("临期报表支持 CSV 和 XLSX。")
        };
        var filter = Filter(context.Request.Query, "expiry") with { PageIndex = 0, PageSize = ShopReportExport.MaximumRows };
        var report = await ShopInventoryReports.ExpiryAsync(db, filter, ct);
        if (report.HasMore)
            ShopReportExport.CheckRowCount(ShopReportExport.MaximumRows + 1);
        var now = DateTimeOffset.UtcNow;
        var document = new ReportDocument("库存临期（FIFO 估算）", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            now, ["商品", "仓库", "批次", "生产日期", "到期日期", "估算剩余量", "单位成本", "零售价值", "剩余天数", "级别"],
            report.Data.Count, report.Data.Select(row => new object?[] { row.ProductName, row.WarehouseName, row.BatchNo,
                row.ProductionDate, row.ExpiryDate, row.RemainingQuantity, row.UnitCost, row.RetailValue,
                row.DaysToExpiry.ToString(CultureInfo.InvariantCulture), row.Level }), []);
        var file = new MemoryStream();
        try
        {
            if (format == "csv")
                await CsvReportWriter.WriteAsync(file, document, ct);
            else
                XlsxReportWriter.Write(file, document, ct);
            file.Position = 0;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Export-Rows"] = document.RowCount.ToString(CultureInfo.InvariantCulture);
            return Results.File(file, mediaType, FormattableString.Invariant($"eshop-expiry-{now:yyyyMMddHHmm}.{format}"));
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    private static Task<IResult> WriteAsync<T>(HttpContext context, Func<HttpContext, ShopOperationsRepository> repository,
        Func<NpgsqlConnection, Guid, CancellationToken, Task<T>> operation) =>
        ShopProcurementEndpoints.ExecuteAsync(context, repository, async (db, actor, ct) =>
        {
            try
            {
                return await operation(db, actor, ct);
            }
            catch (PostgresException error) when (error.SqlState == "P0001" &&
                error.MessageText is "insufficient_stock" or "duplicate_request" or "transfer_mismatch")
            {
                throw error.MessageText switch
                {
                    "insufficient_stock" => new ShopOperationException("可用库存不足。", 409, "insufficient_stock"),
                    "duplicate_request" => ShopProcurement.Duplicate(),
                    _ => new ShopOperationException("调拨入库与出库台账不一致。", 409, "transfer_mismatch")
                };
            }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.NumericValueOutOfRange)
            {
                throw new ShopOperationException("库存数量或金额超出允许范围。", 409, "inventory_conflict");
            }
        }, "Warehouse");

    private static string Key(HttpContext context) => ShopProcurementEndpoints.Key(context)
        ?? throw ShopProcurement.Invalid("请提供 Idempotency-Key。");

    private static ShopInventoryReports.Filter Filter(IQueryCollection query, string report)
    {
        var from = report is "stock-summary" or "movement" ? Timestamp(query, "from") : null;
        var to = report == "age" ? Timestamp(query, "asOf") : report == "low-stock" ? null : Timestamp(query, "to");
        var warehouse = ShopProcurementEndpoints.QueryNumber<long>(query, "warehouseId");
        var product = ShopProcurementEndpoints.QueryNumber<long>(query, "productId");
        var page = ShopProcurementEndpoints.QueryNumber<int>(query, "pageIndex") ??
            (report == "expiry" ? ShopProcurementEndpoints.QueryNumber<int>(query, "page") : null) ?? 0;
        var size = ShopProcurementEndpoints.QueryNumber<int>(query, "pageSize") ?? 20;
        var source = report == "movement" ? OptionalText(query, "sourceType") : null;
        var age = report == "age" ? OptionalText(query, "ageBucket") : null;
        var days = report == "expiry" ? ShopProcurementEndpoints.QueryNumber<int>(query, "days") ?? 30 : 30;
        if (from >= to || warehouse is <= 0 || product is <= 0 || page < 0 || size is < 1 or > 100 ||
            days is < 0 or > 3650 || source?.Length > 30 || age is not (null or "0-30" or "31-60" or "61-90" or "91+"))
            throw ShopProcurement.Invalid("库存报表筛选或分页参数无效。");
        return new(from, to, warehouse, product, source, age, page, size, days);
    }

    private static DateTime? Timestamp(IQueryCollection query, string name)
    {
        var value = OptionalText(query, name);
        if (value is null)
            return null;
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var timestamp) ||
            timestamp.UtcDateTime == DateTime.MinValue || timestamp.UtcDateTime == DateTime.MaxValue)
            throw ShopProcurement.Invalid($"查询参数 {name} 不是有效日期或时间。");
        return timestamp.UtcDateTime;
    }

    private static string? OptionalText(IQueryCollection query, string name)
    {
        if (!query.TryGetValue(name, out var values))
            return null;
        if (values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
            throw ShopProcurement.Invalid($"查询参数 {name} 无效。");
        return values[0]!.Trim();
    }
}

