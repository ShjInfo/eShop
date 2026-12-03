using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal sealed record PosChannelCheckout(Guid ShopKey, string Channel, string Merchant, string ChannelOrder,
    string Currency, decimal Amount, PosSaleInput Sale);

internal sealed record PosChannelRefund(Guid RefundKey, Guid AttemptKey, string ChannelRefund, decimal Amount, PosRefundInput Return);

internal sealed record PosChannelEvidence(Guid ShopKey, string Channel, string Merchant, string ChannelOrder,
    string EventId, string Currency, decimal Amount, string Outcome, string? ChannelRefund = null);

internal sealed record PosChannelStatus(string State, long? BusinessId);

internal interface IPosPaymentEventVerifier
{
    PosChannelEvidence? Verify(ReadOnlyMemory<byte> payload, string proof);
}

internal static partial class ShopPos
{
    internal static Task<PosChannelStatus?> ChannelPaymentStatusAsync(NpgsqlConnection db, Guid key, CancellationToken ct) =>
        db.QuerySingleOrDefaultAsync<PosChannelStatus>(Cmd(
            "SELECT State,ShopOrderId BusinessId FROM dbo.PosPaymentAttempt WHERE AttemptKey=@key", new { key }, null, ct));

    internal static Task<PosChannelStatus?> ChannelRefundStatusAsync(NpgsqlConnection db, Guid key, CancellationToken ct) =>
        db.QuerySingleOrDefaultAsync<PosChannelStatus>(Cmd(
            "SELECT State,SalesReturnId BusinessId FROM dbo.PosRefundRequest WHERE RefundKey=@key", new { key }, null, ct));

