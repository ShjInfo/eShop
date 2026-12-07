using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace eShop.Shop.API;

internal static partial class ShopPos
{
    private static async Task<long> StockWarehouseAsync(NpgsqlConnection db, NpgsqlTransaction? tx, string mode,
        long terminalId, CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
            SELECT t.WarehouseId FROM dbo.PosTerminal t JOIN dbo.Warehouse w ON w.Id=t.WarehouseId AND w.IsActive
            WHERE t.Id=@terminalId AND t.Mode=@mode
            """, new { mode, terminalId }, tx, ct))
        ?? throw new ShopOperationException("找不到当前 POS 的启用仓库。", 404, "pos_terminal_not_found");

    internal static async Task<PosLowStock[]> ReadLowStockAsync(NpgsqlConnection db, string mode, long terminalId, CancellationToken ct)
    {
        var warehouse = await StockWarehouseAsync(db, null, mode, terminalId, ct);
        return (await db.QueryAsync<PosLowStock>(Cmd("""
            SELECT p.Id ProductId,p.Name,b.QuantityAvailable Available,b.ReorderPoint
            FROM dbo.InventoryBalance b JOIN dbo.Product p ON p.Id=b.ProductId
            WHERE b.WarehouseId=@warehouse AND p.TrackInventory AND NOT p.Deleted
                AND b.ReorderPoint>0 AND b.QuantityAvailable<b.ReorderPoint
            ORDER BY b.QuantityAvailable,p.Id LIMIT 100
            """, new { warehouse }, null, ct))).ToArray();
    }

    internal static Task<PosLowStock> SetReorderPointAsync(NpgsqlConnection db, Guid actor, string mode, string key,
        long terminalId, long productId, PosReorderPoint input, CancellationToken ct) =>
        WriteAsync(db, actor, mode, "PosReorderPoint", key, new { terminalId, productId, input }, async tx =>
        {
            if (input.Quantity is not { } quantity || !ValidMoney(quantity))
                throw Invalid("请输入有效的低库存阈值，设置为 0 可关闭提醒。");
            var warehouse = await StockWarehouseAsync(db, tx, mode, terminalId, ct);
            var product = await db.QuerySingleOrDefaultAsync<ThresholdProduct>(Cmd("""
                SELECT ProductKey,Name FROM dbo.Product WHERE Id=@productId AND TrackInventory AND NOT Deleted FOR UPDATE
                """, new { productId }, tx, ct)) ?? throw new ShopOperationException("库存商品不存在。", 404, "product_not_found");
            var before = await db.QuerySingleOrDefaultAsync<decimal?>(Cmd("""
                SELECT ReorderPoint FROM dbo.InventoryBalance WHERE ProductId=@productId AND WarehouseId=@warehouse
                """, new { productId, warehouse }, tx, ct));
            var available = await db.QuerySingleAsync<decimal>(Cmd("""
                INSERT INTO dbo.InventoryBalance(ProductId,WarehouseId,ReorderPoint) VALUES(@productId,@warehouse,@quantity)
                ON CONFLICT(ProductId,WarehouseId) DO UPDATE SET ReorderPoint=EXCLUDED.ReorderPoint,UpdatedOnUtc=CURRENT_TIMESTAMP
                RETURNING QuantityAvailable
                """, new { productId, warehouse, quantity }, tx, ct));
            await ShopAuditWriter.WriteAsync(db, tx, "InventoryThreshold", product.ProductKey, "Set", actor,
                new { warehouse, quantity = before ?? 0 }, new { warehouse, quantity }, ct);
            return new PosLowStock(productId, product.Name, available, quantity);
        }, bindMode: false, ct);

    private sealed record ThresholdProduct(Guid ProductKey, string Name);
}

public sealed record OnlineStockPaymentInput(Guid PaymentKey, Guid ShopKey, Guid OrderKey, string CurrencyCode, decimal Amount,
    DateTimeOffset PaidAt, string? Outcome = null)
{
    public bool? IsSimulated { get; init; }
}

public sealed record OnlineStockPaymentResult(Guid PaymentKey, Guid OrderKey, string Status);

public static class OnlineStockPaymentSignature
{
    public const string TimestampHeader = "X-Stock-Payment-Timestamp";
    public const string SignatureHeader = "X-Stock-Payment-Signature";
    private const string Domain = "shop-stock-payment-v1";

    public static byte[] Sign(string secret, string timestamp, string path, ReadOnlySpan<byte> body) =>
        ShopRefundSignature.SignPayload(Domain, secret, timestamp, path, body);

    internal static Task<(bool Trusted, OnlineStockPaymentInput? Confirmation, PaymentWebhookEnvelope? Envelope)> ReadAsync(
        HttpRequest request, string? secret, CancellationToken ct, bool requireEnvelope) =>
        ShopRefundSignature.ReadCallbackAsync<OnlineStockPaymentInput>(request,
            secret, Domain, TimestampHeader, SignatureHeader, ct, useEnvelope: true, requireEnvelope: requireEnvelope);
}

internal static class ShopOnlineStock
{
    internal static void MapStockPayment(this IEndpointRouteBuilder routes,
        Func<HttpContext, CancellationToken, Task<ShopOperationsRepository>> repository)
    {
        routes.MapPost("/api/shop/stock-payments/callback", async Task<IResult> (HttpContext c) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            var ct = c.RequestAborted;
            var config = c.RequestServices.GetRequiredService<IConfiguration>();
            var (trusted, input, envelope) = await OnlineStockPaymentSignature.ReadAsync(c.Request,
                config["StockPayments:ShopSecret"], ct, config.GetValue<bool>("Payments:RequireEventEnvelope") ||
                !string.IsNullOrWhiteSpace(config["Payments:Gateway:BaseUrl"]));
            if (!trusted) return Results.Problem("支付确认签名无效。", statusCode: 401, type: "untrusted_payment");
            if (input is null || input.PaymentKey == Guid.Empty || input.ShopKey == Guid.Empty || input.OrderKey == Guid.Empty ||
                input.CurrencyCode is not { Length: 3 } || input.Amount <= 0 || input.Amount >= 100_000_000_000_000m ||
                decimal.Round(input.Amount,4) != input.Amount || input.PaidAt == default || input.PaidAt > DateTimeOffset.UtcNow.AddMinutes(5) ||
                (input.Outcome is not (null or "succeeded" or "failed" or "canceled" or "expired")) ||
                (input.Outcome is not (null or "succeeded") && envelope is null))
                return Results.Problem("支付确认格式或金额无效。", statusCode: 400, type: "validation_error");
            try
            {
                await using var db = await (await repository(c, ct)).OpenAsync(ct);
                var isMockSandbox=c.RequestServices.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>()
                    .IsDevelopment()
                    && c.Connection.RemoteIpAddress is {} remote && System.Net.IPAddress.IsLoopback(remote)
                    && Uri.TryCreate(config["Payments:Gateway:BaseUrl"],UriKind.Absolute,out var gateway) && gateway.IsLoopback;
                return Results.Ok(await ApplyAsync(db,isMockSandbox ? input with { IsSimulated = true } : input,ct,envelope,
                    isMockSandbox && config.GetValue<bool>("LocalCommerce:RepairMockAccountingEnabled"),
                    isMockSandbox && config.GetValue<bool>("LocalCommerce:CleaningMockAccountingEnabled"),
                    isMockSandbox && config.GetValue<bool>("LocalCommerce:FilterInstallationMockAccountingEnabled")));
            }
            catch (ShopOperationException error)
            { return Results.Problem(error.Message, statusCode: error.StatusCode, type: error.Type); }
            catch (BadHttpRequestException error) when (error.StatusCode is 423 or 503)
            { return Results.Problem(error.Message, statusCode: error.StatusCode, type: "shop_unavailable"); }
            catch (NpgsqlException error) when (error.IsTransient && !ct.IsCancellationRequested)
            { return Results.Problem("支付确认暂不可过账，请重试。", statusCode: 503, type: "platform_unavailable"); }
        }).AllowAnonymous();
    }

    internal static async Task<OnlineStockPaymentResult> ApplyAsync(NpgsqlConnection db, OnlineStockPaymentInput input,
        CancellationToken ct, PaymentWebhookEnvelope? envelope = null,bool postRepairReceipt=false,bool postCleaningReceipt=false,
        bool postFilterInstallationReceipt=false)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        if (await PaymentWebhookReplay.ClaimAsync<OnlineStockPaymentResult>(db, tx, envelope, ct) is { } replay)
        {
            await tx.CommitAsync(ct);
            return replay;
        }
        if (!await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.ShopInstance WHERE Id=1 AND ShopInstanceKey=@ShopKey)
            """, input, tx, ct)))
            throw new ShopOperationException("支付确认目标店铺不匹配。", 409, "payment_shop_mismatch");
        await db.ExecuteAsync(Cmd("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@PaymentKey AS text),751028910))", input, tx, ct));
        var order = await db.QuerySingleOrDefaultAsync<OnlineOrder>(Cmd("""
            SELECT Id,CurrencyCode,PayableAmount,OrderStatus::int OrderStatus,PaymentStatus::int PaymentStatus,
                StockPaymentDeadline
            FROM dbo.ShopOrder WHERE Channel='Platform' AND ShopOrderKey=@OrderKey AND StockPaymentDeadline IS NOT NULL FOR UPDATE
            """, input, tx, ct)) ?? throw new ShopOperationException("找不到此支付确认的托管订单。", 404, "payment_order_not_found");
        if (order.PayableAmount != input.Amount || order.CurrencyCode != input.CurrencyCode)
            throw new ShopOperationException("支付金额或币种与订单不一致。", 409, "payment_amount_mismatch");
        if (input.Outcome is "failed" or "canceled" or "expired")
        {
            var pending = order.OrderStatus == 1 && order.PaymentStatus == 0;
            if (pending)
                await CloseUnpaidLockedAsync(db, tx, order.Id, input.OrderKey, input.Outcome, ct);
            return await FinishAsync(pending ? input.Outcome : "Ignored");
        }
        var paid = await db.QuerySingleOrDefaultAsync<PaymentRow>(Cmd("""
            SELECT ShopOrderId,PaidAmount,PaidOnUtc,Status,IsSimulated FROM dbo.OnlineStockPayment WHERE PaymentKey=@PaymentKey
            """, input, tx, ct));
        if (paid is not null)
        {
            if (paid.ShopOrderId != order.Id || paid.PaidAmount != input.Amount || paid.PaidOnUtc != NormalizePaidAt(input)
                || (paid.IsSimulated.HasValue && input.IsSimulated.HasValue && paid.IsSimulated != input.IsSimulated))
                throw new ShopOperationException("支付键已用于不同的确认。", 409, "duplicate_request");
            return await FinishAsync(paid.Status);
        }

        var now = await db.ExecuteScalarAsync<DateTime>(Cmd("SELECT clock_timestamp()", null, tx, ct));
        var canApply = order.OrderStatus == 1 && order.PaymentStatus == 0
            && now < order.StockPaymentDeadline && input.PaidAt.UtcDateTime <= order.StockPaymentDeadline;
        var status = canApply ? "Applied" : "RefundRequired";
        if (canApply)
        {
            var reservations = (await db.QueryAsync<HeldStock>(Cmd("""
                SELECT Id,ProductId,Quantity,Status::int Status FROM dbo.InventoryReservation
                WHERE ShopOrderId=@Id ORDER BY ProductId,WarehouseId,Id
                """, order, tx, ct))).ToArray();
            var demand = await ShopSales.TrackedDemandAsync(db, tx, order.Id, ct);
            if (demand.Count != reservations.Length || reservations.Any(row => row.Status != 0 ||
                !demand.TryGetValue(row.ProductId, out var quantity) || quantity != row.Quantity))
                throw new ShopOperationException("支付订单库存预留异常，请核对。", 409, "invalid_state");
            foreach (var reservation in reservations)
            {
                await db.ExecuteAsync(Cmd("""
                    INSERT INTO dbo.OnlineStockCommit(ReservationId,QuantityRemaining,CostRemaining)
                    SELECT @Id,@Quantity,abs(amount) FROM dbo.inventory_consume(@Id,@ProductId,@Quantity,@OrderKey,gen_random_uuid(),NULL)
                    """, new { reservation.Id, reservation.Quantity, reservation.ProductId, input.OrderKey }, tx, ct));
            }
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.ShopOrder SET OrderStatus=2,PaymentStatus=2,PaidOnUtc=@paidOn,ConfirmedPaidAmount=@Amount,
                    UpdatedOnUtc=clock_timestamp(),RowVersion=RowVersion+1 WHERE Id=@Id
                ; UPDATE dbo.StorePickup SET ExpiresAt=clock_timestamp()+interval '24 hours' WHERE OrderId=@Id
                """, new { order.Id, input.Amount, paidOn = NormalizePaidAt(input) }, tx, ct));
            await ShopRefunds.RefreshReceivableAsync(db, tx, order.Id, ct);
            if(postRepairReceipt && input.CurrencyCode=="CNY" && await db.ExecuteScalarAsync<bool>(Cmd("""
                SELECT EXISTS(SELECT 1 FROM dbo.RepairOrder WHERE OrderId=@Id OR ChangeOrderId=@Id)
                """,order,tx,ct)))
                await PostMockOrderReceiptAsync(db,tx,input,order.Id,"RepairReceipt","维修",ct);
            if(postCleaningReceipt && input.CurrencyCode=="CNY" && await db.ExecuteScalarAsync<bool>(Cmd("""
                SELECT EXISTS(SELECT 1 FROM dbo.CleaningBooking WHERE OrderId=@Id OR ExtraOrderId=@Id)
                """,order,tx,ct)))
                await PostMockOrderReceiptAsync(db,tx,input,order.Id,"CleaningReceipt","保洁",ct);
            if(postFilterInstallationReceipt && input.CurrencyCode=="CNY" && await db.ExecuteScalarAsync<bool>(Cmd("""
                SELECT EXISTS(SELECT 1 FROM dbo.ShopOrderItem service JOIN dbo.ShopOrderItem part ON part.ShopOrderId=service.ShopOrderId
                    AND part.ProductId=(service.LocalTermsJson->>'PartProductId')::bigint
                    WHERE service.ShopOrderId=@Id AND service.LocalTermsJson->>'Category'='G06Install'
                    AND part.LocalTermsJson->>'Category'='G06Part' AND part.TrackInventorySnapshot AND NOT service.TrackInventorySnapshot)
                """,order,tx,ct)))
                await PostMockOrderReceiptAsync(db,tx,input,order.Id,"FilterInstallationReceipt","滤网及安装",ct);
            await ShopPos.EarnOnlinePointsAsync(db, tx, order.Id, input.PaymentKey, input.Amount, ct);
            await db.ExecuteAsync(Cmd("""
                SELECT dbo.shop_task_payment(@Id,@at)
                """, new { order.Id, at = NormalizePaidAt(input) }, tx, ct));
        }
        else if (order.OrderStatus == 1 && order.PaymentStatus == 0)
            await ExpireLockedAsync(db, tx, order.Id, input.OrderKey, ct);

        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.OnlineStockPayment(PaymentKey,ShopOrderId,PaidAmount,PaidOnUtc,Status,IsSimulated)
            VALUES(@PaymentKey,@Id,@Amount,@paidOn,@status,@IsSimulated)
            """, new { input.PaymentKey, order.Id, input.Amount, paidOn = NormalizePaidAt(input), status, input.IsSimulated }, tx, ct));
        await ShopAuditWriter.WriteAsync(db, tx, "OnlineStockPayment", input.PaymentKey, status, null, null,
            new { input.OrderKey, input.Amount, input.CurrencyCode }, ct);
        return await FinishAsync(status);

        async Task<OnlineStockPaymentResult> FinishAsync(string outcome)
        {
            var result = new OnlineStockPaymentResult(input.PaymentKey, input.OrderKey, outcome);
            await PaymentWebhookReplay.SaveAsync(db, tx, envelope, result, ct);
            await tx.CommitAsync(ct);
            return result;
        }
    }

    private static async Task PostMockOrderReceiptAsync(NpgsqlConnection db,NpgsqlTransaction tx,OnlineStockPaymentInput input,
        long orderId,string source,string subject,CancellationToken ct)
    {
        var account=await db.ExecuteScalarAsync<long?>(Cmd("""
            SELECT Id FROM dbo.FundAccount WHERE Kind=2 AND IsDefault AND IsActive ORDER BY Id LIMIT 1
            """,null,tx,ct))??throw new ShopOperationException("缺少启用的默认平台钱包。",409,"repair_receipt_account_required");
        var actor=new Guid("c79063ac-458b-49ba-ac96-a624a6bc35fa");
        var occurred=NormalizePaidAt(input);
        var summary=$"{subject}模拟收款";
        await ShopFunds.PostMockOrderReceiptAsync(db,tx,actor,input.PaymentKey,input.OrderKey,account,input.Amount,occurred,source,summary,ct);
        var auxiliary=FormattableString.Invariant($"order:{orderId}");
        await ShopVouchers.PostBusinessEventAsync(db,tx,actor,source,input.PaymentKey,DateOnly.FromDateTime(occurred),
            [new("FundWallet:D",input.Amount,AuxiliaryKey:auxiliary,Summary:$"{subject}订单模拟收款"),
             new("CustomerAdvance:C",-input.Amount,AuxiliaryKey:auxiliary,Summary:$"{subject}订单预收款")],
            $"{summary} · 订单 {input.OrderKey:D}",ct);
    }

    internal static async Task ExpireOrdersAsync(NpgsqlConnection db, int limit, CancellationToken ct)
    {
        for (var count = 0; count < limit; count++)
        {
            await using var tx = await db.BeginTransactionAsync(ct);
            var state = await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
            if (!state.InventoryEnabled) return;
            var order = await db.QuerySingleOrDefaultAsync<DueOrder>(Cmd("""
                SELECT Id,ShopOrderKey FROM dbo.ShopOrder
                WHERE OrderStatus=1 AND PaymentStatus=0 AND StockPaymentDeadline<=clock_timestamp()
                ORDER BY StockPaymentDeadline,Id LIMIT 1 FOR UPDATE SKIP LOCKED
                """, null, tx, ct));
            if (order is null) return;
            await ExpireLockedAsync(db, tx, order.Id, order.ShopOrderKey, ct);
            await tx.CommitAsync(ct);
        }
    }

    private static Task ExpireLockedAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, Guid orderKey,
        CancellationToken ct) => CloseUnpaidLockedAsync(db, tx, orderId, orderKey, "expired", ct);

    private static async Task CloseUnpaidLockedAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId,
        Guid orderKey, string outcome, CancellationToken ct)
    {
        var rows = await db.QueryAsync<HeldStock>(Cmd("""
            SELECT Id,ProductId,Quantity,Status::int Status FROM dbo.InventoryReservation WHERE ShopOrderId=@orderId AND Status=0
            ORDER BY ProductId,WarehouseId,Id
            """, new { orderId }, tx, ct));
        foreach (var row in rows)
            await db.ExecuteAsync(Cmd("SELECT dbo.inventory_release(@Id,@ProductId,@reason)",
                new { row.Id, row.ProductId, reason = outcome == "expired" ? "expired" : "canceled" }, tx, ct));
        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.ShopOrder SET OrderStatus=4,UpdatedOnUtc=clock_timestamp(),RowVersion=RowVersion+1 WHERE Id=@orderId
            """, new { orderId }, tx, ct));
        await ShopPos.RestoreOnlinePointsAsync(db, tx, orderId, 1, ct);
        var person = await db.ExecuteScalarAsync<Guid?>(Cmd("SELECT GlobalPersonId FROM dbo.ShopOrder WHERE Id=@orderId",new {orderId},tx,ct));
        if(person is { } owner)
            await ShopPos.RestoreClaimedCouponAsync(db,tx,orderId,owner,ct);
        var action = outcome == "expired" ? "StockReservationExpired" : "StockPaymentTerminated";
        await ShopAuditWriter.WriteAsync(db, tx, "ShopOrder", orderKey, action, null, null, new { orderId, outcome }, ct);
    }

    internal static async Task RestoreUnshippedAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, Guid refundKey,
        Guid actor, CancellationToken ct)
    {
        var rows = await db.QueryAsync<CommittedStock>(Cmd("""
            SELECT r.Id,r.ProductId,r.WarehouseId,c.QuantityRemaining,c.CostRemaining
            FROM dbo.OnlineStockCommit c JOIN dbo.InventoryReservation r ON r.Id=c.ReservationId
            WHERE r.ShopOrderId=@orderId AND c.QuantityRemaining>0
            ORDER BY r.ProductId,r.WarehouseId,r.Id FOR UPDATE OF c
            """, new { orderId }, tx, ct));
        foreach (var row in rows)
        {
            await db.ExecuteAsync(Cmd("""
                SELECT * FROM dbo.inventory_post(@ProductId,@WarehouseId,@QuantityRemaining,
                    CAST(round(@CostRemaining/@QuantityRemaining,4) AS numeric),'SalesReturn',@refundKey,NULL,@key,@actor,NULL,@CostRemaining);
                UPDATE dbo.OnlineStockCommit SET QuantityRemaining=0,CostRemaining=0 WHERE ReservationId=@Id;
                """, new { row.Id, row.ProductId, row.WarehouseId, row.QuantityRemaining, row.CostRemaining, refundKey,
                    key = $"OnlineUnshipped:{refundKey:N}:{row.Id}", actor }, tx, ct));
        }
    }

    internal static async Task RestoreUndeliveredAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, Guid refundKey,
        Guid actor, CancellationToken ct)
    {
        var demand = await ShopSales.ReadUndeliveredRestoreDemandAsync(db, tx, orderId, refundKey, ct);
        var rows = await db.QueryAsync<CommittedStock>(Cmd("""
            SELECT r.Id,r.ProductId,r.WarehouseId,c.QuantityRemaining,c.CostRemaining
            FROM dbo.OnlineStockCommit c JOIN dbo.InventoryReservation r ON r.Id=c.ReservationId
            WHERE r.ShopOrderId=@orderId AND r.ProductId=ANY(@products) AND c.QuantityRemaining>0
            ORDER BY r.ProductId,r.WarehouseId,r.Id FOR UPDATE OF c
            """, new { orderId, products = demand.Keys.ToArray() }, tx, ct));
        foreach (var row in rows)
        {
            var quantity = Math.Min(demand[row.ProductId], row.QuantityRemaining);
            if (quantity == 0) continue;
            await db.ExecuteAsync(Cmd("""
                WITH allocation AS MATERIALIZED (
                    SELECT -dbo.inventory_outflow_amount(@CostRemaining,@QuantityRemaining,@quantity) AS Cost
                ), reversal AS MATERIALIZED (
                    SELECT p.ledger_id FROM allocation a CROSS JOIN LATERAL dbo.inventory_post(@ProductId,@WarehouseId,@quantity,
                        round(a.Cost/@quantity,4),'SalesReturn',@refundKey,NULL,@key,@actor,'未交付退款回补',a.Cost) p
                )
                UPDATE dbo.OnlineStockCommit c SET QuantityRemaining=c.QuantityRemaining-@quantity,CostRemaining=c.CostRemaining-a.Cost
                FROM allocation a CROSS JOIN reversal r WHERE c.ReservationId=@Id
                """, new { row.Id, row.ProductId, row.WarehouseId, row.QuantityRemaining, row.CostRemaining, quantity,
                refundKey, key = $"OnlineUndelivered:{refundKey:N}:{row.Id}", actor }, tx, ct));
            demand[row.ProductId] -= quantity;
        }
        if (demand.Values.Any(quantity => quantity != 0))
            throw UndeliveredStockMismatch();
    }

    internal static async Task ValidateUndeliveredStockAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId,
        Guid refundKey, CancellationToken ct)
    {
        var demand = await ShopSales.ReadUndeliveredRestoreDemandAsync(db, tx, orderId, refundKey, ct);
        var stock = (await db.QueryAsync<CommittedQuantity>(Cmd("""
            SELECT r.ProductId,sum(c.QuantityRemaining) AS Quantity
            FROM dbo.OnlineStockCommit c JOIN dbo.InventoryReservation r ON r.Id=c.ReservationId
            WHERE r.ShopOrderId=@orderId GROUP BY r.ProductId
            """, new { orderId }, tx, ct))).ToDictionary(row => row.ProductId, row => row.Quantity);
        if (demand.Any(line => stock.GetValueOrDefault(line.Key) < line.Value))
            throw UndeliveredStockMismatch();
    }

    private static ShopOperationException UndeliveredStockMismatch() =>
        new("未交付数量与支付扣减库存不符，请核对。", 409, "undelivered_stock_mismatch");

    private static DateTime NormalizePaidAt(OnlineStockPaymentInput input) =>
        new(input.PaidAt.UtcTicks - input.PaidAt.UtcTicks % 10, DateTimeKind.Utc);

    private static CommandDefinition Cmd(string sql, object? values, NpgsqlTransaction? tx, CancellationToken ct) =>
        new(sql, values, tx, cancellationToken: ct);

    private sealed record OnlineOrder(long Id, string CurrencyCode, decimal PayableAmount, int OrderStatus, int PaymentStatus,
        DateTime StockPaymentDeadline);
    private sealed record DueOrder(long Id, Guid ShopOrderKey);
    private sealed record HeldStock(long Id, long ProductId, decimal Quantity, int Status);
    private sealed record PaymentRow(long ShopOrderId, decimal PaidAmount, DateTime PaidOnUtc, string Status, bool? IsSimulated);
    private sealed record CommittedStock(long Id, long ProductId, long WarehouseId, decimal QuantityRemaining, decimal CostRemaining);
    private sealed record CommittedQuantity(long ProductId, decimal Quantity);
}
