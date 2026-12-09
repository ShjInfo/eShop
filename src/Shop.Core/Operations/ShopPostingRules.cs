using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopPostingRules
{
    internal sealed record PosFunding(long AccountId, int Kind)
    {
        internal string Account => Kind switch { 0 => "FundCash:D", 1 => "FundBank:D", _ => "FundWallet:D" };
        internal string Auxiliary => FormattableString.Invariant($"fund:{AccountId}");
    }
    // Positive amounts are debits. A mapped account uses Event:D, Event:C or Event:T.
    internal sealed record Leg(string Account, decimal Amount, long? SupplierId = null, long? CustomerId = null,
        long? ProductId = null, long? WarehouseId = null, string? AuxiliaryKey = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Summary = null);

    internal static async Task<ShopVoucherLineInput[]> ResolveAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long periodId, Leg[] legs, CancellationToken ct)
    {
        var mapped = legs.Where(leg => leg.Amount != 0 && leg.Account.Contains(':'))
            .Select(leg => leg.Account[..leg.Account.IndexOf(':')]).Distinct().ToArray();
        var mappings = (await db.QueryAsync<Mapping>(ShopVouchers.Cmd("""
            SELECT DISTINCT ON (BusinessEvent) BusinessEvent,DebitAccountCode,CreditAccountCode,TaxAccountCode,IsActive
            FROM dbo.AccountMapping WHERE BusinessEvent=ANY(@mapped) AND (PeriodId=@periodId OR PeriodId IS NULL)
            ORDER BY BusinessEvent,PeriodId NULLS LAST
            """, new { periodId, mapped }, tx, ct))).ToDictionary(mapping => mapping.BusinessEvent);

        return legs.Where(leg => leg.Amount != 0).Select(leg =>
        {
            var separator = leg.Account.IndexOf(':');
            var code = leg.Account;
            if (separator >= 0)
            {
                if (!mappings.TryGetValue(code[..separator], out var mapping) || !mapping.IsActive)
                    throw new ShopOperationException("该业务的会计科目映射未启用。", 409, "account_mapping_inactive");
                // 方向后缀只允许 D/C/T。未知后缀不能静默落到税费科目，否则拼错的借贷方向会记成税额。
                code = (code[^1] switch
                {
                    'D' => mapping.DebitAccountCode,
                    'C' => mapping.CreditAccountCode,
                    'T' => mapping.TaxAccountCode,
                    _ => throw new ShopOperationException("会计科目映射的方向后缀须为 D、C 或 T。", 409, "account_mapping_invalid")
                }) ?? throw new ShopOperationException("该业务缺少税费科目映射。", 409, "account_mapping_required");
            }
            return new ShopVoucherLineInput(code, Math.Max(leg.Amount, 0), Math.Max(-leg.Amount, 0),
                leg.SupplierId, leg.CustomerId, leg.ProductId, leg.WarehouseId, leg.AuxiliaryKey, leg.Summary);
        }).ToArray();
    }

    internal static async Task PurchaseAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor,
        string source, Guid key, DateTime occurred, long supplierId, decimal total, decimal tax, CancellationToken ct)
    {
        var receipt = source == "GoodsReceipt";
        var inventorySource = receipt ? "PurchaseReceipt" : source;
        var moves = await MovesAsync(db, tx, key, [inventorySource], ct);
        var inventory = moves.Sum(move => move.Amount);
        var payable = receipt ? -total : total;
        var legs = moves.Select(move => new Leg(source + (receipt ? ":D" : ":C"), move.Amount,
            supplierId, ProductId: move.ProductId, WarehouseId: move.WarehouseId)).ToList();
        // The P1 inventory ledger uses rounded unit costs. Keep its precision tail in the provisional payable account.
        var taxDelta = receipt ? tax : -tax;
        legs.Add(new("PurchaseTax:D", taxDelta, supplierId));
        legs.Add(new("PurchaseRounding:D", -inventory - payable - taxDelta, supplierId));
        legs.Add(new(source + (receipt ? ":C" : ":D"), payable, supplierId));
        var origin = receipt ? null : await db.ExecuteScalarAsync<string>(ShopVouchers.Cmd("""
            SELECT to_char(g.ReceivedOnUtc AT TIME ZONE 'UTC','YYYY-MM') FROM dbo.PurchaseReturn r
            JOIN dbo.GoodsReceipt g ON g.Id=r.GoodsReceiptId WHERE r.PurchaseReturnKey=@key
            """, new { key }, tx, ct));
        await ShopVouchers.PostBusinessEventAsync(db, tx, actor, source, key, DateOnly.FromDateTime(occurred),
            legs.ToArray(), origin is null ? null : "原收货期间 " + origin, ct, useCurrentPeriodForHistoricalReturn: !receipt);
    }

    internal static async Task SaleAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, string source,
        Guid key, long orderId, CancellationToken ct, PosFunding? funding = null)
    {
        var returns = source == "SalesReturn";
        var header = await db.QuerySingleAsync<Sale>(ShopVouchers.Cmd(returns ? """
            SELECT r.CreatedOnUtc Occurred,o.CustomerId,o.CurrencyCode::text CurrencyCode,
                (SELECT left(string_agg(DISTINCT to_char(d.DeliveredOnUtc AT TIME ZONE 'UTC','YYYY-MM'), ','
                    ORDER BY to_char(d.DeliveredOnUtc AT TIME ZONE 'UTC','YYYY-MM')),450)
                 FROM dbo.SalesReturnItem ri JOIN dbo.SalesDeliveryItem di ON di.Id=ri.SalesDeliveryItemId
                 JOIN dbo.SalesDelivery d ON d.Id=di.SalesDeliveryId WHERE ri.SalesReturnId=r.Id) OriginPeriods
            FROM dbo.SalesReturn r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE r.ReturnKey=@key
            """ : """
            SELECT d.DeliveredOnUtc Occurred,o.CustomerId,o.CurrencyCode::text CurrencyCode,NULL::text OriginPeriods
            FROM dbo.SalesDelivery d JOIN dbo.ShopOrder o ON o.Id=d.ShopOrderId WHERE d.DeliveryKey=@key
            """, new { key }, tx, ct));
        if (header.CurrencyCode != "CNY")
            throw new ShopOperationException("当前总账仅支持 CNY。", 409, "currency_not_supported");

        var revenues = await db.QueryAsync<Revenue>(ShopVouchers.Cmd("""
            WITH events AS (SELECT * FROM dbo.shop_gross_profit_events(@orderId)),
            deliveries AS (
                SELECT e.*,i.ProductId,i.TaxAmount,i.Quantity Ordered,
                    sum(e.Quantity) OVER(PARTITION BY e.OrderItemId ORDER BY e.EventItemId) Delivered
                FROM events e JOIN dbo.ShopOrderItem i ON i.Id=e.OrderItemId WHERE e.EventKind='Delivery'
            ), taxed AS (
                SELECT d.*,least(d.Revenue,round(d.TaxAmount*d.Delivered/d.Ordered,4)
                    -round(d.TaxAmount*(d.Delivered-d.Quantity)/d.Ordered,4)) Tax
                FROM deliveries d
            ), returns AS (
                SELECT e.*,sum(-e.Quantity) OVER(PARTITION BY e.OriginDeliveryItemId ORDER BY e.EventItemId) Returned
                FROM events e WHERE e.EventKind='Return'
            )
            SELECT ProductId,Revenue Amount,Tax,EventItemId FROM taxed WHERE EventKey=@key AND NOT @returns
            UNION ALL
            SELECT d.ProductId,r.Revenue, -least(-r.Revenue,round(d.Tax*r.Returned/d.Quantity,4)
                -round(d.Tax*(r.Returned+r.Quantity)/d.Quantity,4)),r.EventItemId
            FROM returns r JOIN taxed d ON d.EventItemId=r.OriginDeliveryItemId WHERE r.EventKey=@key AND @returns ORDER BY EventItemId
            """, new { orderId, key, returns }, tx, ct));
        var auxiliary = FormattableString.Invariant($"order:{orderId}");
        var legs = new List<Leg>();
        var advance = 0m;
        if (!returns && funding is null)
        {
            var capacity = await ShopOpenItems.AdvanceCapacityAsync(db, tx, orderId, ct);
            var period = await ShopAccounting.LockOpenPeriodAsync(db, tx, actor, header.Occurred.Year, header.Occurred.Month, ct);
            advance = Math.Min(capacity, await AvailableAdvanceAsync(db, tx, period.Id, auxiliary, header.Occurred, ct));
        }
        var advanceApplied = 0m;
        foreach (var revenue in revenues)
        {
            var appliedAdvance = Math.Min(advance, Math.Max(0, revenue.Amount));
            advance -= appliedAdvance;
            advanceApplied += appliedAdvance;
            legs.Add(new(source + (returns ? ":D" : ":C"), revenue.Tax-revenue.Amount,
                CustomerId: header.CustomerId, ProductId: revenue.ProductId, AuxiliaryKey: auxiliary));
            legs.Add(new(source + ":T", -revenue.Tax, CustomerId: header.CustomerId, ProductId: revenue.ProductId, AuxiliaryKey: auxiliary));
            legs.Add(funding is null
                ? new(source + (returns ? ":C" : ":D"), revenue.Amount-appliedAdvance,
                    CustomerId: header.CustomerId, AuxiliaryKey: auxiliary)
                : new(funding.Account, revenue.Amount, AuxiliaryKey: funding.Auxiliary));
            legs.Add(new("CustomerAdvance:D", appliedAdvance, CustomerId: header.CustomerId, AuxiliaryKey: auxiliary));
        }
        var moves = returns ? await MovesAsync(db, tx, key, [source], ct) :
            await db.QueryAsync<Move>(ShopVouchers.Cmd("""
                SELECT l.ProductId,d.WarehouseId,-l.CostAmount AS Amount
                FROM dbo.SalesDeliveryLine l JOIN dbo.SalesDelivery d ON d.Id=l.SalesDeliveryId
                WHERE d.DeliveryKey=@key AND l.CostAmount<>0 ORDER BY l.Id
                """, new { key }, tx, ct));
        foreach (var move in moves)
        {
            var costEvent = source + "Cost";
            legs.Add(new(costEvent + (returns ? ":D" : ":C"), move.Amount, ProductId: move.ProductId, WarehouseId: move.WarehouseId));
            legs.Add(new(costEvent + (returns ? ":C" : ":D"), -move.Amount, ProductId: move.ProductId, WarehouseId: move.WarehouseId));
        }
        var voucher = await ShopVouchers.PostBusinessEventAsync(db, tx, actor, source, key, DateOnly.FromDateTime(header.Occurred),
            legs.ToArray(), header.OriginPeriods is null ? null : "原发货期间 " + header.OriginPeriods, ct, returns);
        if (funding is null)
            await ShopOpenItems.ApplyAdvanceAsync(db, tx, actor, orderId, voucher.Header.Id, advanceApplied, header.Occurred, ct);
    }

    internal static async Task RefundAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, Guid key,
        DateTime occurred, long orderId, decimal receivable, decimal prepaid, CancellationToken ct)
    {
        var customer = await db.ExecuteScalarAsync<long?>(ShopVouchers.Cmd("SELECT CustomerId FROM dbo.ShopOrder WHERE Id=@orderId",
            new { orderId }, tx, ct));
        var auxiliary = FormattableString.Invariant($"order:{orderId}");
        // A returned sale has already reversed revenue. Paying it out clears the credit balance, not revenue again.
        await ShopVouchers.PostBusinessEventAsync(db, tx, actor, "Refund", key, DateOnly.FromDateTime(occurred),
            [new("RefundReceivable:D", receivable, CustomerId: customer, AuxiliaryKey: auxiliary),
             new("CustomerAdvance:D", prepaid, CustomerId: customer, AuxiliaryKey: auxiliary),
             new("Refund:C", -receivable-prepaid, CustomerId: customer, AuxiliaryKey: auxiliary)], null, ct);
    }

    internal static async Task SettlementAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor,
        ShopSettlementPush push, DateTime occurred, decimal paid, CancellationToken ct)
    {
        var order = await db.QuerySingleAsync<SettlementOrder>(ShopVouchers.Cmd("""
            SELECT Id,CustomerId FROM dbo.ShopOrder WHERE PlatformShopOrderKey=@PlatformShopOrderKey
                AND PlatformOrderGroupKey=@PlatformOrderGroupKey
            """, push, tx, ct));
        var key = FormattableString.Invariant($"order:{order.Id}");
        var clearing = push.GrossAmount - push.RefundAmount;
        await ShopVouchers.PostBusinessEventAsync(db, tx, actor, "Settlement", push.SettlementKey, DateOnly.FromDateTime(occurred),
            [new("Settlement:D", paid, AuxiliaryKey: key), new("SettlementFee:D", push.PlatformFee, AuxiliaryKey: key),
             new("SettlementDifference:D", clearing-paid-push.PlatformFee, AuxiliaryKey: key),
             new("Settlement:C", -clearing, CustomerId: order.CustomerId, AuxiliaryKey: key)], null, ct);
    }

    internal static async Task FundAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, Guid key,
        string source, int direction, decimal amount, int accountKind, long accountId, DateTime occurred,
        long? reversalOf, long? advanceOrderId, CancellationToken ct)
    {
        var fundCode = accountKind switch { 0 => "FundCash:D", 1 => "FundBank:D", 2 or 3 => "FundWallet:D", _ => throw UnsupportedSource() };
        if (reversalOf.HasValue)
        {
            // A reversal uses the original frozen accounts, even if the monthly mapping has since changed.
            var reverse = (await db.QueryAsync<Leg>(ShopVouchers.Cmd("""
                SELECT a.AccountCode Account,e.Credit-e.Debit Amount,e.SupplierId,e.CustomerId,e.ProductId,e.WarehouseId,e.AuxiliaryKey
                FROM dbo.FundTransaction f JOIN dbo.Voucher v ON v.SourceId=f.TransactionKey AND v.SourceType=f.SourceType
                    AND NOT v.IsReversal AND v.Status IN (1,2)
                JOIN dbo.VoucherEntry e ON e.VoucherId=v.Id JOIN dbo.Account a ON a.Id=e.AccountId
                WHERE f.Id=@reversalOf ORDER BY e.LineNo
                """, new { reversalOf }, tx, ct))).ToArray();
            if (reverse.Length != 0)
            {
                await ShopVouchers.PostBusinessEventAsync(db, tx, actor, source, key, DateOnly.FromDateTime(occurred), reverse,
                    FormattableString.Invariant($"原资金流水 {reversalOf}"), ct, useCurrentPeriodForHistoricalReturn: true);
                return;
            }
        }
        var original = reversalOf is null ? source : await db.ExecuteScalarAsync<string>(ShopVouchers.Cmd(
            "SELECT SourceType FROM dbo.FundTransaction WHERE Id=@reversalOf", new { reversalOf }, tx, ct));
        var counter = original switch
        {
            "ManualReceipt" when advanceOrderId.HasValue => "CustomerAdvance:D",
            "ManualReceipt" => "ManualReceipt:C",
            "ManualPayment" => "ManualPayment:D",
            "PurchasePayment" => "PurchasePayment:D",
            "Opening" when reversalOf.HasValue => "FundOpeningOffset:D", _ => throw UnsupportedSource()
        };
        var delta = direction == 1 ? amount : -amount;
        var orderKey = advanceOrderId.HasValue ? FormattableString.Invariant($"order:{advanceOrderId}") : null;
        var customer = advanceOrderId.HasValue ? await db.ExecuteScalarAsync<long?>(ShopVouchers.Cmd(
            "SELECT CustomerId FROM dbo.ShopOrder WHERE Id=@advanceOrderId", new { advanceOrderId }, tx, ct)) : null;
        await ShopVouchers.PostBusinessEventAsync(db, tx, actor, source, key, DateOnly.FromDateTime(occurred),
            [new(fundCode, delta, AuxiliaryKey: FormattableString.Invariant($"fund:{accountId}")),
             new(counter, -delta, CustomerId: customer, AuxiliaryKey: orderKey)],
            reversalOf is null ? null : FormattableString.Invariant($"原资金流水 {reversalOf}"), ct,
            useCurrentPeriodForHistoricalReturn: reversalOf is not null);
    }

    private static Task<decimal> AvailableAdvanceAsync(NpgsqlConnection db, NpgsqlTransaction tx, long periodId, string auxiliary,
        DateTime occurred, CancellationToken ct) => db.ExecuteScalarAsync<decimal>(ShopVouchers.Cmd("""
            WITH advance_account AS (
                SELECT DebitAccountCode AccountCode FROM dbo.AccountMapping
                WHERE BusinessEvent='CustomerAdvance' AND (PeriodId=@periodId OR PeriodId IS NULL)
                ORDER BY PeriodId NULLS LAST LIMIT 1
            ), opening AS (
                SELECT make_date(p.Year,p.Month,1) StartDate,e.Credit-e.Debit Balance
                FROM dbo.OpeningBalance e JOIN dbo.Account a ON a.Id=e.AccountId
                JOIN dbo.AccountingPeriod p ON p.Id=e.PeriodId
                WHERE a.AccountCode=(SELECT AccountCode FROM advance_account) AND e.AuxiliaryKey=@auxiliary
                    AND make_date(p.Year,p.Month,1)<=CAST(@date AS date)
                ORDER BY p.Year DESC,p.Month DESC LIMIT 1
            )
            SELECT greatest(0,COALESCE((SELECT Balance FROM opening),0)+COALESCE(sum(e.Credit-e.Debit),0))
            FROM dbo.Voucher v JOIN dbo.VoucherEntry e ON e.VoucherId=v.Id
            JOIN dbo.Account a ON a.Id=e.AccountId WHERE a.AccountCode=(SELECT AccountCode FROM advance_account)
                AND e.AuxiliaryKey=@auxiliary AND v.Status IN (1,2)
                AND v.VoucherDate BETWEEN COALESCE((SELECT StartDate FROM opening),'-infinity'::date) AND CAST(@date AS date)
            """, new { periodId, auxiliary, date = FormattableString.Invariant($"{occurred:yyyy-MM-dd}") }, tx, ct));

    internal static async Task StockAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, string source,
        Guid key, DateTime occurred, CancellationToken ct)
    {
        var transfer = source == "StockTransfer";
        var moves = await MovesAsync(db, tx, key, transfer ? ["TransferOut", "TransferIn"] : ["Stocktake"], ct);
        var legs = new List<Leg>();
        foreach (var move in moves)
        {
            legs.Add(new(source + (move.Amount > 0 ? ":D" : ":C"), move.Amount,
                ProductId: move.ProductId, WarehouseId: move.WarehouseId));
            var counter = transfer ? "StockTransferTransit:D" : "StocktakeDifference:D";
            legs.Add(new(counter, -move.Amount, ProductId: move.ProductId, WarehouseId: move.WarehouseId));
        }
        await ShopVouchers.PostBusinessEventAsync(db, tx, actor, source, key, DateOnly.FromDateTime(occurred), legs.ToArray(), null, ct);
    }

    private static Task<IEnumerable<Move>> MovesAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid key,
        string[] sources, CancellationToken ct) => db.QueryAsync<Move>(ShopVouchers.Cmd("""
            SELECT ProductId,WarehouseId,Amount FROM dbo.InventoryLedger WHERE SourceId=@key AND SourceType=ANY(@sources) ORDER BY Id
            """, new { key, sources }, tx, ct));

    private static ShopOperationException UnsupportedSource() =>
        new("该资金来源或账户类型没有会计过账规则。", 409, "unsupported_fund_posting");

    private sealed record Mapping(string BusinessEvent, string DebitAccountCode, string CreditAccountCode, string? TaxAccountCode, bool IsActive);
    private sealed record Move(long ProductId, long WarehouseId, decimal Amount);
    private sealed record Sale(DateTime Occurred, long? CustomerId, string CurrencyCode, string? OriginPeriods);
    private sealed record Revenue(long? ProductId, decimal Amount, decimal Tax, long EventItemId);
    private sealed record SettlementOrder(long Id, long? CustomerId);
}
