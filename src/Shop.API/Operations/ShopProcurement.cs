using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopProcurement
{
    private const decimal AmountLimit = 100_000_000_000_000m;
    private static readonly string[] StatusLabels =
        ["草稿", "已提交", "已审核", "部分收货", "已收货", "已关闭", "已取消"];

    private const string Headers = """
        SELECT p.Id,p.PurchaseOrderKey,p.OrderNumber,p.SupplierId,s.Name SupplierName,
               p.WarehouseId,w.Name WarehouseName,p.Status::int Status,p.CurrencyCode::text CurrencyCode,
               to_char(p.OrderDate,'YYYY-MM-DD') OrderDate,to_char(p.ExpectedDate,'YYYY-MM-DD') ExpectedDate,
               p.Subtotal,p.TaxAmount,p.TotalAmount,p.Remark,p.RowVersion,p.CreatedOnUtc,p.ApprovedOnUtc
        FROM dbo.PurchaseOrder p
        JOIN dbo.CatalogSupplier s ON s.Id=p.SupplierId
        JOIN dbo.Warehouse w ON w.Id=p.WarehouseId
        """;

    internal static async Task<ShopPurchaseOrderPage> ListAsync(NpgsqlConnection db, int? status,
        long? supplierId, long? warehouseId, string? search, int pageIndex, int pageSize, CancellationToken ct)
    {
        await using var tx = await BeginAsync(db, ct, read: true);
        if (status is < 0 or > 6 || supplierId is <= 0 || warehouseId is <= 0 || pageIndex < 0 || pageSize is < 1 or > 100)
            throw Invalid("采购单筛选或分页参数无效。");

        const string filter = """
             WHERE (@status IS NULL OR p.Status=@status)
               AND (@supplierId IS NULL OR p.SupplierId=@supplierId)
               AND (@warehouseId IS NULL OR p.WarehouseId=@warehouseId)
               AND (@search IS NULL OR strpos(lower(p.OrderNumber),lower(@search))>0
                    OR strpos(lower(s.Name),lower(@search))>0)
            """;
        var args = new { status, supplierId, warehouseId, search = Clean(search, 200), pageSize, offset = (long)pageIndex * pageSize };
        var count = await db.ExecuteScalarAsync<long>(Command(
            "SELECT count(*) FROM dbo.PurchaseOrder p JOIN dbo.CatalogSupplier s ON s.Id=p.SupplierId " + filter,
            args, tx, ct));
        var rows = await db.QueryAsync<Header>(Command(
            Headers + filter + " ORDER BY p.OrderDate DESC,p.Id DESC LIMIT @pageSize OFFSET @offset", args, tx, ct));
        var result = new ShopPurchaseOrderPage(pageIndex, pageSize, count, rows.Select(row => row.ToDto([])).ToArray());
        await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<ShopPurchaseOrder> GetAsync(NpgsqlConnection db, long id, CancellationToken ct)
    {
        await using var tx = await BeginAsync(db, ct, read: true);
        var result = await ReadAsync(db, tx, id, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<ShopPurchaseOrder> CreateAsync(NpgsqlConnection db, Guid actor,
        ShopPurchaseOrderCreateRequest request, CancellationToken ct)
    {
        await using var tx = await BeginAsync(db, ct);
        if (request.PurchaseOrderKey == Guid.Empty)
            throw Invalid("请提供采购单键。");
        var draft = Draft.Create(request.SupplierId, request.WarehouseId, request.OrderDate, request.ExpectedDate,
            request.Remark, request.Lines);
        var operation = Request<ShopPurchaseOrder>.Create("PurchaseOrderCreate", request.PurchaseOrderKey.ToString("D"), draft.Fingerprint());
        if (await operation.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        if (await db.ExecuteScalarAsync<bool>(Command(
            "SELECT EXISTS(SELECT 1 FROM dbo.PurchaseOrder WHERE PurchaseOrderKey=@key)",
            new { key = request.PurchaseOrderKey }, tx, ct)))
            throw Duplicate();

        await CheckReferencesAsync(db, tx, draft.SupplierId, draft.WarehouseId, ct);
        var period = draft.OrderDate.ToString("yyyyMM", CultureInfo.InvariantCulture);
        var number = await db.ExecuteScalarAsync<int>(Command("""
            INSERT INTO dbo.DocumentSequence AS sequence(DocType,Period,NextNumber) VALUES ('PO',@period,2)
            ON CONFLICT(DocType,Period) DO UPDATE SET NextNumber=sequence.NextNumber+1
            RETURNING NextNumber-1
            """, new { period }, tx, ct));
        var args = draft.Parameters();
        args.Add("key", request.PurchaseOrderKey);
        args.Add("actor", actor);
        args.Add("number", "PO" + period + number.ToString("D4", CultureInfo.InvariantCulture));
        var id = await db.QuerySingleOrDefaultAsync<long?>(Command("""
            INSERT INTO dbo.PurchaseOrder(PurchaseOrderKey,OrderNumber,SupplierId,WarehouseId,OrderDate,ExpectedDate,
                                          Subtotal,TaxAmount,TotalAmount,Remark,CreatedBy)
            VALUES (@key,@number,@SupplierId,@WarehouseId,CAST(@OrderDate AS date),CAST(@ExpectedDate AS date),
                    @Subtotal,@TaxAmount,@TotalAmount,@Remark,@actor)
            ON CONFLICT(PurchaseOrderKey) DO NOTHING RETURNING Id
            """, args, tx, ct)) ?? throw Duplicate();

        var products = await ResolveProductsAsync(db, tx, draft, ct);
        await SaveLinesAsync(db, tx, id, draft, products, ct);
        return await FinishAsync(db, tx, id, actor, "Create", null, null, operation, ct);
    }

    internal static async Task<ShopPurchaseOrder> UpdateAsync(NpgsqlConnection db, long id, Guid actor,
        string? key, ShopPurchaseOrderUpdateRequest request, CancellationToken ct)
    {
        await using var tx = await BeginAsync(db, ct);
        CheckVersion(request.RowVersion);
        var draft = Draft.Create(request.SupplierId, request.WarehouseId, request.OrderDate, request.ExpectedDate,
            request.Remark, request.Lines);
        // Draft edits have a natural retry key even when a legacy caller sends only the row version.
        var operation = Request<ShopPurchaseOrder>.Create("PurchaseOrderUpdate", key is null ? $"version:{id}:{request.RowVersion}" : $"header:{key}",
            new { id, request.RowVersion, draft = draft.Fingerprint() });
        if (await operation.ClaimAsync(db, tx, ct, conflictIsVersion: key is null) is { } replay)
            return replay;

        var before = await LockAsync(db, tx, id, request.RowVersion, ct);
        if (before.Status != 0)
            throw InvalidStatus();

        await db.ExecuteAsync(Command("DELETE FROM dbo.PurchaseOrderLine WHERE PurchaseOrderId=@id", new { id }, tx, ct));
        await CheckReferencesAsync(db, tx, draft.SupplierId, draft.WarehouseId, ct);
        var products = await ResolveProductsAsync(db, tx, draft, ct);
        var args = draft.Parameters();
        args.Add("id", id);
        args.Add("version", request.RowVersion);
        var changed = await db.ExecuteAsync(Command("""
            UPDATE dbo.PurchaseOrder SET SupplierId=@SupplierId,WarehouseId=@WarehouseId,
                OrderDate=CAST(@OrderDate AS date),ExpectedDate=CAST(@ExpectedDate AS date),
                Subtotal=@Subtotal,TaxAmount=@TaxAmount,TotalAmount=@TotalAmount,Remark=@Remark,
                RowVersion=RowVersion+1,UpdatedOnUtc=CURRENT_TIMESTAMP
            WHERE Id=@id AND RowVersion=@version
            """, args, tx, ct));
        if (changed != 1)
            throw VersionConflict();
        await SaveLinesAsync(db, tx, id, draft, products, ct);
        return await FinishAsync(db, tx, id, actor, "Update", before, null, operation, ct);
    }

    internal static async Task<ShopPurchaseOrder> TransitionAsync(NpgsqlConnection db, long id, Guid actor,
        string action, string key, ShopPurchaseOrderTransitionRequest request, CancellationToken ct)
    {
        await using var tx = await BeginAsync(db, ct);
        CheckVersion(request.RowVersion);
        var reason = Clean(request.Reason, 500);
        var operation = Request<ShopPurchaseOrder>.Create("PurchaseOrder" + action, key, new { id, request.RowVersion, reason });
        if (await operation.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        var before = await LockAsync(db, tx, id, request.RowVersion, ct);
        var status = (action, before.Status) switch
        {
            ("Submit", 0) => 1,
            ("Approve", 1) => 2,
            ("Cancel", 0 or 1) => 6,
            ("Close", 2 or 3 or 4) => 5,
            _ => throw InvalidStatus()
        };

        if (status is 1 or 2)
            await CheckReferencesAsync(db, tx, before.SupplierId, before.WarehouseId, ct);

        var changed = await db.ExecuteAsync(Command("""
            UPDATE dbo.PurchaseOrder SET Status=@status,RowVersion=RowVersion+1,UpdatedOnUtc=CURRENT_TIMESTAMP,
                ApprovedBy=CASE WHEN @status=2 THEN @actor ELSE ApprovedBy END,
                ApprovedOnUtc=CASE WHEN @status=2 THEN CURRENT_TIMESTAMP ELSE ApprovedOnUtc END
            WHERE Id=@id AND RowVersion=@version
            """, new { id, status, actor, version = request.RowVersion }, tx, ct));
        if (changed != 1)
            throw VersionConflict();
        return await FinishAsync(db, tx, id, actor, action, before, reason, operation, ct);
    }

    internal static async Task<NpgsqlTransaction> BeginAsync(NpgsqlConnection db, CancellationToken ct, bool read = false)
    {
        var tx = await db.BeginTransactionAsync(read ? System.Data.IsolationLevel.RepeatableRead :
            System.Data.IsolationLevel.ReadCommitted, ct);
        try
        {
            if (read)
                await ShopOperationGate.EnsureInventoryReadableAsync(db, ct);
            else
                ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
            return tx;
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }

    private static async Task<HeaderLock> LockAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id, long version,
        CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<HeaderLock>(Command("""
            SELECT OrderNumber,Status::int Status,RowVersion,SupplierId,WarehouseId
            FROM dbo.PurchaseOrder WHERE Id=@id FOR UPDATE
            """, new { id }, tx, ct)) ?? throw Missing("采购单不存在。");
        if (row.RowVersion != version)
            throw VersionConflict();
        return row;
    }

    private static async Task<ShopPurchaseOrder> ReadAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        CancellationToken ct)
    {
        var args = new { id };
        var header = await db.QuerySingleOrDefaultAsync<Header>(Command(Headers + " WHERE p.Id=@id", args, tx, ct))
            ?? throw Missing("采购单不存在。");
        var lines = await db.QueryAsync<Line>(Command("""
            SELECT Id,LineKey,ProductId,Sku,ProductName,Unit,Quantity,ReceivedQuantity,UnitPrice,TaxRate,TaxAmount,
                   DiscountAmount,LineAmount,to_char(ExpectedDate,'YYYY-MM-DD') ExpectedDate
            FROM dbo.PurchaseOrderLine WHERE PurchaseOrderId=@id ORDER BY Id
            """, args, tx, ct));
        return header.ToDto(lines.Select(line => line.ToDto()).ToArray());
    }

    private static async Task<ShopPurchaseOrder> FinishAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        Guid actor, string action, HeaderLock? before, string? reason, Request<ShopPurchaseOrder> request, CancellationToken ct)
    {
        var result = await ReadAsync(db, tx, id, ct);
        await ShopAuditWriter.WriteAsync(db, tx, "PurchaseOrder", result.PurchaseOrderKey, action, actor,
            before is null ? null : new { before.OrderNumber, before.Status, before.RowVersion },
            new { result.OrderNumber, result.Status, result.RowVersion, Reason = reason }, ct);
        await request.SaveAsync(db, tx, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task CheckReferencesAsync(NpgsqlConnection db, NpgsqlTransaction tx, long supplierId,
        long warehouseId, CancellationToken ct)
    {
        var supplier = await db.QuerySingleOrDefaultAsync<bool?>(Command(
            "SELECT IsActive FROM dbo.CatalogSupplier WHERE Id=@supplierId FOR SHARE", new { supplierId }, tx, ct));
        if (supplier is null)
            throw Missing("供货商不存在。");
        if (!supplier.Value)
            throw new ShopOperationException("供货商已停用。", 409, "supplier_inactive");

        var warehouse = await db.QuerySingleOrDefaultAsync<bool?>(Command(
            "SELECT IsActive FROM dbo.Warehouse WHERE Id=@warehouseId FOR SHARE", new { warehouseId }, tx, ct));
        if (warehouse is null)
            throw Missing("仓库不存在。");
        if (!warehouse.Value)
            throw new ShopOperationException("仓库已停用。", 409, "warehouse_inactive");
    }

    private static async Task<Dictionary<long, Product>> ResolveProductsAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Draft draft, CancellationToken ct)
    {
        var ids = draft.Lines.Select(line => line.Input.ProductId).ToArray();
        var products = (await db.QueryAsync<Product>(Command("""
            SELECT Id::bigint Id,Gtin,Name FROM dbo.Product WHERE Id=ANY(@ids) AND NOT Deleted ORDER BY Id FOR SHARE
            """, new { ids }, tx, ct))).ToDictionary(product => product.Id);
        if (products.Count != ids.Length)
            throw Invalid("采购单包含不存在或已删除的商品。");
        return products;
    }

    // Product currently has no unit field. Leave the optional Unit snapshot null.
    private static Task SaveLinesAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id, Draft draft,
        Dictionary<long, Product> products, CancellationToken ct) =>
        db.ExecuteAsync(Command("""
            INSERT INTO dbo.PurchaseOrderLine(PurchaseOrderId,ProductId,Sku,ProductName,Quantity,UnitPrice,TaxRate,
                                               TaxAmount,DiscountAmount,LineAmount,ExpectedDate)
            VALUES (@id,@ProductId,@Gtin,@Name,@Quantity,@UnitPrice,@TaxRate,@Tax,@DiscountAmount,@Gross,
                    CAST(@ExpectedDate AS date))
            """, draft.Lines.Select(line =>
        {
            var input = line.Input;
            var product = products[input.ProductId];
            return new { id, input.ProductId, product.Gtin, product.Name, input.Quantity, input.UnitPrice,
                input.TaxRate, line.Tax, input.DiscountAmount, line.Gross, ExpectedDate = Iso(input.ExpectedDate) };
        }), tx, ct));

    private static CommandDefinition Command(string sql, object args, NpgsqlTransaction tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);

    private static string? Clean(string? value, int max)
    {
        if (value?.Contains('\0') == true)
            throw Invalid("文本参数包含无效字符。");
        value = value?.Trim();
        if (value?.Length > max)
            throw Invalid($"文本参数不能超过 {max} 个字符。");
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static decimal Round(decimal value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);
    private static bool Fits(decimal value) => value >= 0 && value < AmountLimit && Round(value) == value;
    private static string DecimalKey(decimal value) => value.ToString("G29", CultureInfo.InvariantCulture);
    private static string? Iso(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateOnly ParseDate(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateOnly? ParseOptionalDate(string? date) => date is null ? null : ParseDate(date);
    private static void CheckVersion(long version)
    {
        if (version <= 0)
            throw Invalid("请提供有效的行版本。");
    }

    internal static ShopOperationException Invalid(string message) => new(message, 400, "validation_error");
    private static ShopOperationException Missing(string message) => new(message, 404, "not_found");
    internal static ShopOperationException Duplicate() => new("幂等键与已有请求冲突。", 409, "duplicate_request");
    private static ShopOperationException InvalidStatus() => new("采购单当前状态不允许此操作。", 409, "invalid_status");
    private static ShopOperationException VersionConflict() => new("采购单已更新，请刷新后重试。", 409, "row_version_conflict");

    private sealed record Draft(long SupplierId, long WarehouseId, DateOnly OrderDate, DateOnly? ExpectedDate,
        string? Remark, DraftLine[] Lines, decimal Subtotal, decimal TaxAmount, decimal TotalAmount)
    {
        public static Draft Create(long supplierId, long warehouseId, DateOnly orderDate, DateOnly? expectedDate,
            string? remark, ShopPurchaseOrderLineInput[]? inputs)
        {
            if (supplierId <= 0 || warehouseId <= 0 || orderDate == default || inputs is not { Length: > 0 })
                throw Invalid("请填写供货商、仓库、单据日期和采购明细。");

            var seen = new HashSet<long>();
            var lines = inputs.Select(input =>
            {
                if (input is null || input.ProductId <= 0 || !seen.Add(input.ProductId))
                    throw Invalid("采购明细商品无效或重复。");
                if (input.Quantity <= 0 || !Fits(input.Quantity) || !Fits(input.UnitPrice) ||
                    !Fits(input.TaxRate) || input.TaxRate > 1 || !Fits(input.DiscountAmount))
                    throw Invalid("采购数量、含税单价、税率或折扣无效，最多支持 4 位小数。");

                var gross = input.Quantity * input.UnitPrice - input.DiscountAmount;
                if (gross < 0 || Round(gross) >= AmountLimit)
                    throw Invalid("采购行金额超出允许范围。");
                return new DraftLine(input, Round(gross), Round(gross * input.TaxRate / (1 + input.TaxRate)));
            }).ToArray();
            var total = lines.Sum(line => line.Gross);
            var tax = lines.Sum(line => line.Tax);
            if (!Fits(total))
                throw Invalid("采购总金额超出允许范围。");
            return new Draft(supplierId, warehouseId, orderDate, expectedDate, Clean(remark, 500), lines, total - tax, tax, total);
        }

        public DynamicParameters Parameters() => new(new
        {
            SupplierId, WarehouseId, OrderDate = Iso(OrderDate), ExpectedDate = Iso(ExpectedDate),
            Remark, Subtotal, TaxAmount, TotalAmount
        });

        public object Fingerprint() => new
        {
            SupplierId, WarehouseId, OrderDate, ExpectedDate, Remark,
            Lines = Lines.Select(line => new
            {
                line.Input.ProductId, Quantity = DecimalKey(line.Input.Quantity), UnitPrice = DecimalKey(line.Input.UnitPrice),
                TaxRate = DecimalKey(line.Input.TaxRate), DiscountAmount = DecimalKey(line.Input.DiscountAmount),
                line.Input.ExpectedDate
            })
        };
    }

    private sealed record DraftLine(ShopPurchaseOrderLineInput Input, decimal Gross, decimal Tax);

    internal sealed record Request<T>(string Operation, string Key, string Hash) where T : class
    {
        public static Request<T> Create(string operation, string key, object value) =>
            new(operation, key,
                Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value))));

        public async Task<T?> ClaimAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct,
            bool conflictIsVersion = false)
        {
            if (await db.ExecuteAsync(Command("""
                INSERT INTO dbo.ShopOperationRequest(Operation,RequestKey,RequestHash) VALUES (@Operation,@Key,@Hash)
                ON CONFLICT DO NOTHING
                """, this, tx, ct)) == 1)
                return null;

            var prior = await db.QuerySingleAsync<Prior>(Command("""
                SELECT RequestHash,ResultJson::text ResultJson
                FROM dbo.ShopOperationRequest WHERE Operation=@Operation AND RequestKey=@Key
                """, this, tx, ct));
            if (!string.Equals(prior.RequestHash, Hash, StringComparison.Ordinal))
                throw conflictIsVersion ? VersionConflict() : Duplicate();
            return prior.ResultJson is null
                ? throw Duplicate()
                : JsonSerializer.Deserialize<T>(prior.ResultJson)!;
        }

        public Task SaveAsync(NpgsqlConnection db, NpgsqlTransaction tx, T result, CancellationToken ct) =>
            db.ExecuteAsync(Command("""
                UPDATE dbo.ShopOperationRequest SET ResultJson=CAST(@json AS jsonb)
                WHERE Operation=@Operation AND RequestKey=@Key
                """, new { Operation, Key, json = JsonSerializer.Serialize(result) }, tx, ct));

        private sealed record Prior(string RequestHash, string? ResultJson);
    }

    private sealed record Product(long Id, string? Gtin, string Name);
    private sealed record HeaderLock(string OrderNumber, int Status, long RowVersion, long SupplierId, long WarehouseId);
    private sealed record Header(long Id, Guid PurchaseOrderKey, string OrderNumber, long SupplierId, string SupplierName,
        long WarehouseId, string WarehouseName, int Status, string CurrencyCode, string OrderDate, string? ExpectedDate,
        decimal Subtotal, decimal TaxAmount, decimal TotalAmount, string? Remark, long RowVersion, DateTime CreatedOnUtc,
        DateTime? ApprovedOnUtc)
    {
        public ShopPurchaseOrder ToDto(ShopPurchaseOrderLine[] lines) =>
            new(Id, PurchaseOrderKey, OrderNumber, SupplierId, SupplierName, WarehouseId, WarehouseName,
                Status, StatusLabels[Status], CurrencyCode, ParseDate(OrderDate), ParseOptionalDate(ExpectedDate),
                Subtotal, TaxAmount, TotalAmount, Remark, RowVersion, CreatedOnUtc, ApprovedOnUtc, lines);
    }

    private sealed record Line(long Id, Guid LineKey, long ProductId, string? Sku, string ProductName,
        string? Unit, decimal Quantity, decimal ReceivedQuantity, decimal UnitPrice, decimal TaxRate, decimal TaxAmount,
        decimal DiscountAmount, decimal LineAmount, string? ExpectedDate)
    {
        public ShopPurchaseOrderLine ToDto() =>
            new(Id, LineKey, ProductId, Sku, ProductName, Unit, Quantity, ReceivedQuantity, UnitPrice,
                TaxRate, TaxAmount, DiscountAmount, LineAmount, ParseOptionalDate(ExpectedDate));
    }
}