    internal static async Task<string> BeginChannelPaymentAsync(NpgsqlConnection db, Guid actor, bool owner, string mode,
        PosChannelCheckout request, CancellationToken ct)
    {
        var sale = request.Sale;
        if (sale.CustomerPhone is not null || sale.SaleKey == Guid.Empty || sale.Tender is not { Method: "BankCard" or "AggregateQr" } ||
            sale.Lines is not { Length: > 0 and <= 100 } || sale.Lines.Any(line =>
                line is null || line.OverridePrice.HasValue || line.ProductId <= 0 || line.Quantity is <= 0 or > 100000 || decimal.Truncate(line.Quantity) != line.Quantity) ||
            sale.Lines.Select(line => line.ProductId).Distinct().Count() != sale.Lines.Length ||
            sale.RedeemPoints < 0 || request.Currency != "CNY" || !ValidMoney(request.Amount) || request.Amount <= 0 ||
            !Identifier(request.Channel) || !Identifier(request.Merchant) || !Identifier(request.ChannelOrder))
            throw Invalid("支付请求无效。");

        var hash = ChannelHash(new { actor, mode, request });
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        await LockRequestAsync(db, tx, sale.SaleKey, ct);
        if (await ReadAttemptAsync(db, tx, sale.SaleKey, ct) is { } existing)
            return Replay(existing.State, existing.RequestHash, hash);
        if (await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.ShopOrder WHERE ShopOrderKey=@SaleKey)
            """, new { sale.SaleKey }, tx, ct)))
            throw Conflict("销售键已使用。", "duplicate_request");
        var shop = await db.QuerySingleAsync<ChannelShop>(Cmd("SELECT ShopInstanceKey,HostingMode FROM dbo.ShopInstance WHERE Id=1", null, tx, ct));
        if (shop.ShopInstanceKey != request.ShopKey || shop.HostingMode != mode)
            throw Conflict("支付请求的店铺或承载方式不符。", "pos_channel_scope_mismatch");
        var shift = await LockShift(db, tx, actor, owner, sale.ShiftId, mode, ct);
        var products = (await db.QueryAsync<ChannelPrice>(Cmd("""
            SELECT Id,Price FROM dbo.Product WHERE Id=ANY(@ids) AND NOT Deleted ORDER BY Id FOR UPDATE
            """, new { ids = sale.Lines.Select(line => line.ProductId).ToArray() }, tx, ct))).ToDictionary(row => row.Id, row => row.Price);
        if (products.Count != sale.Lines.Length)
            throw Invalid("付款商品不存在。");
        await RequirePosEligibleProductsAsync(db, tx, products.Keys.ToArray(), ct);
        var member = await FindMemberAsync(db, tx, sale.MemberCode, ct);
        if (sale.RedeemPoints > 0 && (member is null ||
            await db.ExecuteScalarAsync<long>(Cmd("SELECT dbo.member_point_available(@member)", new { member }, tx, ct)) < sale.RedeemPoints))
            throw Conflict("会员可用积分不足。", "pos_points_insufficient");
        var coupon = LooksLikeGrant(sale.CouponCode)
            ? await FindClaimedCouponAsync(db, tx, sale.CouponCode!, member, sale.Lines, products, ct)
            : await FindCouponAsync(db, tx, sale.CouponCode, ct);
        var couponDiscount = coupon?.Discount ?? 0;
        var amount = sale.Lines.Sum(line => products[line.ProductId] * line.Quantity) - couponDiscount - PosPointPolicy.Discount(sale.RedeemPoints);
        if (amount != request.Amount)
            throw Conflict("渠道请求金额与应收不符。", "pos_channel_amount_mismatch");

        try
        {
            var (rules, revision) = await ReadLossPolicyAsync(db, tx, ct);
            var original = sale.Lines.Sum(line => products[line.ProductId] * line.Quantity);
            await CheckSaleDiscountAsync(db, tx, actor, mode, "channel-sale", sale.SaleKey.ToString("N"), request,
                sale.Lines, original, original, original - amount, rules, revision, ct);
        }
        catch (LossDenied error)
        {
            await tx.RollbackAsync(ct);
            await PersistLossDenialAsync(db, error, ct);
            throw;
        }
        var checkout = sale with { ExpectedAmount = amount, Tender = sale.Tender with { Provider = "External", Received = amount } };
        var json = JsonSerializer.Serialize(new ChannelCheckoutSnapshot(checkout, products, couponDiscount));
        var inserted = await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.PosPaymentAttempt(AttemptKey,ShopKey,Actor,IsOwner,Mode,ShiftId,TerminalId,Channel,Merchant,
                ChannelOrder,Currency,Amount,Checkout,RequestHash)
            VALUES(@SaleKey,@ShopKey,@actor,@owner,@mode,@ShiftId,@TerminalId,@Channel,@Merchant,@ChannelOrder,@Currency,
                @amount,CAST(@json AS jsonb),@hash) ON CONFLICT DO NOTHING
            """, new { sale.SaleKey, request.ShopKey, actor, owner, mode, sale.ShiftId, shift.TerminalId, request.Channel,
                request.Merchant, request.ChannelOrder, request.Currency, amount, json, hash }, tx, ct));
        if (inserted == 0)
            throw Conflict("渠道订单号已绑定。", "duplicate_request");
        await tx.CommitAsync(ct);
        return "Pending";
    }

    internal static async Task<string> BeginChannelRefundAsync(NpgsqlConnection db, Guid actor, bool owner,
        PosChannelRefund request, CancellationToken ct)
    {
        if (request.RefundKey == Guid.Empty || !Identifier(request.ChannelRefund) || !ValidMoney(request.Amount) || request.Amount <= 0 ||
            request.Return.Lines is not { Length: > 0 and <= 100 } || request.Return.Lines.Any(line =>
                line is null || line.DeliveryItemId <= 0 || line.Quantity <= 0 || decimal.Truncate(line.Quantity) != line.Quantity) ||
            request.Return.Lines.Select(line => line.DeliveryItemId).Distinct().Count() != request.Return.Lines.Length ||
            request.Return.Reason?.Length > 500)
            throw Invalid("渠道退款请求无效。");

        var hash = ChannelHash(new { actor, request });
        await using var tx = await db.BeginTransactionAsync(ct);
        await LockRequestAsync(db, tx, request.RefundKey, ct);
        if (await ReadRefundAsync(db, tx, request.RefundKey, ct) is { } existing)
            return Replay(existing.State, existing.RequestHash, hash);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        var attempt = await ReadAttemptAsync(db, tx, request.AttemptKey, ct, locked: true);
        if (attempt?.ShopOrderId is not { } orderId)
            throw Conflict("原支付尚未入账。", "pos_channel_not_posted");
        var shift = await LockShift(db, tx, actor, owner, request.Return.ShiftId, attempt.Mode, ct);
        if (shift.TerminalId != attempt.TerminalId)
            throw Conflict("退款班次不属于原支付终端。", "pos_channel_scope_mismatch");
        var refunded = await db.ExecuteScalarAsync<decimal>(Cmd(
            "SELECT RefundedAmount FROM dbo.PosPayment WHERE ShopOrderId=@orderId", new { orderId }, tx, ct));
        if (request.Amount > attempt.Amount - refunded)
            throw Conflict("退款金额超过原付款余额。", "pos_refund_exceeds_payment");
        if (await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.PosRefundRequest WHERE AttemptKey=@AttemptKey AND State<>'Posted')
            """, new { request.AttemptKey }, tx, ct)))
            throw Conflict("原付款还有待核实或待入账的退款。", "pos_channel_refund_pending");

        var items = (await db.QueryAsync<ChannelReturnLine>(Cmd("""
            SELECT di.Id,di.Quantity,e.Revenue,COALESCE(r.Quantity,0) Returned
            FROM dbo.SalesDeliveryItem di
            JOIN dbo.shop_gross_profit_events(@orderId) e ON e.EventKind='Delivery' AND e.EventItemId=di.Id
            LEFT JOIN LATERAL (
                SELECT sum(i.Quantity) Quantity FROM dbo.SalesReturnItem i JOIN dbo.SalesReturn h ON h.Id=i.SalesReturnId
                WHERE i.SalesDeliveryItemId=di.Id AND h.Status=1
            ) r ON true WHERE di.Id=ANY(@ids)
            """, new { orderId, ids = request.Return.Lines.Select(line => line.DeliveryItemId).ToArray() }, tx, ct)))
            .ToDictionary(row => row.Id);
        var quoted = 0m;
        foreach (var line in request.Return.Lines)
        {
            if (!items.TryGetValue(line.DeliveryItemId, out var original) || line.Quantity > original.Quantity - original.Returned)
                throw Conflict("退款数量超出原单可退数量。", "pos_refund_exceeds_payment");
            quoted += decimal.Round(original.Revenue * (original.Returned + line.Quantity) / original.Quantity, 4, MidpointRounding.AwayFromZero)
                - decimal.Round(original.Revenue * original.Returned / original.Quantity, 4, MidpointRounding.AwayFromZero);
        }
        if (quoted != request.Amount)
            throw Conflict("退款金额与原单应退金额不符。", "pos_channel_amount_mismatch");
        await LockLossRefundsAsync(db, tx, ct);
        try
        {
            await CheckRefundLossAsync(db, tx, actor, attempt.Mode, "channel-refund", request.RefundKey.ToString("N"),
                request, quoted, $"销售单 #{orderId}，退货行 {string.Join(",", request.Return.Lines.Select(line => line.DeliveryItemId))}", ct);
        }
        catch (LossDenied error)
        {
            await tx.RollbackAsync(ct);
            await PersistLossDenialAsync(db, error, ct);
            throw;
        }
        var inserted = await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.PosRefundRequest(RefundKey,AttemptKey,Actor,IsOwner,ChannelRefund,Amount,ReturnInput,RequestHash)
            VALUES(@RefundKey,@AttemptKey,@actor,@owner,@ChannelRefund,@Amount,CAST(@json AS jsonb),@hash)
            ON CONFLICT DO NOTHING
            """, new { request.RefundKey, request.AttemptKey, actor, owner, request.ChannelRefund, request.Amount,
                json = JsonSerializer.Serialize(request.Return), hash }, tx, ct));
        if (inserted == 0)
            throw Conflict("渠道退款单号已绑定。", "duplicate_request");
        await tx.CommitAsync(ct);
        return "Pending";
    }

    internal static async Task<string> AcceptChannelEvidenceAsync(NpgsqlConnection db, IPosPaymentEventVerifier verifier,
        ReadOnlyMemory<byte> payload, string proof, CancellationToken ct)
    {
        var evidence = verifier.Verify(payload, proof)
            ?? throw new ShopOperationException("渠道证据验签失败。", 403, "pos_channel_signature_invalid");
        if (!Identifier(evidence.EventId) || evidence.Outcome is not ("Pending" or "Failed" or "Succeeded"))
            throw Invalid("渠道事件无效。");
        await using var tx = await db.BeginTransactionAsync(ct);
        var attempt = await db.QuerySingleOrDefaultAsync<ChannelAttempt>(Cmd(AttemptColumns + """
             WHERE Channel=@Channel AND Merchant=@Merchant AND ChannelOrder=@ChannelOrder FOR UPDATE
            """, evidence, tx, ct)) ?? throw new ShopOperationException("渠道单号不存在。", 404, "pos_channel_order_unknown");
        if (attempt.ShopKey != evidence.ShopKey || attempt.Currency != evidence.Currency)
            throw Conflict("渠道事件归属或币种不符。", "pos_channel_scope_mismatch");
        var refund = evidence.ChannelRefund is null ? null : await db.QuerySingleOrDefaultAsync<ChannelRefund>(Cmd(RefundColumns + """
             WHERE AttemptKey=@AttemptKey AND ChannelRefund=@ChannelRefund FOR UPDATE
            """, new { attempt.AttemptKey, evidence.ChannelRefund }, tx, ct))
            ?? throw new ShopOperationException("渠道退款单号不存在。", 404, "pos_channel_order_unknown");
        if (evidence.Amount != (refund?.Amount ?? attempt.Amount))
            throw Conflict("渠道事件金额不符。", "pos_channel_amount_mismatch");

        var hash = ChannelHash(evidence);
        var args = new { evidence.Channel, evidence.Merchant, evidence.EventId, attempt.AttemptKey,
            refundKey = refund?.RefundKey, hash, evidence.Outcome };
        var inserted = await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.PosPaymentEvent(Channel,Merchant,EventId,AttemptKey,RefundKey,RequestHash,Outcome)
            VALUES(@Channel,@Merchant,@EventId,@AttemptKey,@refundKey,@hash,@Outcome)
            ON CONFLICT DO NOTHING
            """, args, tx, ct));
        if (inserted == 0 && await db.ExecuteScalarAsync<string>(Cmd("""
            SELECT RequestHash FROM dbo.PosPaymentEvent WHERE Channel=@Channel AND Merchant=@Merchant AND EventId=@EventId
            """, args, tx, ct)) != hash)
            throw Conflict("渠道事件编号已被不同内容使用。", "duplicate_request");

        var prior = refund?.State ?? attempt.State;
        var next = prior is "Confirmed" or "Posted" ? prior : evidence.Outcome switch
        {
            "Succeeded" => "Confirmed",
            "Failed" => "Failed",
            _ => prior
        };
        if (next != prior)
            await db.ExecuteAsync(Cmd(refund is null
                ? "UPDATE dbo.PosPaymentAttempt SET State=@next WHERE AttemptKey=@AttemptKey"
                : "UPDATE dbo.PosRefundRequest SET State=@next WHERE RefundKey=@refundKey",
                new { next, attempt.AttemptKey, refundKey = refund?.RefundKey }, tx, ct));
        await tx.CommitAsync(ct);
        return next;
    }

    internal static async Task<PosReceipt> PostChannelPaymentAsync(NpgsqlConnection db, Guid key, CancellationToken ct)
    {
        var row = await ReadAttemptAsync(db, null, key, ct) ?? throw Conflict("支付请求不存在。", "pos_channel_order_unknown");
        if (row.State is not ("Confirmed" or "Posted"))
            throw Conflict("渠道付款尚未确认。", "pos_channel_not_confirmed");
        return await SellAsync(db, row.Actor, row.IsOwner, row.Mode, key.ToString("N"), DecodeCheckout(row.Checkout).Sale,
            false, _ => Task.FromResult(false), ct, key);
    }

    internal static async Task<PosRefundResult> PostChannelRefundAsync(NpgsqlConnection db, Guid key, CancellationToken ct)
    {
        var refund = await ReadRefundAsync(db, null, key, ct);
        if (refund is null || refund.State is not ("Confirmed" or "Posted"))
            throw Conflict("渠道退款尚未确认。", "pos_channel_not_confirmed");
        var attempt = await ReadAttemptAsync(db, null, refund.AttemptKey, ct);
        if (attempt?.ShopOrderId is not { } orderId)
            throw Conflict("原支付尚未入账。", "pos_channel_not_posted");
        return await RefundAsync(db, refund.Actor, refund.IsOwner, attempt.Mode, key.ToString("N"), orderId,
            JsonSerializer.Deserialize<PosRefundInput>(refund.ReturnInput)!, _ => Task.FromResult(false), ct, key);
    }

    private static async Task<ChannelAttempt> LockConfirmedAttemptAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid key, CancellationToken ct) =>
        await ReadAttemptAsync(db, tx, key, ct, locked: true) is { State: "Confirmed" } attempt
            ? attempt : throw Conflict("渠道付款尚未确认。", "pos_channel_not_confirmed");

    private static async Task<ChannelRefund> LockConfirmedRefundAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid key, long orderId, CancellationToken ct)
    {
        var refund = await db.QuerySingleOrDefaultAsync<ChannelRefund>(Cmd(RefundColumns + """
             WHERE RefundKey=@key AND AttemptKey=(SELECT AttemptKey FROM dbo.PosPaymentAttempt WHERE ShopOrderId=@orderId)
             FOR UPDATE
            """, new { key, orderId }, tx, ct));
        return refund is { State: "Confirmed" } ? refund
            : throw Conflict("渠道退款尚未确认。", "pos_channel_not_confirmed");
    }

    private static Task<ChannelAttempt?> ReadAttemptAsync(NpgsqlConnection db, NpgsqlTransaction? tx, Guid key,
        CancellationToken ct, bool locked = false) =>
        db.QuerySingleOrDefaultAsync<ChannelAttempt>(Cmd(AttemptColumns + " WHERE AttemptKey=@key" + (locked ? " FOR UPDATE" : ""), new { key }, tx, ct));
    private static Task<ChannelRefund?> ReadRefundAsync(NpgsqlConnection db, NpgsqlTransaction? tx, Guid key, CancellationToken ct) =>
        db.QuerySingleOrDefaultAsync<ChannelRefund>(Cmd(RefundColumns + " WHERE RefundKey=@key", new { key }, tx, ct));
    private static Task LockRequestAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid key, CancellationToken ct) =>
        db.ExecuteAsync(Cmd("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))", new { key = key.ToString("N") }, tx, ct));
    private static string ChannelHash(object input) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input)));
    private static string Replay(string state, string previous, string current) => previous == current ? state
        : throw Conflict("幂等键已用于不同的请求。", "duplicate_request");
    private static bool Identifier(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 160;
    private static ChannelCheckoutSnapshot DecodeCheckout(string json) => JsonSerializer.Deserialize<ChannelCheckoutSnapshot>(json)!;
    private const string AttemptColumns = """
        SELECT AttemptKey,ShopKey,Actor,IsOwner,Mode,TerminalId,Currency,Amount,Checkout::text Checkout,
            RequestHash,State,ShopOrderId FROM dbo.PosPaymentAttempt
        """;
    private const string RefundColumns = """
        SELECT RefundKey,AttemptKey,Actor,IsOwner,Amount,ReturnInput::text ReturnInput,RequestHash,State FROM dbo.PosRefundRequest
        """;
    private sealed record ChannelShop(Guid ShopInstanceKey, string? HostingMode);
    private sealed record ChannelPrice(long Id, decimal Price);
    private sealed record ChannelCheckoutSnapshot(PosSaleInput Sale, Dictionary<long, decimal> Prices, decimal CouponDiscount);
    private sealed record ChannelAttempt(Guid AttemptKey, Guid ShopKey, Guid Actor, bool IsOwner, string Mode, long TerminalId,
        string Currency, decimal Amount, string Checkout, string RequestHash, string State, long? ShopOrderId);
    private sealed record ChannelRefund(Guid RefundKey, Guid AttemptKey, Guid Actor, bool IsOwner,
        decimal Amount, string ReturnInput, string RequestHash, string State);
    private sealed record ChannelReturnLine(long Id, decimal Quantity, decimal Revenue, decimal Returned);
}
