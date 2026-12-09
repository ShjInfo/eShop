using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public static partial class ShopOpeningStockService
{
    private const string EntityType = "InventoryOpening";
    private const string ApplyAction = "Apply";
    private const decimal MaxInventoryValue = 99_999_999_999_999.9999m;
    private const string OrderColumns = """
        o.Id AS ShopOrderId,o.OrderNumber,o.PayableAmount,r.Decision,r.Reason,o.CreatedOnUtc
        """;

    public static async Task<ShopOpeningOrderPage> GetOrdersAsync(NpgsqlConnection db, int? status, int pageIndex,
        int pageSize, CancellationToken ct)
    {
        if (status is not (null or 0 or 1) || pageIndex < 0)
            throw Invalid("期初订单筛选条件无效。");

        await ShopOperationGate.GetModeAsync(db, ct);
        pageSize = Math.Clamp(pageSize, 1, 100);
        const string filter = """
             FROM dbo.ShopOrder o LEFT JOIN dbo.OpeningOrderReview r ON r.ShopOrderId=o.Id
             WHERE o.OrderStatus IN (0,1) AND (@status IS NULL OR o.OrderStatus=@status)
            """;
        using var results = await db.QueryMultipleAsync(new CommandDefinition(
            "SELECT count(*) " + filter + "; SELECT " + OrderColumns + " " + filter +
            " ORDER BY o.CreatedOnUtc,o.Id OFFSET @offset LIMIT @pageSize",
            new { status, offset = (long)pageIndex * pageSize, pageSize }, cancellationToken: ct));
        var count = await results.ReadSingleAsync<long>();
        return new(pageIndex, pageSize, count, (await results.ReadAsync<ShopOpeningOrderDto>()).ToArray());
    }

    public static async Task<ShopOpeningOrderDto> ReviewAsync(NpgsqlConnection db, long orderId,
        ShopOpeningOrderReviewRequest? request, Guid actor, CancellationToken ct)
    {
        var reason = request?.Reason?.Trim();
        if (orderId <= 0 || request?.Decision is not ("Reserve" or "Ignore" or "AlreadyShipped") ||
            string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw Invalid("请选择有效的核对结果并填写原因，最多 500 字。");

        await using var tx = await db.BeginTransactionAsync(ct);
        var state = await ShopOperationGate.LockOpeningAsync(db, tx, ct);
        if (state.InventoryEnabled)
            throw Conflict("库存已交割，不能修改历史订单的核对结果。", "invalid_state");

        var order = await db.QuerySingleOrDefaultAsync<ReviewOrder>(new CommandDefinition("""
            SELECT o.ShopOrderKey,o.OrderNumber,o.PayableAmount,r.Decision,r.Reason,o.CreatedOnUtc
            FROM dbo.ShopOrder o LEFT JOIN dbo.OpeningOrderReview r ON r.ShopOrderId=o.Id
            WHERE o.Id=@orderId AND o.OrderStatus IN (0,1) FOR UPDATE OF o
            """, new { orderId }, tx, cancellationToken: ct))
            ?? throw new ShopOperationException("待核对的订单不存在。", 404, "not_found");

        var decision = request.Decision;
        if (order.Decision != decision || order.Reason != reason)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.OpeningOrderReview(ShopOrderId,Decision,Reason,ReviewedBy)
                VALUES(@orderId,@decision,@reason,@actor)
                ON CONFLICT(ShopOrderId) DO UPDATE SET Decision=EXCLUDED.Decision,Reason=EXCLUDED.Reason,
                    ReviewedBy=EXCLUDED.ReviewedBy,ReviewedOnUtc=CURRENT_TIMESTAMP
                """, new { orderId, decision, reason, actor }, tx, cancellationToken: ct));
            // The free-text reason stays on the review record. The audit stores only decision and identity.
            await ShopAuditWriter.WriteAsync(db, tx, "OpeningOrderReview", order.ShopOrderKey, "Review", actor,
                new { ShopOrderId = orderId, order.Decision }, new { ShopOrderId = orderId, Decision = decision }, ct);
        }

        await tx.CommitAsync(ct);
        return new(orderId, order.OrderNumber, order.PayableAmount, decision, reason, order.CreatedOnUtc);
    }

    public static async Task<ShopOpeningResult> ExecuteAsync(NpgsqlConnection db, ShopOpeningRequest? request,
        Guid actor, CancellationToken ct,IShopOpeningBridgeAudit? bridgeAudit=null)
    {
        if (request is null)
            throw Invalid("请输入期初操作参数。");
        var code = request.WarehouseCode?.Trim() ?? "MAIN";
        if (code.Length is < 1 or > 30 || code.Any(char.IsControl))
            throw Invalid("仓库代码无效。");

        await using var tx = await db.BeginTransactionAsync(ct);
        var state = await ShopOperationGate.LockOpeningAsync(db, tx, ct);
        var shopKey = await db.ExecuteScalarAsync<Guid>(new CommandDefinition(
            "SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1", transaction: tx, cancellationToken: ct));
        if (!request.DryRun && await HasFulfilmentAsync(db, tx, ct))
            throw Conflict("已有发货过账，只能执行库存对账。", "invalid_state");

        if (state.InventoryEnabled)
        {
            var opening = await ReadSnapshotAsync(db, tx, ct);
            if (opening.WarehouseCode != code)
                throw Conflict("已交割的店铺不能更换期初仓库。", "invalid_state");
            var priorDraft=await ReadDraftAsync(db,tx,ct);
            var priorBridgeJson=await db.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT AfterJson::text FROM dbo.DocumentAudit WHERE EntityType='InventoryOpeningBridge' AND Action='Confirm' ORDER BY Id DESC LIMIT 1",
                transaction:tx,cancellationToken:ct));
            var priorBridge=priorBridgeJson is null?null:JsonSerializer.Deserialize<ShopOpeningBridgeConfirmation>(priorBridgeJson);
            await tx.CommitAsync(ct);
            // The immutable opening record remains authoritative; a replay may complete the platform receipt.
            if(!request.DryRun&&bridgeAudit is not null&&priorDraft is not null&&priorBridge is not null&&priorBridge.Input.DraftFingerprint==BridgeDraftHash(priorDraft))
                await bridgeAudit.RecordAsync(db,null,actor,"Apply",priorDraft.Revision,priorBridge,"Committed",ct);
            return opening.Result with { DryRun = request.DryRun, ProductCount = 0 };
        }

        var warehouseId = await ResolveWarehouseAsync(db, tx, code, ct);
        var draft = await ReadDraftAsync(db, tx, ct);
        if (draft is not null && request.DraftRevision != draft.Revision)
            throw Conflict("期初草稿已变更，请重新保存并核对。", "opening_draft_changed");
        if (request.DraftRevision.HasValue && draft is null)
            throw Conflict("期初草稿不存在，请先保存。", "opening_draft_changed");
        if (draft is not null && draft.WarehouseCode != code)
            throw Conflict("期初仓库与草稿不一致，请重新核对。", "opening_draft_changed");
        var plan = await BuildPlanAsync(db, tx, ct);
        if (draft is not null) plan = ApplyDraft(plan, draft);
        var result = Summarize(plan, request.DryRun);
        if(draft?.Bridge is not null&&bridgeAudit is null)throw BridgeConflict("平台衔接留痕暂不可用，不能进行存量衔接启用。");
        if(draft is not null)
        {
            await ValidateFinanceStateAsync(db,tx,draft,ct);
            result=result with {Finance=SummarizeFinance(draft,result.TotalCost,true)};
        }
        if (request.DryRun)
        {
            await tx.CommitAsync(ct);
            return result;
        }

        if (plan.UnreviewedIds.Length != 0)
            throw Conflict($"仍有订单未核对或库存快照无效，请检查订单编号 {plan.UnreviewedIds[0]}。", "opening_review_incomplete");

        if (await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.InventoryLedger WHERE ProductId=ANY(@ids))
            """, new { ids = plan.Lines.Select(line => line.ProductId).ToArray() }, tx, cancellationToken: ct)))
            throw Conflict("待交割商品已有库存台账，请先核对来源和预留。", "opening_existing_ledger");

        if (warehouseId is null)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.Warehouse(Code,Name,Kind,IsDefault,IsActive)
                VALUES('MAIN','默认仓库',0,true,true) ON CONFLICT(Code) DO NOTHING
                """, transaction: tx, cancellationToken: ct));
            warehouseId = await ResolveWarehouseAsync(db, tx, code, ct);
        }

        if(draft?.Bridge is {} confirmedBridge)
            await bridgeAudit!.RecordAsync(db,tx,actor,"Apply",draft.Revision,confirmedBridge,"Prepared",ct);
        await ApplyAsync(db, tx, warehouseId!.Value, shopKey, plan, actor, ct);
        if (draft is not null)
            foreach (var line in draft.Lines)
                await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.Product SET Cost=@UnitCost WHERE Id=@ProductId; SELECT dbo.sync_product_stock(@ProductId)",
                    line, tx, cancellationToken: ct));
        await VerifyAppliedAsync(db, tx, warehouseId.Value, plan.Lines, ct);
        if(draft is not null)await ApplyFinanceAsync(db,tx,draft,result,shopKey,actor,ct);
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.ShopInstance SET InventoryEnabled=true WHERE Id=1",
            transaction: tx, cancellationToken: ct));

        // The immutable export must survive later consumption, product renames and cost changes.
        await ShopAuditWriter.WriteAsync(db, tx, EntityType, shopKey, ApplyAction, actor, null,
            new OpeningSnapshot(code, result, plan.Lines, draft?.OpeningDate), ct);
        await tx.CommitAsync(ct);
        if(draft?.Bridge is {} appliedBridge)
            await bridgeAudit!.RecordAsync(db,null,actor,"Apply",draft.Revision,appliedBridge,"Committed",ct);
        return result;
    }

    public static async Task<ShopOpeningLine[]> ExportAsync(NpgsqlConnection db, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var enabled = await db.ExecuteScalarAsync<bool?>(new CommandDefinition("""
            SELECT InventoryEnabled FROM dbo.ShopInstance WHERE Id=1 AND IsActive
            """, transaction: tx, cancellationToken: ct));
        if (enabled is null)
            throw new ShopOperationException("店铺已停用或状态不可用。", 423, "shop_disabled");
        var lines = enabled.Value ? (await ReadSnapshotAsync(db, tx, ct)).Lines : (await BuildPlanAsync(db, tx, ct)).Lines;
        await tx.CommitAsync(ct);
        return lines;
    }

    public static async Task<ShopInventoryReconciliation> ReconcileAsync(NpgsqlConnection db, CancellationToken ct)
    {
        await ShopOperationGate.GetModeAsync(db, ct);
        const string comparison = """
            WITH differences AS (
                SELECT p.Id AS ProductId,p.Name,p.StockQuantity,COALESCE(b.Available,0) AS BalanceAvailable
                FROM dbo.Product p LEFT JOIN LATERAL (
                    SELECT sum(QuantityOnHand-QuantityReserved) AS Available
                    FROM dbo.InventoryBalance WHERE ProductId=p.Id
                ) b ON true
                WHERE p.TrackInventory AND NOT p.Deleted AND p.StockQuantity<>COALESCE(b.Available,0)
            )
            """;
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        using var results = await db.QueryMultipleAsync(new CommandDefinition(comparison + """
             SELECT CURRENT_TIMESTAMP AS CheckedAtUtc,(SELECT count(*)::int FROM differences) AS MismatchCount,
                 (SELECT count(*)::int FROM dbo.InventoryLedger WHERE SourceType='Opening' AND UnitCost=0) AS MissingCostCount;
            """ + " " + comparison + " SELECT * FROM differences ORDER BY ProductId LIMIT 500", transaction: tx, cancellationToken: ct));
        var summary = await results.ReadSingleAsync<ReconciliationSummary>();
        var differences = (await results.ReadAsync<ShopInventoryMismatch>()).ToArray();
        await tx.CommitAsync(ct);
        return new(summary.CheckedAtUtc, summary.MismatchCount, summary.MissingCostCount, differences);
    }

    private static async Task<OpeningPlan> BuildPlanAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct)
    {
        var products = (await db.QueryAsync<ProductRow>(new CommandDefinition("""
            SELECT Id,ProductKey,Name,StockQuantity,COALESCE(Cost,0) AS UnitCost,TrackInventory,Deleted FROM dbo.Product
            """, transaction: tx, cancellationToken: ct))).ToDictionary(row => row.Id);
        var orders = (await db.QueryAsync<OpeningOrder>(new CommandDefinition("""
            SELECT o.Id,r.Decision FROM dbo.ShopOrder o LEFT JOIN dbo.OpeningOrderReview r ON r.ShopOrderId=o.Id
            WHERE o.OrderStatus IN (0,1) ORDER BY o.Id
            """, transaction: tx, cancellationToken: ct))).ToArray();
        var reserveIds = orders.Where(order => order.Decision == "Reserve").Select(order => order.Id).ToArray();
        var items = (await db.QueryAsync<OrderLine>(new CommandDefinition("""
            SELECT Id,ShopOrderId,ProductId,Quantity,IsBundle,BundleSnapshotJson,TrackInventorySnapshot,AttributeSnapshotJson
            FROM dbo.ShopOrderItem WHERE ShopOrderId=ANY(@reserveIds) ORDER BY Id
            """, new { reserveIds }, tx, cancellationToken: ct))).ToLookup(line => line.ShopOrderId);

        var hasLegacyTable = await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT to_regclass('dbo.hostedbundlereservation') IS NOT NULL
            """, transaction: tx, cancellationToken: ct));
        var legacy = (hasLegacyTable ? await db.QueryAsync<LegacyComponent>(new CommandDefinition("""
            SELECT ShopOrderId,ProductId,Quantity FROM dbo.HostedBundleReservation WHERE ShopOrderId=ANY(@reserveIds)
            """, new { reserveIds }, tx, cancellationToken: ct)) : []).ToLookup(row => row.ShopOrderId);

        var missing = orders.Where(order => order.Decision is null).Select(order => order.Id).ToList();
        var reservations = new List<OpeningReservation>();
        var snapshots = new List<LineSnapshot>();
        foreach (var orderId in reserveIds)
        {
            var resolved = ResolveOrder(orderId, items[orderId], legacy[orderId], products);
            if (resolved is null)
            {
                missing.Add(orderId);
                continue;
            }
            reservations.AddRange(resolved.Reservations);
            snapshots.AddRange(resolved.Snapshots);
        }

        var demand = reservations.GroupBy(row => row.ProductId)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Quantity));
        var lines = new List<ShopOpeningLine>();
        foreach (var product in products.Values.Where(product => product.TrackInventory && !product.Deleted).OrderBy(product => product.Id))
        {
            var reserved = demand.GetValueOrDefault(product.Id);
            if (product.StockQuantity < 0)
                throw Conflict($"商品 {product.Id} 的旧库存为负数，请先核对。", "invalid_state");
            if (product.StockQuantity == 0 && reserved == 0)
                continue;
            var onHand = product.StockQuantity + reserved;
            if (onHand > MaxInventoryValue)
                throw Conflict($"商品 {product.Id} 的期初数量超出范围。", "invalid_state");
            var amount = decimal.Round(onHand * product.UnitCost, 4, MidpointRounding.AwayFromZero);
            if (amount > MaxInventoryValue)
                throw Conflict($"商品 {product.Id} 的期初金额超出范围。", "invalid_state");
            lines.Add(new(product.Id, product.Name, product.StockQuantity, reserved, onHand, reserved, product.UnitCost, amount));
        }
        return new(orders, missing.ToArray(), lines.ToArray(), reservations, snapshots, products);
    }

    private static ResolvedOrder? ResolveOrder(long orderId, IEnumerable<OrderLine> source, IEnumerable<LegacyComponent> legacy,
        IReadOnlyDictionary<long, ProductRow> products)
    {
        var items = source.ToArray();
        if (items.Length == 0)
            return null;

        var bundleDemand = new Dictionary<long, decimal>();
        var tracked = new Dictionary<long, OpeningReservation>();
        var snapshots = new List<LineSnapshot>();
        foreach (var item in items)
        {
            if (item.ProductId is { } productId && !item.IsBundle && item.BundleSnapshotJson is null)
            {
                if (!TryResolveTracking(productId, item.TrackInventorySnapshot, products, out var track))
                    return null;
                if (track)
                    AddDemand(productId, item.Quantity, item.Id);
                if (item.TrackInventorySnapshot is null)
                    snapshots.Add(new(item.Id, false, null, track));
                continue;
            }

            if (item.ProductId is not null || (item.BundleSnapshotJson is not null && !item.IsBundle))
                return null;
            var modern = item.BundleSnapshotJson is not null;
            var raw = item.BundleSnapshotJson ?? item.AttributeSnapshotJson;
            if (raw is null)
                return null;
            BundlePart[]? parts;
            try { parts = JsonSerializer.Deserialize<BundlePart[]>(raw); }
            catch (JsonException) { return null; }
            if (parts is not { Length: > 0 })
                return null;

            var normalized = new List<BundlePart>(parts.Length);
            foreach (var part in parts)
            {
                if (part is null || part.Quantity <= 0 || decimal.Round(part.Quantity, 4) != part.Quantity
                    || part.Quantity > MaxInventoryValue || (modern && part.TrackInventory is null)
                    || !TryResolveTracking(part.ProductId, part.TrackInventory, products, out var track))
                    return null;
                var quantity = part.Quantity * item.Quantity;
                bundleDemand[part.ProductId] = bundleDemand.GetValueOrDefault(part.ProductId) + quantity;
                if (track)
                    AddDemand(part.ProductId, quantity, item.Id);
                normalized.Add(part with { TrackInventory = track });
            }

            var bundleTracksInventory = normalized.Any(part => part.TrackInventory == true);
            if (item.TrackInventorySnapshot is { } saved && saved != bundleTracksInventory)
                return null;
            if (!modern || item.TrackInventorySnapshot is null)
                snapshots.Add(new(item.Id, true, JsonSerializer.Serialize(normalized), bundleTracksInventory));
        }

        var legacyRows = legacy.ToArray();
        if (legacyRows.Length != bundleDemand.Count ||
            legacyRows.Any(row => !bundleDemand.TryGetValue(row.ProductId, out var quantity) || quantity != row.Quantity))
            return null;
        return new(tracked.Values.ToArray(), snapshots.ToArray());

        void AddDemand(long productId, decimal quantity, long itemId)
        {
            var previous = tracked.GetValueOrDefault(productId);
            tracked[productId] = previous is null
                ? new(orderId, productId, itemId, quantity)
                : previous with { Quantity = previous.Quantity + quantity };
        }
    }

    private static bool TryResolveTracking(long productId, bool? snapshot,
        IReadOnlyDictionary<long, ProductRow> products, out bool track)
    {
        track = false;
        if (!products.TryGetValue(productId, out var product) || product.Deleted ||
            (snapshot is not null && snapshot.Value != product.TrackInventory))
            return false;
        track = snapshot ?? product.TrackInventory;
        return true;
    }

    private static async Task ApplyAsync(NpgsqlConnection db, NpgsqlTransaction tx, long warehouseId,
        Guid shopKey, OpeningPlan plan, Guid actor, CancellationToken ct)
    {
        foreach (var snapshot in plan.Snapshots.OrderBy(line => line.Id))
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrderItem SET IsBundle=@IsBundle,BundleSnapshotJson=@BundleSnapshotJson,
                    TrackInventorySnapshot=@TrackInventorySnapshot WHERE Id=@Id
                """, snapshot, tx, cancellationToken: ct));

        foreach (var line in plan.Lines)
        {
            var productKey = plan.Products[line.ProductId].ProductKey;
            await db.ExecuteAsync(new CommandDefinition("""
                SELECT * FROM dbo.inventory_post(@ProductId,@warehouseId,@QuantityOnHand,@UnitCost,
                    'Opening',@shopKey,@productKey,@key,@actor,@remark)
                """, new
                {
                    line.ProductId, warehouseId, line.QuantityOnHand, line.UnitCost, shopKey, productKey,
                    key = $"Opening:{line.ProductId}:{warehouseId}", actor, remark = line.UnitCost == 0 ? "待核实成本" : null
                }, tx, cancellationToken: ct));
        }

        foreach (var reservation in plan.Reservations.OrderBy(row => row.ProductId).ThenBy(row => row.ShopOrderId))
        {
            var changed = await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.InventoryReservation(ReservationKey,ProductId,WarehouseId,ShopOrderId,ShopOrderItemId,
                    Quantity,Status,ExpiresOnUtc,AvailableAfter)
                VALUES(@reservationKey,@ProductId,@warehouseId,@ShopOrderId,@ShopOrderItemId,@Quantity,0,NULL,@available)
                ON CONFLICT(ShopOrderId,ProductId) DO NOTHING
                """, new
                {
                    reservationKey = ReservationKey(shopKey, reservation.ShopOrderId, reservation.ProductId),
                    reservation.ProductId, warehouseId, reservation.ShopOrderId, reservation.ShopOrderItemId,
                    reservation.Quantity, available = plan.Products[reservation.ProductId].StockQuantity
                }, tx, cancellationToken: ct));
            if (changed != 1)
                throw Conflict("待交割订单已有预留，请核对后重试。", "opening_existing_ledger");

            // Opening migration backfills the already-deducted holds without refreshing the cache per reservation.
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.InventoryBalance SET QuantityReserved=QuantityReserved+@Quantity,UpdatedOnUtc=CURRENT_TIMESTAMP
                WHERE ProductId=@ProductId AND WarehouseId=@warehouseId
                """, new { reservation.Quantity, reservation.ProductId, warehouseId }, tx, cancellationToken: ct));
        }

        await db.ExecuteAsync(new CommandDefinition("""
            SELECT dbo.sync_product_stock(p.Id) FROM dbo.Product p WHERE p.Id=ANY(@ids) ORDER BY p.Id
            """, new { ids = plan.Lines.Select(line => line.ProductId).ToArray() }, tx, cancellationToken: ct));
    }

    private static async Task VerifyAppliedAsync(NpgsqlConnection db, NpgsqlTransaction tx, long warehouseId,
        ShopOpeningLine[] lines, CancellationToken ct)
    {
        var actual = (await db.QueryAsync<AppliedBalance>(new CommandDefinition("""
            SELECT p.Id AS ProductId,p.StockQuantity,b.WarehouseId,b.QuantityOnHand,b.QuantityReserved,b.InventoryAmount
            FROM dbo.InventoryBalance b JOIN dbo.Product p ON p.Id=b.ProductId
            WHERE p.TrackInventory AND NOT p.Deleted
              AND (b.QuantityOnHand<>0 OR b.QuantityReserved<>0 OR b.InventoryAmount<>0)
            """, transaction: tx, cancellationToken: ct))).ToLookup(row => row.ProductId);
        if (actual.Count != lines.Length)
            throw Conflict("期初库存余额与预览不一致，请核对已有余额。", "invalid_state");
        foreach (var line in lines)
        {
            var balances = actual[line.ProductId].ToArray();
            if (balances.Length != 1 || balances[0] != new AppliedBalance(line.ProductId, line.StockQuantity,
                    warehouseId, line.QuantityOnHand, line.QuantityReserved, line.Amount))
                throw Conflict($"商品 {line.ProductId} 的期初数量或金额核对失败。", "invalid_state");
        }
    }

    private static async Task<long?> ResolveWarehouseAsync(NpgsqlConnection db, NpgsqlTransaction tx, string code, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<WarehouseRow>(new CommandDefinition("""
            SELECT Id,IsActive FROM dbo.Warehouse WHERE Code=@code
            """, new { code }, tx, cancellationToken: ct));
        if (row is null && code != "MAIN")
            throw new ShopOperationException("期初仓库不存在。", 404, "not_found");
        if (row is { IsActive: false })
            throw Conflict("期初仓库已停用。", "invalid_state");
        return row?.Id;
    }

    private static Task<bool> HasFulfilmentAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.SalesDeliveryItem i JOIN dbo.SalesDelivery d ON d.Id=i.SalesDeliveryId
                WHERE d.Status IN (1,2))
            """, transaction: tx, cancellationToken: ct));

    private static async Task<OpeningSnapshot> ReadSnapshotAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct)
    {
        var json = await db.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT a.AfterJson::text FROM dbo.DocumentAudit a JOIN dbo.ShopInstance s ON s.Id=1 AND s.ShopInstanceKey=a.EntityId
            WHERE a.EntityType=@entityType AND a.Action=@action ORDER BY a.Id DESC LIMIT 1
            """, new { entityType = EntityType, action = ApplyAction }, tx, cancellationToken: ct));
        if (json is null)
            throw Conflict("找不到已交割店铺的期初快照，请执行库存对账。", "invalid_state");
        return JsonSerializer.Deserialize<OpeningSnapshot>(json)!;
    }

    private static ShopOpeningResult Summarize(OpeningPlan plan, bool dryRun) => new(dryRun, plan.Lines.Length,
        plan.Orders.Length, plan.Orders.Count(order => order.Decision == "Reserve" && !plan.UnreviewedIds.Contains(order.Id)),
        plan.Orders.Count(order => order.Decision is "Ignore" or "AlreadyShipped"), plan.UnreviewedIds.Length,
        plan.Reservations.Count, plan.Lines.Sum(line => line.QuantityOnHand), plan.Lines.Sum(line => line.Amount),
        plan.Lines.Count(line => line.UnitCost == 0), plan.Lines.Take(200).ToArray());

    private static Guid ReservationKey(Guid shopKey, long orderId, long productId)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{shopKey:N}:Opening:{orderId}:{productId}")));
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes.AsSpan(0, 16), bigEndian: true);
    }

    private static ShopOperationException Invalid(string message) => new(message, 400);
    private static ShopOperationException Conflict(string message, string type) => new(message, 409, type);

    private sealed record ReviewOrder(Guid ShopOrderKey, string OrderNumber, decimal PayableAmount,
        string? Decision, string? Reason, DateTime CreatedOnUtc);
    private sealed record OpeningOrder(long Id, string? Decision);
    private sealed record ProductRow(long Id, Guid ProductKey, string Name, decimal StockQuantity, decimal UnitCost,
        bool TrackInventory, bool Deleted);
    private sealed record OrderLine(long Id, long ShopOrderId, long? ProductId, decimal Quantity, bool IsBundle,
        string? BundleSnapshotJson, bool? TrackInventorySnapshot, string? AttributeSnapshotJson);
    private sealed record LegacyComponent(long ShopOrderId, long ProductId, long Quantity);
    private sealed record BundlePart(long ProductId, string? Name, decimal Quantity, bool? TrackInventory);
    private sealed record OpeningReservation(long ShopOrderId, long ProductId, long ShopOrderItemId, decimal Quantity);
    private sealed record LineSnapshot(long Id, bool IsBundle, string? BundleSnapshotJson, bool TrackInventorySnapshot);
    private sealed record ResolvedOrder(OpeningReservation[] Reservations, LineSnapshot[] Snapshots);
    private sealed record OpeningPlan(OpeningOrder[] Orders, long[] UnreviewedIds, ShopOpeningLine[] Lines,
        List<OpeningReservation> Reservations, List<LineSnapshot> Snapshots, Dictionary<long, ProductRow> Products);
    private sealed record OpeningSnapshot(string WarehouseCode, ShopOpeningResult Result, ShopOpeningLine[] Lines, DateOnly? OpeningDate = null);
    private sealed record AppliedBalance(long ProductId, decimal StockQuantity, long WarehouseId,
        decimal QuantityOnHand, decimal QuantityReserved, decimal InventoryAmount);
    private sealed record WarehouseRow(long Id, bool IsActive);
    private sealed record ReconciliationSummary(DateTime CheckedAtUtc, int MismatchCount, int MissingCostCount);
}
