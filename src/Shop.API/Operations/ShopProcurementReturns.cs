using System.Globalization;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopProcurementReturns
{
    private const decimal AmountLimit = 100_000_000_000_000m;

    internal static async Task<ShopPurchaseReturn> CreateAsync(NpgsqlConnection db, long receiptId, Guid actor,
        ShopPurchaseReturnCreateRequest input, CancellationToken ct)
    {
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        var lines = Validate(input);
        var requestedDate = input.ReturnedOnUtc?.UtcDateTime;
        var request = ShopProcurement.Request<ShopPurchaseReturn>.Create("PurchaseReturnCreate",
            input.PurchaseReturnKey.ToString("D"), new
            {
                receiptId, requestedDate, input.SupplierId,
                Lines = lines.Select(line => new { line.GoodsReceiptLineId,
                    Quantity = line.Quantity.ToString("G29", CultureInfo.InvariantCulture) })
            });
        if (await request.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        if (await db.ExecuteScalarAsync<bool>(Cmd("SELECT EXISTS(SELECT 1 FROM dbo.PurchaseReturn WHERE PurchaseReturnKey=@key)",
            new { key = input.PurchaseReturnKey }, tx, ct)))
            throw ShopProcurement.Duplicate();

        var receipt = await LockReceiptAsync(db, tx, receiptId, ct);
        if (input.SupplierId is { } supplier && supplier != receipt.SupplierId)
            throw new ShopOperationException("退货供应商与原收货单不一致。", 409, "supplier_mismatch");
        var originalLines = await LockReceiptLinesAsync(db, tx, receiptId, ct);
        var amounts = Calculate(originalLines, lines);
        await ShopProcurementReceipts.EnsureWarehouseAsync(db, tx, receipt.WarehouseId, ct);

        var returned = requestedDate ?? await db.ExecuteScalarAsync<DateTime>(Cmd("SELECT CURRENT_TIMESTAMP", new { }, tx, ct));
        var period = returned.ToString("yyyyMM", CultureInfo.InvariantCulture);
        var number = await db.ExecuteScalarAsync<int>(Cmd("""
            INSERT INTO dbo.DocumentSequence AS sequence(DocType,Period,NextNumber) VALUES ('PR',@period,2)
            ON CONFLICT(DocType,Period) DO UPDATE SET NextNumber=sequence.NextNumber+1
            RETURNING NextNumber-1
            """, new { period }, tx, ct));
        var totals = Totals(amounts);
        var id = await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
            INSERT INTO dbo.PurchaseReturn(PurchaseReturnKey,ReturnNumber,GoodsReceiptId,SupplierId,WarehouseId,
                                           ReturnedOnUtc,Subtotal,TaxAmount,TotalAmount,CreatedBy)
            VALUES(@key,@number,@receiptId,@SupplierId,@WarehouseId,@returned,@Subtotal,@Tax,@Total,@actor)
            ON CONFLICT(PurchaseReturnKey) DO NOTHING RETURNING Id
            """, new { key = input.PurchaseReturnKey, number = "PR" + period + number.ToString("D4", CultureInfo.InvariantCulture),
                receiptId, receipt.SupplierId, receipt.WarehouseId, returned, totals.Subtotal, totals.Tax, totals.Total, actor },
            tx, ct)) ?? throw ShopProcurement.Duplicate();

        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.PurchaseReturnLine(PurchaseReturnId,GoodsReceiptLineId,ProductId,Quantity,UnitCost,TaxAmount,LineAmount)
            VALUES(@id,@GoodsReceiptLineId,@ProductId,@Quantity,@UnitCost,@Tax,@Gross)
            """, amounts.Select(line => new { id, line.GoodsReceiptLineId, line.ProductId, line.Quantity,
                line.UnitCost, line.Tax, line.Gross }), tx, ct));
        var result = await ReadAsync(db, tx, id, null, null, ct);
        await FinishAsync(db, tx, result, actor, "Create", null, request, ct);
        return result;
    }

    internal static async Task<ShopPurchaseReturn> PostAsync(NpgsqlConnection db, long id, Guid actor, string key,
        CancellationToken ct)
    {
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        var request = ShopProcurement.Request<ShopPurchaseReturn>.Create("PurchaseReturnPost", key, new { id });
        if (await request.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        var receiptId = await db.QuerySingleOrDefaultAsync<long?>(Cmd(
            "SELECT GoodsReceiptId FROM dbo.PurchaseReturn WHERE Id=@id", new { id }, tx, ct))
            ?? throw Missing("采购退货单不存在。");
        var receipt = await LockReceiptAsync(db, tx, receiptId, ct);
        var originalLines = await LockReceiptLinesAsync(db, tx, receiptId, ct);
        var draft = await ReadHeaderAsync(db, tx, id, ct, locked: true);
        if (draft.Status != 0)
            throw InvalidStatus("只有草稿采购退货单可以过账。");
        var lines = await ReadLinesAsync(db, tx, id, ct, locked: true);
        if (lines.Length == 0 || draft.GoodsReceiptId != receiptId || draft.SupplierId != receipt.SupplierId ||
            draft.WarehouseId != receipt.WarehouseId)
            throw new ShopOperationException("采购退货单与原收货单不一致。", 409, "invalid_state");
        var amounts = Calculate(originalLines, lines.Select(line => new ShopPurchaseReturnLineInput(
            line.GoodsReceiptLineId, line.Quantity)).ToArray());
        var totals = Totals(amounts);
        var terms = await db.QuerySingleAsync<int>(Cmd(
            "SELECT PaymentTermsDays FROM dbo.CatalogSupplier WHERE Id=@SupplierId FOR SHARE", new { receipt.SupplierId }, tx, ct));
        await ShopProcurementReceipts.EnsureWarehouseAsync(db, tx, receipt.WarehouseId, ct);

        var originalPayable = await db.QuerySingleOrDefaultAsync<Guid?>(Cmd("""
            SELECT PayableKey FROM dbo.AccountsPayable WHERE SourceType='GoodsReceipt' AND SourceId=@GoodsReceiptKey
                AND SupplierId=@SupplierId
            """, new { receipt.GoodsReceiptKey, receipt.SupplierId }, tx, ct))
            ?? throw new ShopOperationException("找不到原收货暂估应付。", 409, "original_payable_missing");

        // The receipt lock serializes cumulative returns. Acquire product locks in global product order.
        foreach (var index in Enumerable.Range(0, lines.Length).OrderBy(index => lines[index].ProductId))
        {
            var line = lines[index];
            var amount = amounts[index];
            if (line.ProductId != amount.ProductId)
                throw new ShopOperationException("退货商品与原收货行不一致。", 409, "invalid_state");
            await db.ExecuteAsync(Cmd("""
                SELECT * FROM dbo.inventory_post(@ProductId,@WarehouseId,@quantity,@UnitCost,'PurchaseReturn',
                    @PurchaseReturnKey,@LineKey,@postingKey,@actor,NULL,@InventoryAmount)
                """, new { line.ProductId, receipt.WarehouseId, quantity = -line.Quantity, amount.UnitCost,
                    draft.PurchaseReturnKey, line.LineKey, postingKey = $"PurchaseReturn:{draft.PurchaseReturnKey:D}:{line.LineKey:D}",
                    actor, amount.InventoryAmount }, tx, ct));
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.PurchaseReturnLine SET UnitCost=@UnitCost,TaxAmount=@Tax,LineAmount=@Gross WHERE Id=@Id
                """, new { line.Id, amount.UnitCost, amount.Tax, amount.Gross }, tx, ct));
        }

        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.PurchaseReturn SET Status=1,Subtotal=@Subtotal,TaxAmount=@Tax,TotalAmount=@Total WHERE Id=@id
            """, new { id, totals.Subtotal, totals.Tax, totals.Total }, tx, ct));
        var dueDate = DateOnly.FromDateTime(draft.ReturnedOnUtc).AddDays(terms);
        var payableKey = await db.QuerySingleAsync<Guid>(Cmd("""
            INSERT INTO dbo.AccountsPayable(SourceType,SourceId,SupplierId,Amount,DueDate)
            VALUES('PurchaseReturn',@PurchaseReturnKey,@SupplierId,@amount,CAST(@dueDate AS date)) RETURNING PayableKey
            """, new { draft.PurchaseReturnKey, receipt.SupplierId, amount = -totals.Total,
                dueDate = dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }, tx, ct));

        await ShopPostingRules.PurchaseAsync(db, tx, actor, "PurchaseReturn", draft.PurchaseReturnKey,
            draft.ReturnedOnUtc, receipt.SupplierId, totals.Total, totals.Tax, ct);
        var result = await ReadAsync(db, tx, id, originalPayable,
            new ShopGoodsReceiptPayable(payableKey, "CNY", -totals.Total, 0, dueDate, 0), ct);
        await FinishAsync(db, tx, result, actor, "Post", new { draft.Status }, request, ct);
        return result;
    }

    private static ShopPurchaseReturnLineInput[] Validate(ShopPurchaseReturnCreateRequest input)
    {
        if (input.PurchaseReturnKey == Guid.Empty || input.Lines is not { Length: > 0 } || input.SupplierId is <= 0)
            throw ShopProcurement.Invalid("请提供有效的采购退货单键、供应商和退货明细。");
        if (input.ReturnedOnUtc is { } date && (date.UtcDateTime == DateTime.MinValue ||
            DateOnly.FromDateTime(date.UtcDateTime) > DateOnly.MaxValue.AddDays(-365)))
            throw ShopProcurement.Invalid("退货时间超出允许范围。");

        var seen = new HashSet<long>();
        foreach (var line in input.Lines)
        {
            if (line is null || line.GoodsReceiptLineId <= 0 || !seen.Add(line.GoodsReceiptLineId) ||
                line.Quantity <= 0 || line.Quantity >= AmountLimit || Round(line.Quantity) != line.Quantity)
                throw ShopProcurement.Invalid("收货行或退货数量无效，数量最多支持 4 位小数。");
        }
        return input.Lines;
    }

    private static Amount[] Calculate(Dictionary<long, ReceiptLine> originals, ShopPurchaseReturnLineInput[] input) =>
        input.Select(line =>
        {
            if (!originals.TryGetValue(line.GoodsReceiptLineId, out var original))
                throw new ShopOperationException("退货明细不属于原收货单。", 409, "receipt_line_mismatch");
            var cumulative = original.Returned + line.Quantity;
            if (cumulative > original.Quantity)
                throw new ShopOperationException("退货数量超过原收货行的可退数量。", 409, "over_return");
            var (gross, tax) = ShopProcurementReceipts.AllocateAmounts(
                original.LineAmount, original.TaxAmount, original.Quantity, original.Returned, cumulative);
            var inventoryAmount = Round(cumulative * original.UnitCost) - Round(original.Returned * original.UnitCost);
            return new Amount(line.GoodsReceiptLineId, original.ProductId, line.Quantity, original.UnitCost, gross, tax, inventoryAmount);
        }).ToArray();

    private static (decimal Subtotal, decimal Tax, decimal Total) Totals(Amount[] amounts)
    {
        var gross = amounts.Sum(line => line.Gross);
        var tax = amounts.Sum(line => line.Tax);
        return (gross - tax, tax, gross);
    }

    private static async Task<Receipt> LockReceiptAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        CancellationToken ct)
    {
        var receipt = await db.QuerySingleOrDefaultAsync<Receipt>(Cmd("""
            SELECT GoodsReceiptKey,SupplierId,WarehouseId,Status::int Status FROM dbo.GoodsReceipt WHERE Id=@id FOR UPDATE
            """, new { id }, tx, ct)) ?? throw Missing("原收货单不存在。");
        if (receipt.Status != 1)
            throw InvalidStatus("只有已过账的收货单可以退货。");
        return receipt;
    }

    private static async Task<Dictionary<long, ReceiptLine>> LockReceiptLinesAsync(NpgsqlConnection db,
        NpgsqlTransaction tx, long receiptId, CancellationToken ct) =>
        (await db.QueryAsync<ReceiptLine>(Cmd("""
            SELECT l.Id,l.ProductId,l.Quantity,l.UnitCost,l.TaxAmount,l.LineAmount,
                   COALESCE(prior.Quantity,0) Returned
            FROM dbo.GoodsReceiptLine l
            LEFT JOIN LATERAL (
                SELECT sum(rl.Quantity) Quantity FROM dbo.PurchaseReturnLine rl
                JOIN dbo.PurchaseReturn r ON r.Id=rl.PurchaseReturnId
                WHERE rl.GoodsReceiptLineId=l.Id AND r.Status=1
            ) prior ON true
            WHERE l.GoodsReceiptId=@receiptId ORDER BY l.Id FOR UPDATE OF l
            """, new { receiptId }, tx, ct))).ToDictionary(line => line.Id);

    private static Task<Header> ReadHeaderAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        CancellationToken ct, bool locked = false) => db.QuerySingleAsync<Header>(Cmd("""
            SELECT PurchaseReturnKey,ReturnNumber,GoodsReceiptId,SupplierId,WarehouseId,Status::int Status,
                   ReturnedOnUtc,Subtotal,TaxAmount,TotalAmount,CreatedBy,CreatedOnUtc
            FROM dbo.PurchaseReturn WHERE Id=@id
            """ + (locked ? " FOR UPDATE" : ""), new { id }, tx, ct));

    private static async Task<ShopPurchaseReturnLine[]> ReadLinesAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        CancellationToken ct, bool locked = false) => (await db.QueryAsync<ShopPurchaseReturnLine>(Cmd("""
            SELECT Id,LineKey,GoodsReceiptLineId,ProductId,Quantity,UnitCost,TaxAmount,LineAmount
            FROM dbo.PurchaseReturnLine WHERE PurchaseReturnId=@id ORDER BY Id
            """ + (locked ? " FOR UPDATE" : ""), new { id }, tx, ct))).ToArray();

    internal static async Task<ShopPurchaseReturn> GetAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<ReturnDetail>(Cmd("""
            SELECT r.PurchaseReturnKey,g.GoodsReceiptKey FROM dbo.PurchaseReturn r
            JOIN dbo.GoodsReceipt g ON g.Id=r.GoodsReceiptId WHERE r.Id=@id
            """, new { id }, tx, ct)) ?? throw Missing("采购退货单不存在。");
        var payable = await ShopPurchasingWorkspace.ReadPayableAsync(db, tx, "PurchaseReturn", row.PurchaseReturnKey, ct);
        var original = await ShopPurchasingWorkspace.ReadPayableAsync(db, tx, "GoodsReceipt", row.GoodsReceiptKey, ct);
        return await ReadAsync(db, tx, id, original?.PayableKey, payable, ct);
    }

    private sealed record ReturnDetail(Guid PurchaseReturnKey, Guid GoodsReceiptKey);

    private static async Task<ShopPurchaseReturn> ReadAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        Guid? originalPayable, ShopGoodsReceiptPayable? payable, CancellationToken ct)
    {
        var row = await ReadHeaderAsync(db, tx, id, ct);
        return new ShopPurchaseReturn(id, row.PurchaseReturnKey, row.ReturnNumber, row.GoodsReceiptId, row.SupplierId,
            row.WarehouseId, row.Status, row.ReturnedOnUtc, row.Subtotal, row.TaxAmount, row.TotalAmount, row.CreatedBy,
            row.CreatedOnUtc, await ReadLinesAsync(db, tx, id, ct), originalPayable, payable);
    }

    private static async Task FinishAsync(NpgsqlConnection db, NpgsqlTransaction tx, ShopPurchaseReturn result,
        Guid actor, string action, object? before, ShopProcurement.Request<ShopPurchaseReturn> request, CancellationToken ct)
    {
        await ShopAuditWriter.WriteAsync(db, tx, "PurchaseReturn", result.PurchaseReturnKey, action, actor, before,
            new { result.ReturnNumber, result.GoodsReceiptId, result.Status, result.TotalAmount, result.OriginalPayableKey,
                PayableKey = result.Payable?.PayableKey }, ct);
        await request.SaveAsync(db, tx, result, ct);
        await tx.CommitAsync(ct);
    }

    private static ShopOperationException Missing(string message) => new(message, 404, "not_found");
    private static ShopOperationException InvalidStatus(string message) => new(message, 409, "invalid_status");
    private static CommandDefinition Cmd(string sql, object args, NpgsqlTransaction tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);
    private static decimal Round(decimal value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);

    private sealed record Receipt(Guid GoodsReceiptKey, long SupplierId, long WarehouseId, int Status);
    private sealed record ReceiptLine(long Id, long ProductId, decimal Quantity, decimal UnitCost,
        decimal TaxAmount, decimal LineAmount, decimal Returned);
    private sealed record Amount(long GoodsReceiptLineId, long ProductId, decimal Quantity, decimal UnitCost,
        decimal Gross, decimal Tax, decimal InventoryAmount);
    private sealed record Header(Guid PurchaseReturnKey, string ReturnNumber, long GoodsReceiptId, long SupplierId,
        long WarehouseId, int Status, DateTime ReturnedOnUtc, decimal Subtotal, decimal TaxAmount, decimal TotalAmount,
        Guid CreatedBy, DateTime CreatedOnUtc);
}

