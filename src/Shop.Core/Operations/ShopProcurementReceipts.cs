using System.Globalization;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopProcurementReceipts
{
    private const decimal Limit = 100_000_000_000_000m;

    internal static async Task<ShopGoodsReceipt> CreateAsync(NpgsqlConnection db, long orderId, Guid actor,
        ShopGoodsReceiptCreateRequest input, CancellationToken ct)
    {
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        var lines = Validate(input);
        var requestedDate = input.ReceivedOnUtc?.UtcDateTime;
        var request = ShopProcurement.Request<ShopGoodsReceipt>.Create("GoodsReceiptCreate",
            input.GoodsReceiptKey.ToString("D"), new
            {
                orderId, requestedDate,
                Lines = lines.Select(FingerprintLine)
            });
        if (await request.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        if (await db.ExecuteScalarAsync<bool>(Cmd(
            "SELECT EXISTS(SELECT 1 FROM dbo.GoodsReceipt WHERE GoodsReceiptKey=@key)",
            new { key = input.GoodsReceiptKey }, tx, ct)))
            throw ShopProcurement.Duplicate();

        var order = await LockOrderAsync(db, tx, orderId, ct);
        EnsureReceivable(order.Status);
        var orderLines = await LockOrderLinesAsync(db, tx, orderId, ct);
        var calculated = Calculate(orderLines, lines);
        await EnsureWarehouseAsync(db, tx, order.WarehouseId, ct);

        var received = requestedDate ?? await db.ExecuteScalarAsync<DateTime>(Cmd(
            "SELECT CURRENT_TIMESTAMP", new { }, tx, ct));
        var products = (await db.QueryAsync<ProductExpiry>(Cmd("""
            SELECT Id::bigint Id,IsPerishable,ShelfLifeDays FROM dbo.Product
            WHERE Id=ANY(@ids) AND NOT Deleted ORDER BY Id FOR SHARE
            """, new { ids = calculated.Select(line => line.ProductId).ToArray() }, tx, ct))).ToDictionary(product => product.Id);
        var overrides = new List<ExpiryOverride>();
        for (var index = 0; index < lines.Length; index++)
        {
            if (!products.TryGetValue(calculated[index].ProductId, out var product))
                throw new ShopOperationException("收货单包含已删除的商品。", 409, "product_unavailable");
            lines[index] = NormalizeExpiry(lines[index], product, received, overrides);
        }
        var period = received.ToString("yyyyMM", CultureInfo.InvariantCulture);
        var number = await db.ExecuteScalarAsync<int>(Cmd("""
            INSERT INTO dbo.DocumentSequence AS sequence(DocType,Period,NextNumber) VALUES ('GR',@period,2)
            ON CONFLICT(DocType,Period) DO UPDATE SET NextNumber=sequence.NextNumber+1
            RETURNING NextNumber-1
            """, new { period }, tx, ct));
        var totals = Totals(calculated);
        var id = await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
            INSERT INTO dbo.GoodsReceipt(GoodsReceiptKey,ReceiptNumber,PurchaseOrderId,SupplierId,WarehouseId,
                                         ReceivedOnUtc,Subtotal,TaxAmount,TotalAmount,CreatedBy)
            VALUES(@key,@number,@orderId,@SupplierId,@WarehouseId,@received,@Subtotal,@Tax,@Total,@actor)
            ON CONFLICT(GoodsReceiptKey) DO NOTHING RETURNING Id
            """, new { key = input.GoodsReceiptKey, number = "GR" + period + number.ToString("D4", CultureInfo.InvariantCulture),
                orderId, order.SupplierId, order.WarehouseId, received, totals.Subtotal, totals.Tax, totals.Total, actor },
            tx, ct)) ?? throw ShopProcurement.Duplicate();

        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.GoodsReceiptLine(GoodsReceiptId,PurchaseOrderLineId,ProductId,Quantity,UnitCost,
                                            TaxRate,TaxAmount,LineAmount,BatchNo,ProductionDate,ExpiryDate,ShelfLifeDays)
            VALUES(@id,@PurchaseOrderLineId,@ProductId,@Quantity,@UnitCost,@TaxRate,@Tax,@Gross,@BatchNo,
                   CAST(@production AS date),CAST(@expiry AS date),@ShelfLifeDays)
            """, calculated.Select((line, index) => new
            {
                id, lines[index].PurchaseOrderLineId, line.ProductId, lines[index].Quantity, line.UnitCost, line.TaxRate,
                line.Tax, line.Gross, lines[index].BatchNo, production = Iso(lines[index].ProductionDate),
                expiry = Iso(lines[index].ExpiryDate), lines[index].ShelfLifeDays
            }), tx, ct));

        var result = await ReadAsync(db, tx, id, order.Status, order.RowVersion, null, ct);
        if (overrides.Count != 0)
            await ShopAuditWriter.WriteAsync(db, tx, "GoodsReceipt", result.GoodsReceiptKey,
                "OverrideExpiry", actor, null, overrides, ct);
        await FinishAsync(db, tx, result, actor, "Create", null, request, ct);
        return result;
    }

    internal static async Task<ShopGoodsReceipt> PostAsync(NpgsqlConnection db, long id, Guid actor, string key,
        CancellationToken ct)
    {
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        var request = ShopProcurement.Request<ShopGoodsReceipt>.Create("GoodsReceiptPost", key, new { id });
        if (await request.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        // Locate the parent without locking the receipt ahead of the purchase order and its lines.
        var orderId = await db.QuerySingleOrDefaultAsync<long?>(Cmd(
            "SELECT PurchaseOrderId FROM dbo.GoodsReceipt WHERE Id=@id", new { id }, tx, ct))
            ?? throw Missing("收货单不存在。");
        var order = await LockOrderAsync(db, tx, orderId, ct);
        var orderLines = await LockOrderLinesAsync(db, tx, orderId, ct);
        var receipt = await ReadHeaderAsync(db, tx, id, ct, locked: true);
        if (receipt.Status != 0)
            throw new ShopOperationException("只有草稿收货单可以过账。", 409, "invalid_status");
        EnsureReceivable(order.Status);
        var lines = await ReadLinesAsync(db, tx, id, ct, locked: true);
        if (lines.Length == 0 || receipt.PurchaseOrderId != orderId || receipt.SupplierId != order.SupplierId ||
            receipt.WarehouseId != order.WarehouseId)
            throw new ShopOperationException("收货单与采购单不一致。", 409, "invalid_state");
        var calculated = Calculate(orderLines, lines.Select(line => new ShopGoodsReceiptLineInput(
            line.PurchaseOrderLineId, line.Quantity)).ToArray());
        var totals = Totals(calculated);

        var terms = await db.QuerySingleAsync<int>(Cmd(
            "SELECT PaymentTermsDays FROM dbo.CatalogSupplier WHERE Id=@SupplierId FOR SHARE",
            new { order.SupplierId }, tx, ct));
        await EnsureWarehouseAsync(db, tx, order.WarehouseId, ct);

        var productIds = calculated.Select(line => line.ProductId).ToArray();
        // Share the product lock order with other stock writers and reject products deleted since approval.
        var products = (await db.QueryAsync<ProductExpiry>(Cmd("""
            SELECT Id::bigint Id,IsPerishable,ShelfLifeDays FROM dbo.Product WHERE Id=ANY(@productIds) AND NOT Deleted ORDER BY Id FOR UPDATE
            """, new { productIds }, tx, ct))).ToDictionary(product => product.Id);
        if (products.Count != productIds.Length)
            throw new ShopOperationException("收货单包含已删除的商品。", 409, "product_unavailable");

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            var amount = calculated[index];
            if (line.ProductId != amount.ProductId)
                throw new ShopOperationException("收货商品与采购行不一致。", 409, "invalid_state");
            if (products[line.ProductId].IsPerishable)
                CheckExpiry(Date(line.ProductionDate), Date(line.ExpiryDate), receipt.ReceivedOnUtc, required: true);
            await db.ExecuteAsync(Cmd("""
                SELECT * FROM dbo.inventory_post(@ProductId,@WarehouseId,@Quantity,@UnitCost,'PurchaseReceipt',
                                                  @GoodsReceiptKey,@LineKey,@postingKey,@actor,NULL)
                """, new { line.ProductId, receipt.WarehouseId, line.Quantity, amount.UnitCost, receipt.GoodsReceiptKey,
                    line.LineKey, postingKey = $"PurchaseReceipt:{receipt.GoodsReceiptKey:D}:{line.LineKey:D}", actor }, tx, ct));
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.GoodsReceiptLine SET UnitCost=@UnitCost,TaxRate=@TaxRate,TaxAmount=@Tax,LineAmount=@Gross
                WHERE Id=@Id;
                UPDATE dbo.PurchaseOrderLine SET ReceivedQuantity=ReceivedQuantity+@Quantity WHERE Id=@PurchaseOrderLineId;
                """, new { line.Id, amount.UnitCost, amount.TaxRate, amount.Tax, amount.Gross, line.Quantity,
                    line.PurchaseOrderLineId }, tx, ct));
        }

        var status = await db.ExecuteScalarAsync<int>(Cmd("""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.PurchaseOrderLine
                WHERE PurchaseOrderId=@orderId AND ReceivedQuantity < Quantity) THEN 3 ELSE 4 END
            """, new { orderId }, tx, ct));
        var version = await db.QuerySingleAsync<long>(Cmd("""
            UPDATE dbo.PurchaseOrder SET Status=@status,RowVersion=RowVersion+1,UpdatedOnUtc=CURRENT_TIMESTAMP
            WHERE Id=@orderId AND RowVersion=@RowVersion RETURNING RowVersion
            """, new { orderId, status, order.RowVersion }, tx, ct));
        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.GoodsReceipt SET Status=1,Subtotal=@Subtotal,TaxAmount=@Tax,TotalAmount=@Total WHERE Id=@id
            """, new { id, totals.Subtotal, totals.Tax, totals.Total }, tx, ct));
        var dueDate = DateOnly.FromDateTime(receipt.ReceivedOnUtc).AddDays(terms);
        var payableKey = await db.QuerySingleAsync<Guid>(Cmd("""
            INSERT INTO dbo.AccountsPayable(SourceType,SourceId,SupplierId,Amount,DueDate)
            VALUES('GoodsReceipt',@GoodsReceiptKey,@SupplierId,@Total,CAST(@dueDate AS date)) RETURNING PayableKey
            """, new { receipt.GoodsReceiptKey, receipt.SupplierId, totals.Total, dueDate = Iso(dueDate) }, tx, ct));

        var result = await ReadAsync(db, tx, id, status, version,
            new ShopGoodsReceiptPayable(payableKey, "CNY", totals.Total, 0, dueDate, 0), ct);
        await ShopPostingRules.PurchaseAsync(db, tx, actor, "GoodsReceipt", receipt.GoodsReceiptKey,
            receipt.ReceivedOnUtc, receipt.SupplierId, totals.Total, totals.Tax, ct);
        await FinishAsync(db, tx, result, actor, "Post", new { receipt.Status, PurchaseOrderStatus = order.Status,
            PurchaseOrderRowVersion = order.RowVersion }, request, ct);
        return result;
    }

    private static ShopGoodsReceiptLineInput[] Validate(ShopGoodsReceiptCreateRequest input)
    {
        if (input.GoodsReceiptKey == Guid.Empty || input.Lines is not { Length: > 0 })
            throw ShopProcurement.Invalid("请提供收货单键和收货明细。");
        if (input.ReceivedOnUtc is { } date &&
            (date.UtcDateTime == DateTime.MinValue || DateOnly.FromDateTime(date.UtcDateTime) > DateOnly.MaxValue.AddDays(-365)))
            throw ShopProcurement.Invalid("收货时间超出允许范围。");
        var seen = new HashSet<long>();
        return input.Lines.Select(line =>
        {
            if (line is null || line.PurchaseOrderLineId <= 0 || !seen.Add(line.PurchaseOrderLineId) ||
                line.Quantity <= 0 || line.Quantity >= Limit || Round(line.Quantity) != line.Quantity ||
                line.ExpiryDate < line.ProductionDate || line.ShelfLifeDays is < 1 or > 3650)
                throw ShopProcurement.Invalid("采购行、收货数量或批次日期无效，数量最多支持 4 位小数。");
            var batch = line.BatchNo?.Trim();
            if (batch?.Length > 80 || batch?.Contains('\0') == true)
                throw ShopProcurement.Invalid("批次编号无效或超过 80 个字符。");
            return line with { BatchNo = string.IsNullOrEmpty(batch) ? null : batch };
        }).ToArray();
    }

    private static object FingerprintLine(ShopGoodsReceiptLineInput line)
    {
        var quantity = line.Quantity.ToString("G29", CultureInfo.InvariantCulture);
        if (line.ShelfLifeDays is null)
            return new { line.PurchaseOrderLineId, Quantity = quantity, line.BatchNo, line.ProductionDate, line.ExpiryDate };
        return new { line.PurchaseOrderLineId, Quantity = quantity, line.BatchNo, line.ProductionDate, line.ExpiryDate, line.ShelfLifeDays };
    }

    private static ShopGoodsReceiptLineInput NormalizeExpiry(ShopGoodsReceiptLineInput line, ProductExpiry product,
        DateTime received, List<ExpiryOverride> overrides)
    {
        var shelfLife = line.ShelfLifeDays ?? (product.IsPerishable && line.ProductionDate.HasValue ? product.ShelfLifeDays : null);
        DateOnly? calculated = null;
        if (shelfLife is int days && line.ProductionDate is DateOnly production)
        {
            if (production > DateOnly.MaxValue.AddDays(-days))
                throw ShopProcurement.Invalid("计算出的有效期超出允许范围。");
            calculated = production.AddDays(days);
        }
        var expiry = line.ExpiryDate ?? calculated;
        CheckExpiry(line.ProductionDate, expiry, received, product.IsPerishable);
        if (line.ExpiryDate is DateOnly manual && calculated is DateOnly automatic && manual != automatic)
            overrides.Add(new(line.PurchaseOrderLineId, automatic, manual));
        return line with { ExpiryDate = expiry, ShelfLifeDays = shelfLife };
    }

    private static readonly TimeZoneInfo ReceiptTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    private static void CheckExpiry(DateOnly? production, DateOnly? expiry, DateTime received, bool required)
    {
        if (required && expiry is null)
            throw new ShopOperationException("生鲜商品必须填写有效期。", 400, "expiry_required");
        if (production > expiry)
            throw ShopProcurement.Invalid("生产日期不能晚于有效期。");
        var receivedDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(received, ReceiptTimeZone));
        if (expiry < receivedDate)
            throw new ShopOperationException("已过期商品不能收货。", 400, "expired_receipt");
        if (expiry == receivedDate)
            throw new ShopOperationException("距到期不足一天，不能收货。", 400, "expiry_too_near");
    }

    private sealed record ProductExpiry(long Id, bool IsPerishable, int? ShelfLifeDays);
    private sealed record ExpiryOverride(long PurchaseOrderLineId, DateOnly CalculatedExpiryDate, DateOnly ExpiryDate);

    private static Calculated[] Calculate(Dictionary<long, OrderLine> orderLines, ShopGoodsReceiptLineInput[] input) =>
        input.Select(line =>
        {
            if (!orderLines.TryGetValue(line.PurchaseOrderLineId, out var orderLine))
                throw ShopProcurement.Invalid("收货明细包含不属于该采购单的采购行。");
            if (line.Quantity > orderLine.Quantity - orderLine.ReceivedQuantity)
                throw new ShopOperationException("收货数量超过采购行的剩余数量。", 409, "over_receipt");

            // Allocate against cumulative receipts so the final receipt consumes the original rounding tail.
            var (gross, tax) = AllocateAmounts(orderLine.LineAmount, orderLine.TaxAmount, orderLine.Quantity,
                orderLine.ReceivedQuantity, orderLine.ReceivedQuantity + line.Quantity);
            var unitCost = Round((gross - tax) / line.Quantity);
            if (unitCost >= Limit || Round(unitCost * line.Quantity) >= Limit)
                throw ShopProcurement.Invalid("收货库存成本超出允许范围。");
            return new Calculated(orderLine.ProductId, orderLine.TaxRate, gross, tax, unitCost);
        }).ToArray();

    internal static (decimal Gross, decimal Tax) AllocateAmounts(decimal gross, decimal tax, decimal quantity,
        decimal previous, decimal cumulative)
    {
        var previousGross = Round(gross * previous / quantity);
        var cumulativeGross = Round(gross * cumulative / quantity);
        var allocatedTax = gross == 0 ? 0 : Round(tax * cumulativeGross / gross) - Round(tax * previousGross / gross);
        return (cumulativeGross - previousGross, allocatedTax);
    }

    private static (decimal Subtotal, decimal Tax, decimal Total) Totals(Calculated[] lines)
    {
        var gross = lines.Sum(line => line.Gross);
        var tax = lines.Sum(line => line.Tax);
        return (gross - tax, tax, gross);
    }

    internal static async Task<ShopGoodsReceipt> GetAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<ReceiptDetail>(Cmd("""
            SELECT g.GoodsReceiptKey,p.Status::int Status,p.RowVersion
            FROM dbo.GoodsReceipt g JOIN dbo.PurchaseOrder p ON p.Id=g.PurchaseOrderId WHERE g.Id=@id
            """, new { id }, tx, ct)) ?? throw Missing("收货单不存在。");
        var payable = await ShopPurchasingWorkspace.ReadPayableAsync(db, tx, "GoodsReceipt", row.GoodsReceiptKey, ct);
        return await ReadAsync(db, tx, id, row.Status, row.RowVersion, payable, ct);
    }

    private sealed record ReceiptDetail(Guid GoodsReceiptKey, int Status, long RowVersion);

    private static async Task<ShopGoodsReceipt> ReadAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        int orderStatus, long orderVersion, ShopGoodsReceiptPayable? payable, CancellationToken ct)
    {
        var row = await ReadHeaderAsync(db, tx, id, ct);
        var lines = await ReadLinesAsync(db, tx, id, ct);
        return new ShopGoodsReceipt(id, row.GoodsReceiptKey, row.ReceiptNumber, row.PurchaseOrderId,
            row.SupplierId, row.WarehouseId, row.Status, row.ReceivedOnUtc, row.Subtotal, row.TaxAmount, row.TotalAmount,
            row.CreatedBy, row.CreatedOnUtc, orderStatus, orderVersion, lines.Select(line => line.ToDto()).ToArray(), payable);
    }

    private static async Task FinishAsync(NpgsqlConnection db, NpgsqlTransaction tx, ShopGoodsReceipt result,
        Guid actor, string action, object? before, ShopProcurement.Request<ShopGoodsReceipt> request, CancellationToken ct)
    {
        await ShopAuditWriter.WriteAsync(db, tx, "GoodsReceipt", result.GoodsReceiptKey, action, actor, before,
            new { result.ReceiptNumber, result.PurchaseOrderId, result.Status, result.PurchaseOrderStatus,
                result.PurchaseOrderRowVersion, result.Subtotal, result.TaxAmount, result.TotalAmount,
                PayableKey = result.Payable?.PayableKey }, ct);
        await request.SaveAsync(db, tx, result, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task<Order> LockOrderAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<Order>(Cmd("""
            SELECT SupplierId,WarehouseId,Status::int Status,RowVersion FROM dbo.PurchaseOrder WHERE Id=@id FOR UPDATE
            """, new { id }, tx, ct)) ?? throw Missing("采购单不存在。");

    private static async Task<Dictionary<long, OrderLine>> LockOrderLinesAsync(NpgsqlConnection db,
        NpgsqlTransaction tx, long id, CancellationToken ct) =>
        (await db.QueryAsync<OrderLine>(Cmd("""
            SELECT Id,ProductId,Quantity,ReceivedQuantity,TaxRate,TaxAmount,LineAmount
            FROM dbo.PurchaseOrderLine WHERE PurchaseOrderId=@id ORDER BY Id FOR UPDATE
            """, new { id }, tx, ct))).ToDictionary(line => line.Id);

    private static Task<Receipt> ReadHeaderAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        CancellationToken ct, bool locked = false) => db.QuerySingleAsync<Receipt>(Cmd("""
            SELECT GoodsReceiptKey,ReceiptNumber,PurchaseOrderId,SupplierId,WarehouseId,Status::int Status,
                   ReceivedOnUtc,Subtotal,TaxAmount,TotalAmount,CreatedBy,CreatedOnUtc
            FROM dbo.GoodsReceipt WHERE Id=@id
            """ + (locked ? " FOR UPDATE" : ""), new { id }, tx, ct));

    private static async Task<ReceiptLine[]> ReadLinesAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        CancellationToken ct, bool locked = false) => (await db.QueryAsync<ReceiptLine>(Cmd("""
            SELECT Id,LineKey,PurchaseOrderLineId,ProductId,Quantity,UnitCost,TaxRate,TaxAmount,LineAmount,BatchNo,
                   to_char(ProductionDate,'YYYY-MM-DD') ProductionDate,to_char(ExpiryDate,'YYYY-MM-DD') ExpiryDate,ShelfLifeDays
            FROM dbo.GoodsReceiptLine WHERE GoodsReceiptId=@id ORDER BY Id
            """ + (locked ? " FOR UPDATE" : ""), new { id }, tx, ct))).ToArray();

    internal static async Task EnsureWarehouseAsync(NpgsqlConnection db, NpgsqlTransaction tx, long warehouseId,
        CancellationToken ct)
    {
        if (!await db.QuerySingleAsync<bool>(Cmd(
            "SELECT IsActive FROM dbo.Warehouse WHERE Id=@warehouseId FOR SHARE", new { warehouseId }, tx, ct)))
            throw new ShopOperationException("仓库已停用。", 409, "warehouse_inactive");
    }

    private static void EnsureReceivable(int status)
    {
        if (status is not (2 or 3))
            throw new ShopOperationException("采购单当前状态不允许收货。", 409, "invalid_status");
    }

    private static ShopOperationException Missing(string message) => new(message, 404, "not_found");
    private static CommandDefinition Cmd(string sql, object args, NpgsqlTransaction tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);
    private static decimal Round(decimal value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);
    private static string? Iso(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateOnly? Date(string? value) => value is null ? null :
        DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed record Order(long SupplierId, long WarehouseId, int Status, long RowVersion);
    private sealed record OrderLine(long Id, long ProductId, decimal Quantity, decimal ReceivedQuantity,
        decimal TaxRate, decimal TaxAmount, decimal LineAmount);
    private sealed record Calculated(long ProductId, decimal TaxRate, decimal Gross, decimal Tax, decimal UnitCost);
    private sealed record Receipt(Guid GoodsReceiptKey, string ReceiptNumber, long PurchaseOrderId,
        long SupplierId, long WarehouseId, int Status, DateTime ReceivedOnUtc, decimal Subtotal,
        decimal TaxAmount, decimal TotalAmount, Guid CreatedBy, DateTime CreatedOnUtc);
    private sealed record ReceiptLine(long Id, Guid LineKey, long PurchaseOrderLineId, long ProductId,
        decimal Quantity, decimal UnitCost, decimal TaxRate, decimal TaxAmount, decimal LineAmount,
        string? BatchNo, string? ProductionDate, string? ExpiryDate, int? ShelfLifeDays)
    {
        public ShopGoodsReceiptLine ToDto() => new(Id, LineKey, PurchaseOrderLineId, ProductId, Quantity,
            UnitCost, TaxRate, TaxAmount, LineAmount, BatchNo, Date(ProductionDate), Date(ExpiryDate), ShelfLifeDays);
    }
}

