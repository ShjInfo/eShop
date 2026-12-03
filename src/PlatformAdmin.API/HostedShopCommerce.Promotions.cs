using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    private sealed record BundleComponentRow(long BundleId, string BundleName, decimal TotalPrice, int CartQuantity,
        int ProductId, string ProductName, int ComponentQuantity, int AvailableStock, bool Available, bool AllowsCoupons, bool TrackInventory);
    private sealed record CartCoupon(bool IsPercentage, decimal Discount);

    private const string BundleColumns = """
            SELECT b.Id BundleId,b.Name BundleName,COALESCE((SELECT t.UnitPrice FROM dbo.ShopBundlePriceTier t
                WHERE t.BundleId=b.Id AND t.MinimumQuantity<={0} ORDER BY t.MinimumQuantity DESC LIMIT 1),b.TotalPrice) TotalPrice,{0} CartQuantity,
            p.Id::int ProductId,p.Name ProductName,l.Quantity ComponentQuantity,
            FLOOR(LEAST(CASE WHEN (SELECT InventoryEnabled FROM dbo.ShopInstance WHERE Id=1)
                THEN COALESCE((SELECT b.QuantityAvailable FROM dbo.InventoryBalance b JOIN dbo.Warehouse w ON w.Id=b.WarehouseId
                    WHERE b.ProductId=p.Id AND w.IsDefault AND w.IsActive),0)
                ELSE p.StockQuantity END,2147483647))::int AvailableStock,
            (p.Published AND NOT p.Deleted) Available,
            COALESCE((p.VariantConfiguration->>'AllowsCoupons')::boolean,true) AllowsCoupons,p.TrackInventory
        """;

    public async Task<StoreBundleOption[]> GetBundlesAsync(CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        var inventoryEnabled = await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT InventoryEnabled FROM dbo.ShopInstance WHERE Id=1", cancellationToken: ct));
        var sql = string.Format(BundleColumns, "0") + "\n" + """
            FROM dbo.ShopBundle b JOIN dbo.ShopBundleLine l ON l.BundleId=b.Id
            JOIN dbo.Product p ON p.Id=l.ProductId ORDER BY b.Id DESC,p.Id
            """;
        var rows = await db.QueryAsync<BundleComponentRow>(new CommandDefinition(sql, cancellationToken: ct));
        return rows.GroupBy(row => row.BundleId).Where(group => group.All(row => row.Available))
            .Select(group =>
            {
                var first = group.First();
                return new StoreBundleOption(group.Key, first.BundleName, first.TotalPrice,
                    BundleAvailableStock(group, inventoryEnabled), Components(group));
            }).ToArray();
    }

    private static StoreBundleComponent[] Components(IEnumerable<BundleComponentRow> rows)
        => rows.Select(row => new StoreBundleComponent(row.ProductId, row.ProductName, row.ComponentQuantity)
            { TrackInventory = row.TrackInventory }).ToArray();

    private static int BundleAvailableStock(IEnumerable<BundleComponentRow> rows, bool inventoryEnabled)
        => rows.Where(row => !inventoryEnabled || row.TrackInventory)
            .Select(row => row.AvailableStock / row.ComponentQuantity).DefaultIfEmpty(int.MaxValue).Min();

    private static async Task AddBundleLinesAsync(NpgsqlConnection db, NpgsqlTransaction tx, string subject,
        List<StoreCartLine> items, bool inventoryEnabled, CancellationToken ct)
    {
        var sql = string.Format(BundleColumns, "i.Quantity") + "\n" + """
            FROM dbo.HostedCartBundle i JOIN dbo.ShopBundle b ON b.Id=i.BundleId
            JOIN dbo.ShopBundleLine l ON l.BundleId=b.Id JOIN dbo.Product p ON p.Id=l.ProductId
            WHERE i.Subject=@subject ORDER BY b.Id,p.Id
            """;
        var rows = (await db.QueryAsync<BundleComponentRow>(new CommandDefinition(sql, new { subject }, tx, cancellationToken: ct))).AsList();
        var cartBundles = await db.QueryAsync<(long Id, int Quantity)>(new CommandDefinition(
            "SELECT BundleId,Quantity FROM dbo.HostedCartBundle WHERE Subject=@subject ORDER BY BundleId",
            new { subject }, tx, cancellationToken: ct));
        var groups = rows.ToLookup(row => row.BundleId);
        var available = items.GroupBy(line => line.ProductId).ToDictionary(group => group.Key, group => group.First().AvailableStock);
        foreach (var row in rows) available.TryAdd(row.ProductId, row.AvailableStock);
        foreach (var bundle in cartBundles)
        {
            var parts = groups[bundle.Id];
            var first = parts.FirstOrDefault();
            items.Add(first is null
                ? new(0, Guid.Empty, "套餐已删除", 0, bundle.Quantity, 0, false, true, false) { BundleId = bundle.Id }
                : new(0, Guid.Empty, first.BundleName, first.TotalPrice, bundle.Quantity,
                    BundleAvailableStock(parts, inventoryEnabled), parts.All(row => row.Available), false, true)
                {
                    BundleId = bundle.Id,
                    Components = Components(parts),
                    AllowsCoupons = parts.All(row => row.AllowsCoupons)
                });
        }
        var shortage = items.SelectMany(line => Demand(line, inventoryEnabled)).GroupBy(line => line.ProductId)
            .Where(group => group.Sum(line => line.Quantity) > available[group.Key]).Select(group => group.Key).ToHashSet();
        for (var index = 0; index < items.Count; index++)
        {
            var line = items[index];
            if (Demand(line, inventoryEnabled).Any(part => shortage.Contains(part.ProductId)))
                items[index] = line with { SharedStockShortage = true };
        }
    }

    private static IEnumerable<(int ProductId, long Quantity)> Demand(StoreCartLine line, bool inventoryEnabled)
        => line.BundleId is null
            ? inventoryEnabled && !line.TrackInventory ? [] : [(line.ProductId, line.Quantity)]
            : line.Components.Where(part => !inventoryEnabled || part.TrackInventory)
                .Select(part => (part.ProductId, (long)part.Quantity * line.Quantity));

    private static async Task<StoreCart> PriceAsync(NpgsqlConnection db, NpgsqlTransaction tx, string subject,
        StoreCart cart, bool lockCoupon, CancellationToken ct)
    {
        var code = await db.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT CouponCode FROM dbo.HostedCart WHERE Subject=@subject", new { subject }, tx, cancellationToken: ct));
        if (code is not null)
        {
            var coupon = await db.QuerySingleOrDefaultAsync<CartCoupon>(new CommandDefinition(
                "SELECT IsPercentage,Discount FROM dbo.ShopCoupon c WHERE Code=@code AND Enabled AND NOT EXISTS(SELECT 1 FROM dbo.ShopCouponClaimRule r WHERE r.CouponId=c.Id)" + (lockCoupon ? " FOR SHARE" : ""),
                new { code }, tx, cancellationToken: ct));
            var eligible = cart.Items.Where(line => line.AllowsCoupons && line.Problem is null).Sum(line => line.Total);
            var problem = coupon is null ? "优惠券已停用或不存在，请移除后重试。"
                : eligible <= 0 ? "购物车中没有可使用此券的商品，请移除优惠券或调整商品。" : null;
            var discount = problem is null
                ? decimal.Round(coupon!.IsPercentage ? eligible * coupon.Discount / 100 : Math.Min(eligible, coupon.Discount),
                    2, MidpointRounding.AwayFromZero)
                : 0;
            cart = cart with { CouponCode = code, CouponProblem = problem, CouponDiscount = discount };
        }
        var quote = new
        {
            cart.CurrencyCode, cart.CouponCode, cart.CouponDiscount,
            Lines = cart.Items.Select(line => new { line.ProductId, line.ProductKey, line.BundleId, line.Name, line.UnitPrice, line.Quantity, line.Components, line.Attributes })
        };
        var physicalVersions = cart.Items.Where(line => line.PhysicalGood is not null).Select(line => line.PhysicalGood!.VersionId).ToArray();
        var localVersions = cart.Items.Where(line => line.LocalTerms is not null).Select(line => line.LocalTerms!.Revision).ToArray();
        var payload = localVersions.Length != 0 ? JsonSerializer.SerializeToUtf8Bytes(new { quote, physicalVersions, localVersions })
            : physicalVersions.Length == 0 ? JsonSerializer.SerializeToUtf8Bytes(quote)
                : JsonSerializer.SerializeToUtf8Bytes(new { quote, physicalVersions });
        return cart with { Quote = Convert.ToHexString(SHA256.HashData(payload)) };
    }

    public async Task<StoreCouponGrant[]> ReadClaimedCouponsAsync(Guid person,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return (await ShopPos.ReadClaimedCouponsAsync(db,person,ct))
            .Select(grant=>new StoreCouponGrant(grant.Code,grant.ExpiresOnUtc)).ToArray();
    }

    public async Task<StoreCouponGrant[]> ReadCouponWalletAsync(Guid person,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        var rows = (await db.QueryAsync<CouponWalletRow>(new CommandDefinition("""
            SELECT 'G-'||upper(replace(g.GrantKey::text,'-','')) Code,r.ExpiresOnUtc,c.Name,
                CASE WHEN g.UsedOrderId IS NOT NULL THEN 'used'
                    WHEN r.ExpiresOnUtc<=statement_timestamp() THEN 'expired'
                    WHEN NOT c.Enabled OR r.StartsOnUtc>statement_timestamp() THEN 'unavailable' ELSE 'available' END Status
            FROM dbo.ShopCouponGrant g JOIN dbo.ShopCoupon c ON c.Id=g.CouponId
            JOIN dbo.ShopCouponClaimRule r ON r.CouponId=c.Id
            JOIN dbo.ShopInstance s ON s.Id=1 AND s.GlobalShopId=g.ShopId
            WHERE g.PersonId=@person AND g.SourceTaskId IS NULL ORDER BY g.GrantedOnUtc DESC,g.GrantKey
            """,new {person},cancellationToken:ct))).ToArray();
        var history = await ReadCouponUsesAsync(db, person, ct);
        return rows.Select(row => new StoreCouponGrant(row.Code,row.ExpiresOnUtc) { Name=row.Name,Status=row.Status,History = history.GetValueOrDefault(row.Code) ?? [] }).ToArray();
    }

    private sealed record CouponWalletRow(string Code,DateTime ExpiresOnUtc,string Name,string Status);
    private sealed record CouponUseRow(string Code,string OrderNumber,decimal Discount,DateTime UsedOnUtc,DateTime? RestoredOnUtc);
    private static async Task<Dictionary<string,StoreCouponUse[]>> ReadCouponUsesAsync(NpgsqlConnection db,Guid person,CancellationToken ct)
    {
        var rows = await db.QueryAsync<CouponUseRow>(new CommandDefinition("""
            SELECT 'G-'||upper(replace(g.GrantKey::text,'-','')) Code,o.OrderNumber,u.Discount,u.UsedOnUtc,u.RestoredOnUtc
            FROM dbo.ShopCouponGrant g JOIN dbo.ShopCouponGrantUse u ON u.GrantKey=g.GrantKey
            JOIN dbo.ShopOrder o ON o.Id=u.OrderId
            JOIN dbo.ShopInstance s ON s.Id=1 AND s.GlobalShopId=g.ShopId
            WHERE g.PersonId=@person ORDER BY u.UsedOnUtc DESC,u.OrderId DESC
            """,new {person},cancellationToken:ct));
        return rows.GroupBy(row=>row.Code).ToDictionary(group=>group.Key,
            group=>group.Select(row=>new StoreCouponUse(row.OrderNumber,row.Discount,row.UsedOnUtc,row.RestoredOnUtc)).ToArray());
    }

    public async Task<StoreCouponGrant> ClaimCouponAsync(Guid person, StoreCouponClaim request, CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        var grant=await ShopPos.ClaimCouponAsync(db,person,request.Code,request.RequestKey,ct);
        return new(grant.Code,grant.ExpiresOnUtc);
    }

    public async Task<StoreCart> ChangeCouponAsync(string subject, StoreCouponChange change, CancellationToken ct)
    {
        var code = change.Code?.Trim().ToUpperInvariant();
        if (code is { Length: > 50 }) throw new ShopRegistrationException("优惠券码最多 50 字。", 400);
        if (string.IsNullOrEmpty(code)) code = null;
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var revision = await LockCartAsync(db, tx, subject, ct);
        if (change.ExpectedRevision != revision) throw new ShopRegistrationException("购物车已变化，请刷新后重试。", 409);
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.HostedCart SET CouponCode=@code,Revision=Revision+1 WHERE Subject=@subject",
            new { subject, code }, tx, cancellationToken: ct));
        var cart = await ReadAsync(db, tx, subject, revision + 1, ct);
        if (cart.CouponProblem is { } error) throw new ShopRegistrationException(error, 409);
        await tx.CommitAsync(ct);
        return cart;
    }

    private static async Task LockCheckoutItemsAsync(NpgsqlConnection db, NpgsqlTransaction tx, string subject, CancellationToken ct)
    {
        await db.QueryAsync<long>(new CommandDefinition("""
            SELECT b.Id FROM dbo.ShopBundle b JOIN dbo.HostedCartBundle i ON i.BundleId=b.Id
            WHERE i.Subject=@subject ORDER BY b.Id FOR SHARE OF b
            """, new { subject }, tx, cancellationToken: ct));
        await db.QueryAsync<long>(new CommandDefinition("""
            SELECT p.Id FROM dbo.Product p WHERE p.Id IN (
                SELECT ProductId FROM dbo.HostedCartItem WHERE Subject=@subject
                UNION
                SELECT l.ProductId FROM dbo.ShopBundleLine l JOIN dbo.HostedCartBundle i ON i.BundleId=l.BundleId WHERE i.Subject=@subject
            ) ORDER BY p.Id FOR UPDATE
            """, new { subject }, tx, cancellationToken: ct));
    }

    private async Task<StoreCart> ChangeBundleAsync(NpgsqlConnection db, NpgsqlTransaction tx, string subject,
        long bundleId, int quantity, long revision, CancellationToken ct)
    {
        var args = new { subject, bundleId, quantity };
        var previous = await db.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT Quantity FROM dbo.HostedCartBundle WHERE Subject=@subject AND BundleId=@bundleId",
            args, tx, cancellationToken: ct));
        if (quantity == 0)
            await db.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.HostedCartBundle WHERE Subject=@subject AND BundleId=@bundleId",
                args, tx, cancellationToken: ct));
        else
        {
            if (previous == 0 && await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT ((SELECT COUNT(*) FROM dbo.HostedCartItem WHERE Subject=@subject)
                    +(SELECT COUNT(*) FROM dbo.HostedCartBundle WHERE Subject=@subject))::int
                """, args, tx, cancellationToken: ct)) >= 100)
                throw new ShopRegistrationException("本店购物车最多保存 100 种商品或套餐。", 400);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.HostedCartBundle(Subject,BundleId,Quantity) VALUES(@subject,@bundleId,@quantity)
                ON CONFLICT(Subject,BundleId) DO UPDATE SET Quantity=EXCLUDED.Quantity
                """, args, tx, cancellationToken: ct));
        }
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.HostedCart SET Revision=Revision+1 WHERE Subject=@subject",
            args, tx, cancellationToken: ct));
        var cart = await ReadAsync(db, tx, subject, revision + 1, ct);
        if (quantity > previous && cart.Items.Single(line => line.BundleId == bundleId).Problem is { } problem)
            throw new ShopRegistrationException(problem, 409);
        await tx.CommitAsync(ct);
        return cart;
    }

    private static async Task SaveOrderItemsAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId,
        List<StoreCartLine> items, bool inventoryEnabled, CancellationToken ct)
    {
        foreach (var line in items)
        {
            var isBundle = line.BundleId is not null;
            var trackInventory = isBundle ? line.Components.Any(part => part.TrackInventory) : line.TrackInventory;
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal,
                    AttributeSnapshotJson,IsBundle,BundleSnapshotJson,TrackInventorySnapshot,PhysicalGoodVersionId,LocalTermsJson)
                VALUES(@orderId,@productId,@ProductKey,@Name,@UnitPrice,@Quantity,@Total,
                    @attributes,@isBundle,@bundleSnapshot,@trackInventory,@physicalGoodVersionId,CAST(@localTerms AS jsonb))
                """, new
            {
                orderId,
                productId = isBundle ? (int?)null : line.ProductId,
                line.ProductKey, line.Name, line.UnitPrice, line.Quantity, line.Total,
                attributes = line.Attributes.Length > 0 ? JsonSerializer.Serialize(line.Attributes) : null,
                isBundle, trackInventory, physicalGoodVersionId = line.PhysicalGood?.VersionId,
                localTerms = line.LocalTerms is not null ? JsonSerializer.Serialize(line.LocalTerms) : null,
                bundleSnapshot = isBundle ? JsonSerializer.Serialize(line.Components.Select(part =>
                    new BundleInventoryComponent(part.ProductId, part.Name, part.Quantity, part.TrackInventory))) : null
            }, tx, cancellationToken: ct));
        }

        foreach (var group in items.Where(line => line.BundleId is not null)
                     .SelectMany(line => Demand(line, false)).GroupBy(line => line.ProductId))
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.HostedBundleReservation(ShopOrderId,ProductId,Quantity) VALUES(@orderId,@ProductId,@Quantity)
                """, new { orderId, ProductId = group.Key, Quantity = group.Sum(part => part.Quantity) }, tx, cancellationToken: ct));

        var demand = items.SelectMany(line => Demand(line, inventoryEnabled)).GroupBy(line => line.ProductId)
            .OrderBy(group => group.Key).ToArray();
        if (!inventoryEnabled)
        {
            foreach (var group in demand)
                if (await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.Product SET StockQuantity=StockQuantity-@Quantity,UpdatedOnUtc=CURRENT_TIMESTAMP
                    WHERE Id=@ProductId AND StockQuantity>=@Quantity
                    """, new { ProductId = group.Key, Quantity = group.Sum(part => part.Quantity) }, tx, cancellationToken: ct)) == 0)
                    throw new ShopRegistrationException("商品库存不足，请减少数量。",409);
            return;
        }

        if (demand.Length == 0)
            return;

        var warehouseId = await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT Id FROM dbo.Warehouse WHERE IsDefault AND IsActive ORDER BY Id LIMIT 1
            """, transaction: tx, cancellationToken: ct));
        if (warehouseId is null)
        {
            System.Diagnostics.Trace.TraceError("P0-04: default warehouse missing for checkout order {0}.", orderId);
            throw new ShopOperationException("店铺库存仓库暂不可用。", 503, "platform_unavailable");
        }

        foreach (var group in demand)
        {
            try
            {
                await db.ExecuteAsync(new CommandDefinition("""
                    SELECT * FROM dbo.inventory_reserve(@orderId,NULL,@productId,@warehouseId,@quantity,
                        (SELECT StockPaymentDeadline FROM dbo.ShopOrder WHERE Id=@orderId))
                    """, new { orderId, productId = group.Key, warehouseId, quantity = group.Sum(part => part.Quantity) },
                    tx, cancellationToken: ct));
            }
            catch (PostgresException error) when (error.SqlState == "P0001" && error.MessageText == "insufficient_stock")
            {
                throw new ShopRegistrationException("商品库存不足，请减少数量。", 409);
            }
        }
    }

    private static async Task ReleaseOrderStockAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, CancellationToken ct)
    {
        var reservations = (await db.QueryAsync<CancellationReservation>(new CommandDefinition("""
            SELECT r.Id,r.ProductId,r.Status,r.Quantity,
                EXISTS(SELECT 1 FROM dbo.InventoryLedger l
                       WHERE l.IdempotencyKey LIKE ('Consume:' || r.Id || ':%')) AS HasConsumption
            FROM dbo.InventoryReservation r WHERE r.ShopOrderId=@orderId
            ORDER BY r.ProductId,r.WarehouseId
            """, new { orderId }, tx, cancellationToken: ct))).AsList();
        if (reservations.Any(reservation => reservation.Status == 1 || reservation.HasConsumption))
            throw InvalidCancellation("订单已发货，不能整单取消。");
        if (await ShopSales.IsNonStockOrderAsync(db,tx,orderId,ct))
        {
            if (reservations.Count!=0) throw MissingReservation(orderId);
            return;
        }

        var lines = await db.QueryAsync<CancellationLine>(new CommandDefinition("""
            SELECT ProductId,Quantity,IsBundle,BundleSnapshotJson,TrackInventorySnapshot
            FROM dbo.ShopOrderItem WHERE ShopOrderId=@orderId
            """, new { orderId }, tx, cancellationToken: ct));
        var expected = new Dictionary<long, decimal>();
        foreach (var line in lines)
        {
            if (line.TrackInventorySnapshot is null)
                throw MissingReservation(orderId);
            if (line.IsBundle)
            {
                BundleInventoryComponent[]? parts;
                try
                {
                    parts = JsonSerializer.Deserialize<BundleInventoryComponent[]>(line.BundleSnapshotJson ?? "null");
                }
                catch (JsonException)
                {
                    throw MissingReservation(orderId);
                }
                if (parts is not { Length: > 0 } || parts.Any(part => part is null || part.ProductId <= 0 || part.Quantity <= 0)
                    || line.TrackInventorySnapshot.Value != parts.Any(part => part.TrackInventory))
                    throw MissingReservation(orderId);
                foreach (var part in parts.Where(part => part.TrackInventory))
                    expected[part.ProductId] = expected.GetValueOrDefault(part.ProductId) + part.Quantity * line.Quantity;
            }
            else if (line.ProductId is { } productId && line.TrackInventorySnapshot.Value)
            {
                expected[productId] = expected.GetValueOrDefault(productId) + line.Quantity;
            }
            else if (line.ProductId is null)
            {
                throw MissingReservation(orderId);
            }
        }

        if (reservations.Count != expected.Count || reservations.Any(reservation =>
                !expected.TryGetValue(reservation.ProductId, out var quantity)
                || (reservation.Status == 0 && reservation.Quantity != quantity)))
            throw MissingReservation(orderId);

        foreach (var reservation in reservations.Where(reservation => reservation.Status == 0))
            await db.ExecuteAsync(new CommandDefinition("""
                SELECT dbo.inventory_release(@Id,@ProductId,'cancel')
                """, reservation, tx, cancellationToken: ct));
    }

    private static ShopOperationException MissingReservation(long orderId)
    {
        System.Diagnostics.Trace.TraceError("P0-04: missing or inconsistent inventory reservation for order {0}.", orderId);
        return InvalidCancellation("订单库存预留异常，请联系店主核对后重试。");
    }

    private static ShopOperationException InvalidCancellation(string message)
        => new(message, 409, "invalid_state");

    private sealed record BundleInventoryComponent(int ProductId, string Name, int Quantity, bool TrackInventory);
    private sealed record CancellationLine(long? ProductId, decimal Quantity, bool IsBundle,
        string? BundleSnapshotJson, bool? TrackInventorySnapshot);
    private sealed record CancellationReservation(long Id, long ProductId, short Status, decimal Quantity, bool HasConsumption);


    private static async Task RestoreStockAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, CancellationToken ct)
    {
        const string demand = """
            SELECT ProductId, SUM(Quantity) Quantity FROM (
                SELECT ProductId, Quantity FROM dbo.ShopOrderItem WHERE ShopOrderId=@orderId AND ProductId IS NOT NULL
                UNION ALL
                SELECT ProductId, Quantity FROM dbo.HostedBundleReservation WHERE ShopOrderId=@orderId
            ) lines GROUP BY ProductId
            """;
        await db.QueryAsync<long>(new CommandDefinition(
            $"SELECT p.Id FROM dbo.Product p JOIN ({demand}) d ON d.ProductId=p.Id ORDER BY p.Id FOR UPDATE OF p",
            new { orderId }, tx, cancellationToken: ct));
        await db.ExecuteAsync(new CommandDefinition($"""
            UPDATE dbo.Product p SET StockQuantity=p.StockQuantity+d.Quantity,UpdatedOnUtc=CURRENT_TIMESTAMP
            FROM ({demand}) d WHERE d.ProductId=p.Id
            """, new { orderId }, tx, cancellationToken: ct));
    }
}
