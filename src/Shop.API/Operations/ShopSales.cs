using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopSales
{
    private const string OrderColumns = """
        o.Id,o.ShopOrderKey,o.OrderNumber,o.CurrencyCode,o.PayableAmount,
        o.OrderStatus::int AS OrderStatus,o.PaymentStatus::int AS PaymentStatus,
        o.DeliveryStatus::int AS DeliveryStatus,o.CreatedOnUtc,o.CompletedOnUtc
        """;
    private const string DeliveryItemsSql = """
        SELECT i.Id,d.Id AS DeliveryId,d.DeliveryNumber,d.WarehouseId,i.ShopOrderItemId,i.Quantity,
               COALESCE(r.Quantity,0) AS ReturnedQuantity,i.Quantity-COALESCE(r.Quantity,0) AS AvailableToReturn,
               i.CostAmount,d.DeliveredOnUtc,d.Carrier,d.TrackingNumber
        FROM dbo.SalesDeliveryItem i JOIN dbo.SalesDelivery d ON d.Id=i.SalesDeliveryId
        LEFT JOIN LATERAL (
            SELECT sum(ri.Quantity) AS Quantity FROM dbo.SalesReturnItem ri
            JOIN dbo.SalesReturn h ON h.Id=ri.SalesReturnId
            WHERE ri.SalesDeliveryItemId=i.Id AND h.Status=1
        ) r ON true
        WHERE d.ShopOrderId=@orderId AND d.Status=1
        """;
    private const string ReturnColumns = """
        r.Id,r.ReturnKey,r.ReturnNumber,r.ShopOrderId,r.WarehouseId,r.RefundStatus::int AS RefundStatus,
        r.Reason,r.CreatedOnUtc,
        COALESCE((SELECT sum(i.Quantity) FROM dbo.SalesReturnItem i WHERE i.SalesReturnId=r.Id),0) AS Quantity,
        COALESCE((SELECT sum(l.CostAmount) FROM dbo.SalesReturnLine l WHERE l.SalesReturnId=r.Id),0) AS CostAmount
        """;

    public static async Task<ShopSalesPage<ShopSalesOrder>> GetOrdersAsync(NpgsqlConnection db, int? status,
        int? paymentStatus, int? deliveryStatus, string? search, DateTimeOffset? from, DateTimeOffset? to,
        int pageIndex, int pageSize, CancellationToken ct)
    {
        if (status is < 0 or > short.MaxValue || paymentStatus is < 0 or > short.MaxValue ||
            deliveryStatus is < 0 or > 2 || from > to)
            throw Invalid("订单筛选条件无效。");
        var offset = PageOffset(pageIndex, ref pageSize);
        const string filter = """
             FROM dbo.ShopOrder o
             WHERE (@status IS NULL OR o.OrderStatus=@status)
               AND (@paymentStatus IS NULL OR o.PaymentStatus=@paymentStatus)
               AND (@deliveryStatus IS NULL OR o.DeliveryStatus=@deliveryStatus)
               AND (@search IS NULL OR strpos(lower(o.OrderNumber),lower(@search))>0)
               AND (@fromUtc IS NULL OR o.CreatedOnUtc>=@fromUtc)
               AND (@toUtc IS NULL OR o.CreatedOnUtc<=@toUtc)
            """;
        using var results = await db.QueryMultipleAsync(new CommandDefinition(
            "SELECT count(*) " + filter + "; SELECT " + OrderColumns + " " + filter +
            " ORDER BY o.CreatedOnUtc DESC,o.Id DESC OFFSET @offset LIMIT @pageSize",
            new { status, paymentStatus, deliveryStatus, search = string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
                fromUtc = from?.ToUniversalTime(), toUtc = to?.ToUniversalTime(), offset, pageSize }, cancellationToken: ct));
        var count = await results.ReadSingleAsync<long>();
        return new(pageIndex, pageSize, count, (await results.ReadAsync<ShopSalesOrder>()).ToArray());
    }

    public static async Task<ShopSalesOrderDetail> GetOrderAsync(NpgsqlConnection db, long orderId, CancellationToken ct)
    {
        RequireId(orderId);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var order = await db.QuerySingleOrDefaultAsync<ShopSalesOrder>(new CommandDefinition(
            "SELECT " + OrderColumns + " FROM dbo.ShopOrder o WHERE o.Id=@orderId", new { orderId }, tx, cancellationToken: ct))
            ?? throw NotFound("订单不存在。");
        var items = await db.QueryAsync<ShopSalesOrderItem>(new CommandDefinition("""
            SELECT i.Id,i.ProductId,i.ProductName,i.IsBundle,i.Quantity,i.UnitPrice,i.LineTotal,
                   COALESCE(d.Quantity,0) AS DeliveredQuantity,i.ReturnedQuantity,
                   i.Quantity-COALESCE(d.Quantity,0) AS AvailableToDeliver,
                   COALESCE(d.Quantity,0)-i.ReturnedQuantity AS AvailableToReturn,i.UnitCost,i.CostAmount
            FROM dbo.ShopOrderItem i
            LEFT JOIN LATERAL (
                SELECT sum(di.Quantity) AS Quantity FROM dbo.SalesDeliveryItem di
                JOIN dbo.SalesDelivery h ON h.Id=di.SalesDeliveryId
                WHERE di.ShopOrderItemId=i.Id AND h.Status=1
            ) d ON true
            WHERE i.ShopOrderId=@orderId ORDER BY i.Id
            """, new { orderId }, tx, cancellationToken: ct));
        var deliveries = await ReadDeliveriesAsync(db, tx, orderId, ct);
        var excluded = await ReadUndeliveredRefundQuantitiesAsync(db, tx, orderId, ct);
        await tx.CommitAsync(ct);
        return new(order, items.Select(item => excluded.TryGetValue(item.Id, out var refund) ? item with
        {
            AvailableToDeliver = item.AvailableToDeliver - refund.Quantity,
            UndeliveredRefundedQuantity = refund.Applied ? refund.Quantity : 0,
            UndeliveredRefundPendingQuantity = refund.Applied ? 0 : refund.Quantity
        } : item).ToArray(), deliveries);
    }

    public static async Task<ShopSalesPage<ShopSalesReturn>> GetReturnsAsync(NpgsqlConnection db, int pageIndex,
        int pageSize, CancellationToken ct)
    {
        var offset = PageOffset(pageIndex, ref pageSize);
        using var results = await db.QueryMultipleAsync(new CommandDefinition(
            "SELECT count(*) FROM dbo.SalesReturn; SELECT " + ReturnColumns +
            " FROM dbo.SalesReturn r ORDER BY r.CreatedOnUtc DESC,r.Id DESC OFFSET @offset LIMIT @pageSize",
            new { offset, pageSize }, cancellationToken: ct));
        var count = await results.ReadSingleAsync<long>();
        return new(pageIndex, pageSize, count, (await results.ReadAsync<ShopSalesReturn>()).ToArray());
    }

    public static Task<ShopSalesDeliveryResult> DeliverAsync(NpgsqlConnection db, long orderId, string? key,
        ShopSalesDeliveryRequest? request, Guid actor, CancellationToken ct)
    {
        if (request is null || request.WarehouseId <= 0 || request.Carrier?.Length > 80 ||
            request.TrackingNumber?.Length > 80 || request.Lines is null || request.Lines.Any(line => line is null))
            throw Invalid("请填写有效的发货仓库和发货明细。");
        var lines = NormalizeLines(request.Lines.Select(line => new QuantityLine(line.OrderItemId, line.Quantity)
        {
            UnitNumber = line.UnitNumber, Specification = line.Specification, WeightGrams = line.WeightGrams, ConsentId = line.ConsentId
        }));
        return ExecuteWriteAsync(db, orderId, key, "SalesDelivery",
            new { orderId, request.WarehouseId, request.Carrier, request.TrackingNumber, lines },
            async (tx, order, requestKey) =>
            {
                if (await db.ExecuteScalarAsync<bool>(new CommandDefinition(
                    "SELECT EXISTS(SELECT 1 FROM dbo.StorePickup WHERE OrderId=@orderId)", new { orderId }, tx, cancellationToken: ct)))
                    throw InvalidState("到店自提订单必须由店员核销。");
                return await DeliverCoreAsync(db, tx, order, requestKey, request, lines, actor, ct);
            }, ct);
    }

    internal static async Task PostPickupAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,
        Guid orderKey,long warehouseId,Guid actor,CancellationToken ct)
    {
        var lines = (await db.QueryAsync<QuantityLine>(new CommandDefinition("""
            SELECT Id,Quantity FROM dbo.ShopOrderItem WHERE ShopOrderId=@orderId ORDER BY Id
            """, new { orderId },tx,cancellationToken:ct))).ToArray();
        var request = new ShopSalesDeliveryRequest(warehouseId,"到店自提",null,
            lines.Select(line=>new ShopSalesDeliveryRequestLine(line.Id,line.Quantity)).ToArray());
        await DeliverCoreAsync(db,tx,new(orderId,orderKey,2,0,false,false),$"Pickup:{orderKey:N}",
            request,lines,actor,ct);
    }

    internal static async Task PostCourierAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,Guid orderKey,
        Guid actor,CancellationToken ct) =>
        await PostStocklessServiceAsync(db,tx,orderId,orderKey,1,"跑腿服务签收",true,actor,ct);

    internal static Task PostCleaningAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,Guid orderKey,
        int minutes,bool complete,Guid actor,CancellationToken ct) =>
        PostStocklessServiceAsync(db,tx,orderId,orderKey,minutes,"上门保洁验收",complete,actor,ct);

    internal static Task PostMovingAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,Guid orderKey,
        int pieces,bool complete,Guid actor,CancellationToken ct) =>
        PostStocklessServiceAsync(db,tx,orderId,orderKey,pieces,"搬运交付验收",complete,actor,ct);

    private static async Task PostStocklessServiceAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,Guid orderKey,
        int quantity,string receipt,bool complete,Guid actor,CancellationToken ct)
    {
        var item = await db.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            SELECT Id FROM dbo.ShopOrderItem WHERE ShopOrderId=@orderId AND NOT TrackInventorySnapshot AND Quantity>=@quantity
            """,new{orderId,quantity},tx,cancellationToken:ct)) ?? throw InvalidState("缺少原服务订单明细。");
        await PostStocklessItemsAsync(db,tx,orderId,orderKey,[new(item,quantity)],receipt,complete,actor,ct);
    }

    internal static async Task PostStocklessItemsAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,Guid orderKey,
        ShopSalesDeliveryRequestLine[] items,string receipt,bool complete,Guid actor,CancellationToken ct,Guid? confirmedLine=null)
    {
        var warehouse = await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT Id FROM dbo.Warehouse WHERE IsDefault AND IsActive
            """,transaction:tx,cancellationToken:ct)) ?? throw InvalidState("缺少本店履约入账所需的默认仓。");
        var request = new ShopSalesDeliveryRequest(warehouse,receipt,null,items);
        var idempotencyKey=confirmedLine is {} line?$"Service:{orderKey:N}:{line:N}":$"Service:{orderKey:N}";
        await DeliverCoreAsync(db,tx,new(orderId,orderKey,2,0,false,false),idempotencyKey,request,
            items.Select(item=>new QuantityLine(item.OrderItemId,item.Quantity)).ToArray(),actor,ct,stocklessService:true);
        if(complete)
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrder SET OrderStatus=6,CompletedOnUtc=clock_timestamp(),UpdatedOnUtc=clock_timestamp() WHERE Id=@orderId
                """,new{orderId},tx,cancellationToken:ct));
    }

    private static async Task<ShopSalesDeliveryResult> DeliverCoreAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        LockedOrder order, string key, ShopSalesDeliveryRequest request, QuantityLine[] lines, Guid actor, CancellationToken ct,
        ShopPostingRules.PosFunding? funding = null, bool stocklessService = false)
    {
        if (order.OrderStatus == 6)
            throw InvalidState("已完成订单不能继续发货。");
        if (order.AwaitingStockPayment)
            throw InvalidState("订单库存预留尚未确认支付。");
        var warehouseId = request.WarehouseId;
        var orderId = order.Id;
        var active = await db.ExecuteScalarAsync<bool?>(new CommandDefinition(
            "SELECT IsActive FROM dbo.Warehouse WHERE Id=@warehouseId", new { warehouseId }, tx, cancellationToken: ct));
        if (active is null)
            throw NotFound("仓库不存在。");
        if (!active.Value)
            throw InvalidState("仓库已停用。");

        var items = (await db.QueryAsync<FulfilmentItem>(new CommandDefinition("""
            SELECT i.Id,i.ProductId,i.IsBundle,i.Quantity,i.UnitPrice,i.BundleSnapshotJson,i.TrackInventorySnapshot,
                   COALESCE(d.Quantity,0) AS Delivered
            FROM dbo.ShopOrderItem i LEFT JOIN LATERAL (
                SELECT sum(di.Quantity) AS Quantity FROM dbo.SalesDeliveryItem di
                JOIN dbo.SalesDelivery h ON h.Id=di.SalesDeliveryId
                WHERE di.ShopOrderItemId=i.Id AND h.Status=1
            ) d ON true
            WHERE i.ShopOrderId=@orderId
            """, new { orderId }, tx, cancellationToken: ct))).ToDictionary(item => item.Id);
        var excluded = await ReadUndeliveredRefundQuantitiesAsync(db, tx, orderId, ct);
        var unitNumbers = (await db.QueryAsync<VerifiedUnit>(new CommandDefinition("""
            SELECT i.Id,g.UnitNumber
            FROM dbo.ShopOrderItem i JOIN dbo.UniquePhysicalGoodVersion v ON v.Id=i.PhysicalGoodVersionId
            JOIN dbo.UniquePhysicalGood g ON g.ProductId=v.ProductId WHERE i.ShopOrderId=@orderId
            """, new { orderId }, tx, cancellationToken: ct))).ToDictionary(unit => unit.Id, unit => unit.UnitNumber);
        var localTerms = (await db.QueryAsync<LocalDeliveryTerms>(new CommandDefinition("""
            SELECT i.Id,i.LocalTermsJson->>'Category' AS Category,i.LocalTermsJson->>'Specification' AS Specification,
                (i.LocalTermsJson->>'WeightGrams')::int AS WeightGrams,
                (i.LocalTermsJson->>'AvailableDate')::date=(CURRENT_TIMESTAMP AT TIME ZONE 'Asia/Shanghai')::date AS IsDeliveryDate,
                c.Id AS ConsentId,c.Specification AS ProposedSpecification,c.Accepted,
                EXISTS(SELECT 1 FROM dbo.ShopOrderItem part WHERE part.ShopOrderId=i.ShopOrderId
                        AND part.ProductId=(i.LocalTermsJson->>'PartProductId')::bigint
                        AND coalesce((SELECT sum(di.Quantity) FROM dbo.SalesDeliveryItem di JOIN dbo.SalesDelivery d ON d.Id=di.SalesDeliveryId
                            WHERE di.ShopOrderItemId=part.Id AND d.Status=1),0)-part.ReturnedQuantity>=i.Quantity) AS PartDelivered
            FROM dbo.ShopOrderItem i LEFT JOIN LATERAL (
                SELECT Id,Specification,Accepted FROM dbo.LocalFulfillmentConsent WHERE OrderItemId=i.Id
                ORDER BY ProposedOnUtc DESC,Id DESC LIMIT 1
            ) c ON true WHERE i.ShopOrderId=@orderId AND i.LocalTermsJson IS NOT NULL
            """, new { orderId }, tx, cancellationToken: ct))).ToDictionary(row => row.Id);
        var work = new List<DeliveryComponent>();
        foreach (var line in lines)
        {
            if (!items.TryGetValue(line.Id, out var item))
                throw NotFound("发货明细不属于此订单。");
            RequireUnitNumber(line, unitNumbers.GetValueOrDefault(line.Id));
            if (localTerms.TryGetValue(line.Id, out var terms))
            {
                if (terms.Category == "G06Install" && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                    SELECT EXISTS(SELECT 1 FROM dbo.HostedOrderDispute WHERE OrderId=@orderId
                        AND (Decision IS NULL OR (ApprovedRefund>0 AND RefundKey IS NULL)))
                    """, new { orderId }, tx, cancellationToken: ct)))
                    throw InvalidState("安装争议尚未处理完成，不能登记交付或结转安装费用。");
                RequireLocalDelivery(line, item.Quantity, terms);
            }
            else if (line.Specification is not null || line.WeightGrams.HasValue || line.ConsentId.HasValue)
                throw InvalidState("履约规格不属于本订单明细。");
            if (line.Quantity > item.Quantity - item.Delivered - (excluded.GetValueOrDefault(item.Id)?.Quantity ?? 0))
                throw InvalidQuantity("发货数量超过剩余可发数量。");
            if (!stocklessService) work.AddRange(Expand(item, line.Quantity));
        }

        var reservations = funding is not null ? new Dictionary<long, HeldReservation>() :
            (await db.QueryAsync<HeldReservation>(new CommandDefinition("""
            SELECT r.Id,r.ProductId,r.WarehouseId,COALESCE(c.QuantityRemaining,r.Quantity) Quantity,
                c.ReservationId IS NOT NULL Prepaid
            FROM dbo.InventoryReservation r LEFT JOIN dbo.OnlineStockCommit c ON c.ReservationId=r.Id
            WHERE r.ShopOrderId=@orderId AND (r.Status=0 OR c.QuantityRemaining>0)
            """, new { orderId }, tx, cancellationToken: ct))).ToDictionary(row => row.ProductId);
        foreach (var demand in funding is null ? work.GroupBy(line => line.ProductId) : [])
        {
            if (!reservations.TryGetValue(demand.Key, out var held) ||
                held.WarehouseId != warehouseId || held.Quantity < demand.Sum(line => line.Quantity))
            {
                System.Diagnostics.Trace.TraceWarning("P0-05: invalid reservation for order {0}, product {1}.", orderId, demand.Key);
                throw InvalidState("库存预留不足、缺失或仓库不匹配，请核对订单。");
            }
        }

        var number = await NextNumberAsync(db, tx, "DEL", ct);
        var deliveryKey = Guid.NewGuid();
        var header = await db.QuerySingleAsync<DeliveryHeader>(new CommandDefinition("""
            INSERT INTO dbo.SalesDelivery(DeliveryKey,DeliveryNumber,ShopOrderId,WarehouseId,Status,DeliveredOnUtc,
                Carrier,TrackingNumber,IdempotencyKey,CreatedBy)
            VALUES(@deliveryKey,@number,@orderId,@warehouseId,1,CURRENT_TIMESTAMP,@Carrier,@TrackingNumber,@key,@actor)
            RETURNING Id,DeliveredOnUtc
            """, new { deliveryKey, number, orderId, warehouseId, request.Carrier, request.TrackingNumber, key, actor },
            tx, cancellationToken: ct));
        await ShopAuditWriter.WriteAsync(db, tx, "SalesDelivery", deliveryKey, "Create", actor, null,
            new { orderId, warehouseId, Number = number }, ct);

        var deliveryItemIds = new Dictionary<long, long>();
        foreach (var line in lines)
        {
            deliveryItemIds[line.Id] = await db.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO dbo.SalesDeliveryItem(DeliveryItemKey,SalesDeliveryId,ShopOrderItemId,Quantity,UnitPrice,VerifiedUnitNumber,
                    VerifiedSpecification,VerifiedWeightGrams,LocalConsentId)
                VALUES(gen_random_uuid(),@deliveryId,@itemId,@Quantity,@unitPrice,@UnitNumber,@Specification,@WeightGrams,@ConsentId) RETURNING Id
                """, new { deliveryId = header.Id, itemId = line.Id, line.Quantity, unitPrice = items[line.Id].UnitPrice,
                    line.UnitNumber,line.Specification,line.WeightGrams,line.ConsentId },
                tx, cancellationToken: ct));
        }

        foreach (var line in work.OrderBy(line => line.ProductId).ThenBy(line => line.OrderItemId))
        {
            var lineKey = Guid.NewGuid();
            var posted = await PostDeliveryStockAsync(db, tx, line, warehouseId, deliveryKey, lineKey, actor,
                funding is null ? reservations[line.ProductId] : null, ct);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.SalesDeliveryLine(LineKey,SalesDeliveryId,SalesDeliveryItemId,ShopOrderItemId,ProductId,
                    Quantity,UnitCost,CostAmount)
                VALUES(@lineKey,@deliveryId,@deliveryItemId,@OrderItemId,@ProductId,@Quantity,@UnitCost,@CostAmount)
                """, new { lineKey, deliveryId = header.Id, deliveryItemId = deliveryItemIds[line.OrderItemId],
                    line.OrderItemId, line.ProductId, line.Quantity, posted.UnitCost, posted.CostAmount }, tx, cancellationToken: ct));
        }

        var deliveryStatus = items.Values.All(item => item.Delivered + lines.Where(line => line.Id == item.Id).Sum(line => line.Quantity)
            + (excluded.GetValueOrDefault(item.Id) is { Applied: true } refunded ? refunded.Quantity : 0) == item.Quantity) ? 2 : 1;
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.SalesDeliveryItem i SET CostAmount=COALESCE(
                (SELECT sum(l.CostAmount) FROM dbo.SalesDeliveryLine l WHERE l.SalesDeliveryItemId=i.Id),0)
            WHERE i.SalesDeliveryId=@deliveryId;
            UPDATE dbo.ShopOrderItem i SET CostAmount=totals.Cost,UnitCost=round(totals.Cost/totals.Quantity,4)
            FROM (
                SELECT di.ShopOrderItemId,sum(di.Quantity) AS Quantity,sum(di.CostAmount) AS Cost
                FROM dbo.SalesDeliveryItem di JOIN dbo.SalesDelivery d ON d.Id=di.SalesDeliveryId
                WHERE d.ShopOrderId=@orderId AND d.Status=1 AND di.ShopOrderItemId=ANY(@itemIds)
                GROUP BY di.ShopOrderItemId
            ) totals WHERE i.Id=totals.ShopOrderItemId;
            UPDATE dbo.ShopOrder SET DeliveryStatus=@deliveryStatus,UpdatedOnUtc=CURRENT_TIMESTAMP WHERE Id=@orderId;
            """, new { deliveryId = header.Id, orderId, deliveryStatus, itemIds = deliveryItemIds.Keys.ToArray() },
            tx, cancellationToken: ct));
        if (funding is null)
            await ShopRefunds.RefreshReceivableAsync(db, tx, orderId, ct);
        await ShopGrossProfit.RefreshAsync(db, tx, orderId, ct);
        await ShopPostingRules.SaleAsync(db, tx, actor, "SalesDelivery", deliveryKey, orderId, ct, funding);
        if (funding is null)
            await ShopOpenItems.ApplySettlementsAsync(db, tx, actor, orderId, ct);
        await ShopAuditWriter.WriteAsync(db, tx, "SalesDelivery", deliveryKey, "Post", actor,
            null, new { orderId, DeliveryStatus = deliveryStatus, LineCount = lines.Length }, ct);
        var details = await ReadDeliveriesAsync(db, tx, orderId, ct);
        return new(header.Id, deliveryKey, number, deliveryStatus, header.DeliveredOnUtc,
            details.Where(row => row.DeliveryId == header.Id).ToArray());
    }

    private static Task<Posting> PostDeliveryStockAsync(NpgsqlConnection db, NpgsqlTransaction tx, DeliveryComponent line,
        long warehouseId, Guid deliveryKey, Guid lineKey, Guid actor, HeldReservation? reservation, CancellationToken ct)
    {
        var sql = reservation switch
        {
            null => """
                SELECT cost_used UnitCost,abs(amount) CostAmount
                FROM dbo.inventory_pos_sale(@ProductId,@warehouseId,@Quantity,@deliveryKey,@lineKey,@actor)
                """,
            { Prepaid: true } => """
                WITH allocation AS MATERIALIZED (
                    SELECT -dbo.inventory_outflow_amount(CostRemaining,QuantityRemaining,@Quantity) Cost
                    FROM dbo.OnlineStockCommit WHERE ReservationId=@reservationId FOR UPDATE
                )
                UPDATE dbo.OnlineStockCommit c SET QuantityRemaining=c.QuantityRemaining-@Quantity,
                    CostRemaining=c.CostRemaining-a.Cost
                FROM allocation a WHERE c.ReservationId=@reservationId AND c.QuantityRemaining>=@Quantity
                RETURNING round(a.Cost/@Quantity,4) UnitCost,a.Cost CostAmount
                """,
            _ => """
                SELECT cost_used UnitCost,abs(amount) CostAmount
                FROM dbo.inventory_consume(@reservationId,@ProductId,@Quantity,@deliveryKey,@lineKey,@actor)
                """
        };
        return db.QuerySingleAsync<Posting>(new CommandDefinition(sql,
            new { reservationId = reservation?.Id, line.ProductId, line.Quantity, warehouseId, deliveryKey, lineKey, actor },
            tx, cancellationToken: ct));
    }

    internal static async Task<Dictionary<long, decimal>> TrackedDemandAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long orderId, CancellationToken ct)
    {
        if (await IsNonStockOrderAsync(db, tx, orderId, ct)) return [];
        var items = await db.QueryAsync<FulfilmentItem>(new CommandDefinition("""
            SELECT Id,ProductId,IsBundle,Quantity,UnitPrice,BundleSnapshotJson,TrackInventorySnapshot,0::numeric Delivered
            FROM dbo.ShopOrderItem WHERE ShopOrderId=@orderId
            """, new { orderId }, tx, cancellationToken: ct));
        return items.SelectMany(item => Expand(item, item.Quantity)).GroupBy(item => item.ProductId)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Quantity));
    }

    internal static Task<bool> IsNonStockOrderAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, CancellationToken ct) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.DownloadOrder WHERE OrderId=@orderId)
                OR EXISTS(SELECT 1 FROM dbo.CourierServiceOrder WHERE OrderId=@orderId)
                OR EXISTS(SELECT 1 FROM dbo.CleaningBooking WHERE OrderId=@orderId OR ExtraOrderId=@orderId)
                OR EXISTS(SELECT 1 FROM dbo.MovingBooking WHERE OrderId=@orderId OR ChangeOrderId=@orderId)
                OR EXISTS(SELECT 1 FROM dbo.RepairOrder WHERE OrderId=@orderId OR ChangeOrderId=@orderId)
                OR EXISTS(SELECT 1 FROM dbo.CrewOrder WHERE OrderId=@orderId OR ExtraOrderId=@orderId)
                OR EXISTS(SELECT 1 FROM dbo.DocumentServiceOrder WHERE OrderId=@orderId)
                OR EXISTS(SELECT 1 FROM dbo.ReferralPayment WHERE OrderId=@orderId)
                OR EXISTS(SELECT 1 FROM dbo.EventRegistration WHERE OrderId=@orderId)
                OR EXISTS(SELECT 1 FROM dbo.OccasionOrder WHERE OrderId=@orderId)
            """,new { orderId }, tx, cancellationToken: ct));

    private static async Task<Dictionary<long, UndeliveredQuantity>> ReadUndeliveredRefundQuantitiesAsync(NpgsqlConnection db,
        NpgsqlTransaction tx, long orderId, CancellationToken ct) => (await db.QueryAsync<UndeliveredQuantity>(new CommandDefinition("""
            SELECT OrderItemId,Quantity,Applied FROM dbo.UndeliveredRefundQuantity WHERE OrderId=@orderId
            """, new { orderId }, tx, cancellationToken: ct))).ToDictionary(item => item.OrderItemId);

    private sealed record UndeliveredQuantity(long OrderItemId, decimal Quantity, bool Applied);

    internal static async Task<Dictionary<long, decimal>> ReadUndeliveredRestoreDemandAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long orderId, Guid refundKey, CancellationToken ct)
    {
        var items = await db.QueryAsync<FulfilmentItem>(new CommandDefinition("""
            SELECT i.Id,i.ProductId,i.IsBundle,r.Quantity,i.UnitPrice,i.BundleSnapshotJson,i.TrackInventorySnapshot,0::numeric Delivered
            FROM dbo.UndeliveredRefundItem r JOIN dbo.ShopOrderItem i ON i.Id=r.OrderItemId
            WHERE r.RefundKey=@refundKey AND i.ShopOrderId=@orderId
            """, new { orderId, refundKey }, tx, cancellationToken: ct));
        return items.SelectMany(item => Expand(item, item.Quantity)).GroupBy(item => item.ProductId)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Quantity));
    }

    public static Task<ShopSalesReturn> ReturnAsync(NpgsqlConnection db, long orderId, string? key,
        ShopSalesReturnRequest? request, Guid actor, CancellationToken ct)
    {
        if (request is null || request.Reason?.Length > 500 || request.Lines is null || request.Lines.Any(line => line is null))
            throw Invalid("请填写有效的退货明细。");
        var lines = NormalizeLines(request.Lines.Select(line => new QuantityLine(line.DeliveryItemId, line.Quantity)
        {
            UnitNumber = line.UnitNumber, Quarantine = line.Quarantine
        }));
        return ExecuteWriteAsync(db, orderId, key, "SalesReturn", new { orderId, request.Reason, lines },
            (tx, order, requestKey) => ReturnCoreAsync(db, tx, order.Id, requestKey, request.Reason, lines, actor, ct), ct);
    }

    private static async Task<ShopSalesReturn> ReturnCoreAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long orderId, string key, string? reason, QuantityLine[] lines, Guid actor, CancellationToken ct,
        ShopPostingRules.PosFunding? funding = null)
    {
        var deliveries = (await ReadDeliveriesAsync(db, tx, orderId, ct)).ToDictionary(item => item.Id);
        var itemIds = lines.Select(line => line.Id).ToArray();
        var specializedReturns = (await db.QueryAsync<long>(new CommandDefinition("""
            SELECT d.Id FROM dbo.SalesDeliveryItem d JOIN dbo.ShopOrderItem i ON i.Id=d.ShopOrderItemId
            WHERE d.Id=ANY(@itemIds) AND i.LocalTermsJson->>'Category' IN ('G05','G06Part','G07')
            """, new { itemIds }, tx, cancellationToken: ct))).ToHashSet();
        var unitNumbers = (await db.QueryAsync<VerifiedUnit>(new CommandDefinition("""
            SELECT Id,VerifiedUnitNumber AS UnitNumber FROM dbo.SalesDeliveryItem
            WHERE Id=ANY(@itemIds) AND VerifiedUnitNumber IS NOT NULL
            """, new { itemIds }, tx, cancellationToken: ct))).ToDictionary(unit => unit.Id, unit => unit.UnitNumber);
        foreach (var line in lines)
        {
            if (!deliveries.TryGetValue(line.Id, out var item))
                throw NotFound("原发货明细不属于此订单。");
            RequireUnitNumber(line, unitNumbers.GetValueOrDefault(line.Id));
            if (line.Quantity > item.AvailableToReturn)
                throw InvalidQuantity("退货数量超过原发货明细的可退数量。");
            if (line.Quarantine.HasValue != specializedReturns.Contains(line.Id))
                throw InvalidState("请核对退回商品是否可以回到可售仓库。");
        }
        var quarantine = lines[0].Quarantine==true;
        if (lines.Any(line=>(line.Quarantine==true)!=quarantine))
            throw InvalidState("可售退回和隔离验货请分别办理。");
        var warehouses = lines.Select(line => deliveries[line.Id].WarehouseId).Distinct().ToArray();
        if (warehouses.Length != 1)
            throw InvalidState("不同原发货仓库的明细请分别提交退货。");

        var components = (await db.QueryAsync<OriginComponent>(new CommandDefinition("""
            SELECT l.Id,l.SalesDeliveryItemId,l.ProductId,l.Quantity,l.UnitCost,l.CostAmount,
                   COALESCE(r.Cost,0) AS ReturnedCost
            FROM dbo.SalesDeliveryLine l
            LEFT JOIN LATERAL (
                SELECT sum(rl.CostAmount) AS Cost FROM dbo.SalesReturnLine rl
                JOIN dbo.SalesReturn h ON h.Id=rl.SalesReturnId
                WHERE rl.SalesDeliveryLineId=l.Id AND h.Status=1
            ) r ON true WHERE l.SalesDeliveryItemId=ANY(@itemIds)
            """, new { itemIds }, tx, cancellationToken: ct))).ToLookup(line => line.SalesDeliveryItemId);
        var orderItems = (await db.QueryAsync<FulfilmentItem>(new CommandDefinition("""
            SELECT Id,ProductId,IsBundle,Quantity,UnitPrice,BundleSnapshotJson,TrackInventorySnapshot,0::numeric AS Delivered
            FROM dbo.ShopOrderItem WHERE ShopOrderId=@orderId
            """, new { orderId }, tx, cancellationToken: ct))).ToDictionary(item => item.Id);

        var work = new List<ReturnComponent>();
        foreach (var line in lines)
        {
            var item = deliveries[line.Id];
            var original = components[line.Id].ToArray();
            var expected = Expand(orderItems[item.ShopOrderItemId], item.Quantity).ToDictionary(part => part.ProductId);
            if (expected.Count != original.Length || original.Any(part => part.UnitCost is null ||
                !expected.TryGetValue(part.ProductId, out var demand) || demand.Quantity != part.Quantity))
                throw InvalidState("原发货库存或成本明细不完整，请先核对。");
            var cumulative = item.ReturnedQuantity + line.Quantity;
            foreach (var part in original)
            {
                var cumulativeCost = cumulative == item.Quantity ? part.CostAmount
                    : decimal.Round(part.CostAmount * cumulative / item.Quantity, 4, MidpointRounding.AwayFromZero);
                work.Add(new(line.Id, part, expected[part.ProductId].Quantity / item.Quantity * line.Quantity,
                    cumulativeCost - part.ReturnedCost));
            }
        }

        var warehouseId = quarantine ? await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO dbo.Warehouse(Code,Name,Kind,IsDefault,IsActive)
            VALUES('AFTERSALE_HOLD','售后隔离仓',0,false,true)
            ON CONFLICT(Code) DO UPDATE SET Code=EXCLUDED.Code RETURNING Id
            """, transaction:tx,cancellationToken:ct)) : warehouses[0];
        var number = await NextNumberAsync(db, tx, "SR", ct);
        var returnKey = Guid.NewGuid();
        var returnId = await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO dbo.SalesReturn(ReturnKey,ReturnNumber,ShopOrderId,WarehouseId,Status,Reason,RefundStatus,IdempotencyKey)
            VALUES(@returnKey,@number,@orderId,@warehouseId,1,@reason,@refundStatus,@key) RETURNING Id
            """, new { returnKey, number, orderId, warehouseId, reason, key, refundStatus = funding is null ? 1 : 2 },
            tx, cancellationToken: ct));
        var returnItems = new Dictionary<long, long>();
        foreach (var line in lines)
        {
            var orderItemId = deliveries[line.Id].ShopOrderItemId;
            returnItems[line.Id] = await db.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO dbo.SalesReturnItem(ReturnItemKey,SalesReturnId,SalesDeliveryItemId,ShopOrderItemId,Quantity,VerifiedUnitNumber)
                VALUES(gen_random_uuid(),@returnId,@deliveryItemId,@orderItemId,@Quantity,@UnitNumber) RETURNING Id
                """, new { returnId, deliveryItemId = line.Id, orderItemId, line.Quantity, line.UnitNumber }, tx, cancellationToken: ct));
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrderItem SET ReturnedQuantity=ReturnedQuantity+@Quantity WHERE Id=@orderItemId
                """, new { orderItemId, line.Quantity }, tx, cancellationToken: ct));
        }

        foreach (var line in work.OrderBy(line => line.Origin.ProductId).ThenBy(line => line.Origin.Id))
        {
            var lineKey = Guid.NewGuid();
            var posted = await db.QuerySingleAsync<Posting>(new CommandDefinition("""
                SELECT cost_used AS UnitCost,amount AS CostAmount
                FROM dbo.inventory_post(@ProductId,@warehouseId,@Quantity,@UnitCost,'SalesReturn',
                    @returnKey,@lineKey,@ledgerKey,@actor,NULL,@amount)
                """, new { line.Origin.ProductId, warehouseId, line.Quantity, line.Origin.UnitCost,
                    returnKey, lineKey, ledgerKey = $"Return:{lineKey:N}", actor, amount = line.Amount }, tx, cancellationToken: ct));
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.SalesReturnLine(LineKey,SalesReturnId,SalesReturnItemId,SalesDeliveryLineId,
                    ProductId,Quantity,UnitCost,CostAmount)
                VALUES(@lineKey,@returnId,@returnItemId,@originId,@ProductId,@Quantity,@UnitCost,@CostAmount)
                """, new { lineKey, returnId, returnItemId = returnItems[line.DeliveryItemId], originId = line.Origin.Id,
                    line.Origin.ProductId, line.Quantity, posted.UnitCost, posted.CostAmount }, tx, cancellationToken: ct));
        }
        await ShopGrossProfit.RefreshAsync(db, tx, orderId, ct);
        await ShopPostingRules.SaleAsync(db, tx, actor, "SalesReturn", returnKey, orderId, ct, funding);
        await ShopAuditWriter.WriteAsync(db, tx, "SalesReturn", returnKey, "Return", actor, null,
            new { orderId, warehouseId, Number = number, RefundStatus = funding is null ? 1 : 2, LineCount = lines.Length }, ct);
        return await db.QuerySingleAsync<ShopSalesReturn>(new CommandDefinition(
            "SELECT " + ReturnColumns + " FROM dbo.SalesReturn r WHERE r.Id=@returnId",
            new { returnId }, tx, cancellationToken: ct));
    }

    public static Task<ShopSalesCompletionResult> CompleteAsync(NpgsqlConnection db, long orderId, string? key,
        Guid actor, CancellationToken ct) =>
        ExecuteWriteAsync(db, orderId, key, "SalesCompletion", new { orderId }, async (tx, order, requestKey) =>
        {
            if (order.OrderStatus == 6 || order.DeliveryStatus != 2)
                throw InvalidState("订单必须发齐且尚未完成。");
            var completed = await db.ExecuteScalarAsync<DateTime>(new CommandDefinition("""
                UPDATE dbo.ShopOrder SET OrderStatus=6,CompletedOnUtc=CURRENT_TIMESTAMP,
                    CompletionIdempotencyKey=@requestKey,UpdatedOnUtc=CURRENT_TIMESTAMP
                WHERE Id=@orderId RETURNING CompletedOnUtc
                """, new { orderId, requestKey }, tx, cancellationToken: ct));
            await ShopAuditWriter.WriteAsync(db, tx, "ShopOrder", order.ShopOrderKey, "Complete", actor,
                new { order.OrderStatus }, new { OrderStatus = 6, CompletedOnUtc = completed }, ct);
            return new ShopSalesCompletionResult(orderId, 6, completed);
        }, ct);

    private static async Task<T> ExecuteWriteAsync<T>(NpgsqlConnection db, long orderId, string? key,
        string operation, object request, Func<NpgsqlTransaction, LockedOrder, string, Task<T>> write, CancellationToken ct)
    {
        RequireId(orderId);
        if (string.IsNullOrWhiteSpace(key) || key.Length > 160 || key.Any(char.IsControl))
            throw Invalid("请输入有效的 Idempotency-Key，最多 160 字。");
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
        var args = new { operation, key, fingerprint };
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        var inserted = await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopOperationRequest(Operation,RequestKey,RequestHash) VALUES(@operation,@key,@fingerprint)
            ON CONFLICT (Operation,RequestKey) DO NOTHING
            """, args, tx, cancellationToken: ct));
        if (inserted == 0)
        {
            var previous = await db.QuerySingleAsync<RequestRow>(new CommandDefinition("""
                SELECT RequestHash,ResultJson::text AS ResultJson FROM dbo.ShopOperationRequest
                WHERE Operation=@operation AND RequestKey=@key FOR UPDATE
                """, args, tx, cancellationToken: ct));
            if (!string.Equals(previous.RequestHash, fingerprint, StringComparison.Ordinal))
                throw new ShopOperationException("幂等键已用于不同的请求。", 409, "duplicate_request");
            var result = JsonSerializer.Deserialize<T>(previous.ResultJson)!;
            await tx.CommitAsync(ct);
            return result;
        }

        var order = await db.QuerySingleOrDefaultAsync<LockedOrder>(new CommandDefinition("""
            SELECT o.Id,o.ShopOrderKey,o.OrderStatus::int AS OrderStatus,o.DeliveryStatus::int AS DeliveryStatus,
                EXISTS(SELECT 1 FROM dbo.OpeningOrderReview r
                    WHERE r.ShopOrderId=o.Id AND r.Decision IN ('Ignore','AlreadyShipped')) AS Excluded,
                (o.StockPaymentDeadline IS NOT NULL AND o.PaymentStatus<>2) AwaitingStockPayment
            FROM dbo.ShopOrder o WHERE o.Id=@orderId AND o.Channel='Platform' FOR UPDATE OF o
            """, new { orderId }, tx, cancellationToken: ct)) ?? throw NotFound("订单不存在。");
        if (order.Excluded || order.OrderStatus is 4 or 8 or 9)
            throw InvalidState("该订单当前不能执行履约操作。");
        if (await IsNonStockOrderAsync(db, tx, orderId, ct))
            throw InvalidState("此订单须通过对应的下载或服务交付流程办理。");

        var response = await write(tx, order, key);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ShopOperationRequest SET ResultJson=CAST(@json AS jsonb)
            WHERE Operation=@operation AND RequestKey=@key
            """, new { operation, key, json = JsonSerializer.Serialize(response) }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return response;
    }

    private static DeliveryComponent[] Expand(FulfilmentItem item, decimal quantity)
    {
        if (item.TrackInventorySnapshot is null)
            throw InvalidSnapshot(item.Id, "缺少订单库存快照，请核对订单。");
        if (!item.IsBundle)
        {
            if (item.ProductId is not { } productId)
                throw InvalidSnapshot(item.Id, "订单商品快照无效。");
            return item.TrackInventorySnapshot.Value ? [new(item.Id, productId, quantity)] : [];
        }

        BundlePart[]? parts;
        try
        {
            parts = item.BundleSnapshotJson is { } snapshot ? JsonSerializer.Deserialize<BundlePart[]>(snapshot) : null;
        }
        catch (JsonException)
        {
            throw InvalidSnapshot(item.Id, "订单套餐快照无效。");
        }
        if (parts is not { Length: > 0 } || parts.Any(part => part is null || part.ProductId <= 0 ||
                part.Quantity <= 0 || part.TrackInventory is null) ||
            item.TrackInventorySnapshot.Value != parts.Any(part => part.TrackInventory == true))
            throw InvalidSnapshot(item.Id, "订单套餐快照不完整，请核对订单。");
        return parts.Where(part => part.TrackInventory == true).GroupBy(part => part.ProductId)
            .Select(group => new DeliveryComponent(item.Id, group.Key, group.Sum(part => part.Quantity * quantity))).ToArray();
    }

    private static async Task<ShopSalesDeliveryItem[]> ReadDeliveriesAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long orderId, CancellationToken ct) =>
        (await db.QueryAsync<ShopSalesDeliveryItem>(new CommandDefinition(
            DeliveryItemsSql + " ORDER BY d.Id,i.Id", new { orderId }, tx, cancellationToken: ct))).ToArray();

    internal static Task<string> NextNumberAsync(NpgsqlConnection db, NpgsqlTransaction tx, string docType, CancellationToken ct) =>
        db.ExecuteScalarAsync<string>(new CommandDefinition("""
            WITH sequence AS (
                INSERT INTO dbo.DocumentSequence(DocType,Period,NextNumber)
                VALUES(@docType,to_char(CURRENT_TIMESTAMP AT TIME ZONE 'UTC','YYYYMM'),2)
                ON CONFLICT(DocType,Period) DO UPDATE SET NextNumber=dbo.DocumentSequence.NextNumber+1
                RETURNING Period,(NextNumber-1)::text AS Number
            )
            SELECT @docType || Period || lpad(Number,greatest(4,length(Number)),'0') FROM sequence
            """, new { docType }, tx, cancellationToken: ct))!;

    private static QuantityLine[] NormalizeLines(IEnumerable<QuantityLine> input)
    {
        var lines = input.OrderBy(line => line.Id).ToArray();
        if (lines.Length == 0 || lines.Any(line => line.Id <= 0 || line.Quantity <= 0 ||
                line.Quantity > 99_999_999_999_999m || line.Quantity != decimal.Truncate(line.Quantity) || line.UnitNumber?.Length > 80
                || line.Specification?.Length > 150) ||
            lines.Select(line => line.Id).Distinct().Count() != lines.Length)
            throw Invalid("明细须为不同的有效行，数量必须是正整数。");
        return lines.Select(line => line with { Quantity = decimal.Truncate(line.Quantity),
            UnitNumber = line.UnitNumber?.Trim().ToUpperInvariant(), Specification=line.Specification?.Trim() }).ToArray();
    }

    private static void RequireUnitNumber(QuantityLine line, string? expected)
    {
        if (expected != line.UnitNumber || (expected is not null && line.Quantity != 1))
            throw InvalidState("单件实物编号与原始明细不符，请现场核对后办理。");
    }

    private static void RequireLocalDelivery(QuantityLine line,decimal orderedQuantity,LocalDeliveryTerms terms)
    {
        if (terms.Category=="G05" && terms.IsDeliveryDate!=true)
            throw InvalidState("花束须按成交交付日期办理配送。");
        if (terms.Category=="G06Install" && !terms.PartDelivered)
            throw InvalidState("本单对应的滤网已退回或尚未交付。");
        var needsConsent = terms.Category=="G06Install" ||
            (terms.Category=="G05" && (line.Specification!=terms.Specification || terms.Accepted==true));
        if (needsConsent)
        {
            if (terms.Accepted!=true || terms.ConsentId is null || line.ConsentId!=terms.ConsentId
                || line.Specification!=terms.ProposedSpecification || line.Quantity!=orderedQuantity || line.WeightGrams.HasValue)
                throw InvalidState("客户尚未确认本次替换或完工凭据。");
            return;
        }
        if (line.Specification!=terms.Specification || line.WeightGrams!=terms.WeightGrams || line.ConsentId.HasValue)
            throw InvalidState("交付规格或单袋重量与成交明细不符。");
    }

    private static long PageOffset(int pageIndex, ref int pageSize)
    {
        if (pageIndex < 0)
            throw Invalid("页码不能小于零。");
        pageSize = Math.Clamp(pageSize, 1, 100);
        return (long)pageIndex * pageSize;
    }

    private static void RequireId(long id)
    {
        if (id <= 0)
            throw Invalid("订单编号无效。");
    }

    private static ShopOperationException InvalidSnapshot(long orderItemId, string message)
    {
        System.Diagnostics.Trace.TraceWarning("P0-05: invalid fulfilment snapshot for order item {0}.", orderItemId);
        return InvalidState(message);
    }

    private static ShopOperationException Invalid(string message) => new(message, 400);
    private static ShopOperationException NotFound(string message) => new(message, 404, "not_found");
    private static ShopOperationException InvalidState(string message) => new(message, 409, "invalid_state");
    private static ShopOperationException InvalidQuantity(string message) => new(message, 409, "invalid_quantity");

    private sealed record QuantityLine(long Id, decimal Quantity)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? UnitNumber { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Specification { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? WeightGrams { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public Guid? ConsentId { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public bool? Quarantine { get; init; }
    }
    private sealed record LocalDeliveryTerms(long Id,string Category,string Specification,int? WeightGrams,bool? IsDeliveryDate,
        Guid? ConsentId,string? ProposedSpecification,bool? Accepted,bool PartDelivered);
    private sealed record VerifiedUnit(long Id, string UnitNumber);

    internal static Task<ShopSalesDeliveryResult> DeliverPosAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId,
        Guid orderKey, long warehouseId, ShopSalesDeliveryRequestLine[] items, Guid actor, ShopPostingRules.PosFunding funding,
        CancellationToken ct) =>
        DeliverCoreAsync(db, tx, new(orderId, orderKey, 0, 0, false, false), $"POS:{orderKey:N}",
            new(warehouseId, null, null, items), NormalizeLines(items.Select(item => new QuantityLine(item.OrderItemId, item.Quantity))),
            actor, ct, funding);

    internal static Task<ShopSalesReturn> ReturnPosAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId,
        string key, PosRefundInput input, Guid actor, ShopPostingRules.PosFunding funding, CancellationToken ct) =>
        ReturnCoreAsync(db, tx, orderId, key, input.Reason,
            NormalizeLines(input.Lines.Select(item => new QuantityLine(item.DeliveryItemId, item.Quantity))), actor, ct, funding);
    private sealed record LockedOrder(long Id, Guid ShopOrderKey, int OrderStatus, int DeliveryStatus, bool Excluded, bool AwaitingStockPayment);
    private sealed record RequestRow(string RequestHash, string ResultJson);
    private sealed record FulfilmentItem(long Id, long? ProductId, bool IsBundle, decimal Quantity, decimal UnitPrice,
        string? BundleSnapshotJson, bool? TrackInventorySnapshot, decimal Delivered);
    private sealed record HeldReservation(long Id, long ProductId, long WarehouseId, decimal Quantity, bool Prepaid);
    private sealed record BundlePart(long ProductId, decimal Quantity, bool? TrackInventory);
    private sealed record DeliveryComponent(long OrderItemId, long ProductId, decimal Quantity);
    private sealed record OriginComponent(long Id, long SalesDeliveryItemId, long ProductId, decimal Quantity,
        decimal? UnitCost, decimal CostAmount, decimal ReturnedCost);
    private sealed record ReturnComponent(long DeliveryItemId, OriginComponent Origin, decimal Quantity, decimal Amount);
    private sealed record DeliveryHeader(long Id, DateTime DeliveredOnUtc);
    private sealed record Posting(decimal UnitCost, decimal CostAmount);
}
