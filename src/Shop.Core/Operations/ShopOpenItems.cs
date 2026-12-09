using System.Globalization;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopOpenItems
{
    // Historical reports use effective business and allocation dates, not the mutable current AR projection.
    private const string Snapshot = """
        WITH cutoff AS (SELECT CAST(@asOf AS date) AS ReportDay, (CAST(@asOf AS date)+1)::timestamp AT TIME ZONE 'UTC' AS CutoffUtc),
        amounts AS (
            SELECT 'payable' Kind,p.PayableKey ItemKey,p.SourceType,p.SourceId,p.SupplierId PartyId,NULL::bigint OrderId,
                p.DueDate,p.Amount,0::numeric RefundedAmount,
                p.OpeningSettledAmount+COALESCE(ap.Amount,0) SettledAmount,COALESCE(ap.Credited,false) Credited
            FROM dbo.AccountsPayable p CROSS JOIN cutoff c
            LEFT JOIN dbo.GoodsReceipt g ON p.SourceType='GoodsReceipt' AND g.GoodsReceiptKey=p.SourceId
            LEFT JOIN dbo.PurchaseReturn r ON p.SourceType='PurchaseReturn' AND r.PurchaseReturnKey=p.SourceId
            LEFT JOIN LATERAL (SELECT sum(x.Amount) Amount,bool_or(x.CreditPayableKey IS NOT NULL) Credited FROM dbo.PaymentAllocation x
                WHERE (x.PayableKey=p.PayableKey OR x.CreditPayableKey=p.PayableKey) AND x.AllocatedOnUtc<c.CutoffUtc) ap ON true
            WHERE @kind='payable' AND COALESCE(g.ReceivedOnUtc,r.ReturnedOnUtc,p.CreatedOnUtc)<c.CutoffUtc
            UNION ALL
            SELECT 'receivable',a.ReceivableKey,a.SourceType,a.SourceId,o.CustomerId,a.ShopOrderId,a.DueDate,
                COALESCE(shipped.Amount,a.Amount),COALESCE(r.Amount,0),COALESCE(ar.Amount,0),false
            FROM dbo.AccountsReceivable a JOIN dbo.ShopOrder o ON o.Id=a.ShopOrderId CROSS JOIN cutoff c
            LEFT JOIN LATERAL (
                SELECT round(o.PayableAmount*sum(i.LineTotal*COALESCE(d.Quantity,0)/i.Quantity)
                    / NULLIF(sum(i.LineTotal),0),4) Amount
                FROM dbo.ShopOrderItem i LEFT JOIN LATERAL (
                    SELECT sum(di.Quantity) Quantity FROM dbo.SalesDeliveryItem di
                    JOIN dbo.SalesDelivery h ON h.Id=di.SalesDeliveryId
                    WHERE di.ShopOrderItemId=i.Id AND h.ShopOrderId=o.Id AND h.Status=1 AND h.DeliveredOnUtc<c.CutoffUtc
                ) d ON true WHERE i.ShopOrderId=o.Id
            ) shipped ON true
            LEFT JOIN LATERAL (SELECT sum(x.ReceivableAmount) Amount FROM dbo.ShopRefund x
                WHERE x.ShopOrderId=o.Id AND x.OccurredOnUtc<c.CutoffUtc) r ON true
            LEFT JOIN LATERAL (SELECT sum(x.Amount-COALESCE(reversed.Amount,0)) Amount FROM dbo.PaymentAllocation x
                LEFT JOIN LATERAL (SELECT sum(y.Amount) Amount FROM dbo.PaymentAllocationReversal y
                    WHERE y.AllocationId=x.Id AND y.ReversedOnUtc<c.CutoffUtc) reversed ON true
                WHERE x.ReceivableKey=a.ReceivableKey AND x.AllocatedOnUtc<c.CutoffUtc) ar ON true
            WHERE @kind='receivable' AND a.DueDate<=c.ReportDay
        ), balances AS (
            SELECT *,CASE WHEN Kind='payable' AND Amount<0 THEN Amount+SettledAmount
                WHEN Kind='receivable' THEN Amount-RefundedAmount-SettledAmount
                ELSE Amount-SettledAmount END Balance
            FROM amounts WHERE Amount<>0 AND (@partyId IS NULL OR PartyId=@partyId)
        ), items AS (
            SELECT *,CASE WHEN Balance<=0 AND RefundedAmount>0 OR Balance=0 AND (Amount<0 OR Credited) THEN 3
                WHEN Balance=0 THEN 2 WHEN SettledAmount>0 OR RefundedAmount>0 THEN 1 ELSE 0 END Status
            FROM balances
        )
        """;

    internal static async Task<ShopOpenItemPage> ListAsync(NpgsqlConnection db, string kind, DateOnly asOf, long? partyId,
        bool includeClosed, int pageIndex, int pageSize, CancellationToken ct)
    {
        CheckQuery(kind, partyId);
        if (pageIndex < 0 || pageSize is < 1 or > 100)
            throw ShopProcurement.Invalid("分页参数无效。");
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var args = new { kind, asOf = Iso(asOf), partyId, includeClosed, pageSize, skip = (long)pageIndex * pageSize };
        const string filter = " FROM items WHERE @includeClosed OR Balance<>0";
        var total = await db.ExecuteScalarAsync<long>(Cmd(Snapshot + " SELECT count(*)" + filter, args, tx, ct));
        var rows = await db.QueryAsync<ShopOpenItem>(Cmd(Snapshot + """
            SELECT Kind,ItemKey,SourceType,SourceId,PartyId,OrderId,to_char(DueDate,'YYYY-MM-DD') DueDate,
                Amount,RefundedAmount,SettledAmount,Balance,Status
            """ + filter + " ORDER BY DueDate,ItemKey LIMIT @pageSize OFFSET @skip", args, tx, ct));
        await tx.CommitAsync(ct);
        return new(pageIndex, pageSize, total, rows.ToArray());
    }

    internal static Task<ShopOpenItemAging> AgingAsync(NpgsqlConnection db, string kind, DateOnly asOf, long? partyId, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        CheckQuery(kind, partyId);
        return db.QuerySingleAsync<ShopOpenItemAging>(Cmd(Snapshot + """
            SELECT @asOf AS AsOf,
                COALESCE(sum(Balance) FILTER(WHERE Balance>0 AND c.ReportDay<DueDate),0) AS "Current",
                COALESCE(sum(Balance) FILTER(WHERE Balance>0 AND c.ReportDay-DueDate BETWEEN 0 AND 30),0) Days0To30,
                COALESCE(sum(Balance) FILTER(WHERE Balance>0 AND c.ReportDay-DueDate BETWEEN 31 AND 60),0) Days31To60,
                COALESCE(sum(Balance) FILTER(WHERE Balance>0 AND c.ReportDay-DueDate BETWEEN 61 AND 90),0) Days61To90,
                COALESCE(sum(Balance) FILTER(WHERE Balance>0 AND c.ReportDay-DueDate>90),0) Over90,
                COALESCE(sum(Balance) FILTER(WHERE Balance<0),0) Credits,COALESCE(sum(Balance),0) Total
            FROM items CROSS JOIN cutoff c
            """, new { kind, asOf = Iso(asOf), partyId }, tx, ct));
    }

    private const string AllocationSelect = """
        SELECT a.AllocationKey,a.FundTransactionId,a.SettlementKey,a.CreditPayableKey,a.PayableKey,a.ReceivableKey,
            a.Amount,a.AllocatedOnUtc,a.AllocatedBy,v.VoucherKey,NULL::uuid RefundKey,NULL::uuid ReversesAllocationKey
        FROM dbo.PaymentAllocation a LEFT JOIN dbo.FundTransaction f ON f.Id=a.FundTransactionId
        LEFT JOIN dbo.AccountsPayable credit ON credit.PayableKey=a.CreditPayableKey
        LEFT JOIN dbo.Voucher v ON NOT v.IsReversal AND v.Status IN (1,2) AND
            (v.SourceType=f.SourceType AND v.SourceId=f.TransactionKey
            OR v.SourceType='Settlement' AND v.SourceId=a.SettlementKey
            OR v.SourceType=credit.SourceType AND v.SourceId=credit.SourceId OR v.Id=a.AdvanceVoucherId) AND (a.AdvanceVoucherId IS NULL OR v.Id=a.AdvanceVoucherId)
        """;

    internal static Task<IEnumerable<ShopOpenItemAllocation>> AllocationsAsync(NpgsqlConnection db, Guid itemKey, CancellationToken ct) =>
        db.QueryAsync<ShopOpenItemAllocation>(Cmd(AllocationSelect + """
            WHERE a.PayableKey=@itemKey OR a.ReceivableKey=@itemKey OR a.CreditPayableKey=@itemKey
            UNION ALL
            SELECT r.ReversalKey,f.Id,NULL::uuid,NULL::uuid,NULL::uuid,a.ReceivableKey,-r.Amount,r.ReversedOnUtc,
                r.ReversedBy,v.VoucherKey,r.RefundKey,a.AllocationKey
            FROM dbo.PaymentAllocationReversal r JOIN dbo.PaymentAllocation a ON a.Id=r.AllocationId
            JOIN dbo.ShopRefund refund ON refund.RefundKey=r.RefundKey
            JOIN dbo.FundTransaction f ON f.Id=refund.FundTransactionId
            LEFT JOIN dbo.Voucher v ON v.SourceType='Refund' AND v.SourceId=r.RefundKey AND NOT v.IsReversal AND v.Status IN (1,2)
            WHERE a.ReceivableKey=@itemKey ORDER BY AllocatedOnUtc,AllocationKey
            """, new { itemKey }, null, ct));

    internal static async Task<ShopOpenItemAllocationResult> AllocateAsync(NpgsqlConnection db, Guid actor, string kind,
        string key, ShopOpenItemAllocationRequest input, CancellationToken ct)
    {
        CheckQuery(kind, null);
        var payable = kind == "payable";
        if ((input.FundTransactionId.HasValue == input.CreditPayableKey.HasValue) || input.FundTransactionId is <= 0
            || input.CreditPayableKey == Guid.Empty || (!payable && input.CreditPayableKey.HasValue)
            || input.Lines is not { Length: > 0 and <= 100 } || input.Lines.Any(line => line is null
                || line.ItemKey == Guid.Empty || line.Amount <= 0 || line.Amount >= 100_000_000_000_000m
                || decimal.Round(line.Amount,4) != line.Amount)
            || input.Lines.Select(line => line.ItemKey).Distinct().Count() != input.Lines.Length)
            throw ShopProcurement.Invalid("核销来源或明细无效。");

        var lines = input.Lines.OrderBy(line => line.ItemKey).ToArray();
        await using var tx = await ShopProcurement.BeginAsync(db, ct);
        var request = ShopProcurement.Request<ShopOpenItemAllocationResult>.Create("OpenItemAllocation", key,
            new { kind, input.FundTransactionId, input.CreditPayableKey,
                Lines = lines.Select(line => new { line.ItemKey, Amount = line.Amount.ToString("G29", CultureInfo.InvariantCulture) }) });
        if (await request.ClaimAsync(db, tx, ct) is { } replay)
            return replay;

        var now = await db.ExecuteScalarAsync<DateTime>(Cmd("SELECT CURRENT_TIMESTAMP", null, tx, ct));
        decimal? fundingRemaining = null;
        if (input.FundTransactionId is { } fundId)
            fundingRemaining = await FundRemainingAsync(db, tx, fundId, payable, now, ct);
        var itemKeys = lines.Select(line => line.ItemKey).ToArray();
        var lockedKeys = input.CreditPayableKey is { } creditKey ? itemKeys.Append(creditKey).ToArray() : itemKeys;
        var rows = (await LockItemsAsync(db, tx, payable, lockedKeys, ct)).ToDictionary(row => row.ItemKey);
        if (rows.Count != lockedKeys.Length)
            throw new ShopOperationException("未清项不存在或来源与目标重复。", 404, "open_item_not_found");
        var first = rows[itemKeys[0]];
        if (rows.Values.Any(row => row.PartyId != first.PartyId || (first.PartyId is null && row.OrderId != first.OrderId)))
            throw Conflict("一笔核销只能用于同一供应商或客户。", "allocation_party_mismatch");
        if (input.FundTransactionId is { } funding && await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(
                SELECT 1 FROM dbo.PaymentAllocation x
                LEFT JOIN dbo.AccountsPayable p ON p.PayableKey=x.PayableKey
                LEFT JOIN dbo.AccountsReceivable a ON a.ReceivableKey=x.ReceivableKey
                LEFT JOIN dbo.ShopOrder o ON o.Id=a.ShopOrderId
                WHERE x.FundTransactionId=@funding AND (
                    COALESCE(p.SupplierId,o.CustomerId) IS DISTINCT FROM @partyId
                    OR (@partyId IS NULL AND a.ShopOrderId IS DISTINCT FROM @orderId)))
            """, new { funding, partyId = first.PartyId, orderId = first.OrderId }, tx, ct)))
            throw Conflict("此资金流水已关联其他往来方。", "allocation_party_mismatch");
        var sum = lines.Sum(line => line.Amount);
        if (input.CreditPayableKey is { } credit)
        {
            var row = rows[credit];
            if (row.Amount >= 0 || sum > -row.Amount-row.SettledAmount)
                throw Over();
        }
        if (fundingRemaining is { } remaining && sum>remaining)
            throw Over();
        foreach (var line in lines)
        {
            var row = rows[line.ItemKey];
            if (row.Amount<=0 || line.Amount>row.Amount-row.RefundedAmount-row.SettledAmount)
                throw Over();
        }

        // Other accounting flows take business/funding rows before the period lock.
        await ShopAccounting.LockOpenPeriodAsync(db, tx, actor, now.Year, now.Month, ct);
        if (input.FundTransactionId is { } funded && await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.FundTransaction f JOIN dbo.Voucher v
                ON v.SourceType=f.SourceType AND v.SourceId=f.TransactionKey AND NOT v.IsReversal
                WHERE f.Id=@funded AND v.Status=2)
            """, new { funded }, tx, ct)))
            throw Conflict("资金流水对应凭证已红冲。", "invalid_allocation_source");
        var result = new List<ShopOpenItemAllocation>();
        foreach (var line in lines)
        {
            var row = rows[line.ItemKey];
            await IncrementAsync(db, tx, payable, row.ItemKey, line.Amount, input.CreditPayableKey.HasValue, ct);
            if (input.CreditPayableKey is { } appliedCredit)
                await IncrementAsync(db, tx, true, appliedCredit, line.Amount, true, ct);
            var allocation = await InsertAsync(db, tx, payable ? row.ItemKey : null, payable ? null : row.ItemKey,
                input.FundTransactionId, null, input.CreditPayableKey, line.Amount, now, actor, ct);
            await ShopAuditWriter.WriteAsync(db, tx, "PaymentAllocation", allocation.AllocationKey, "Apply", actor,
                new { row.ItemKey, row.SettledAmount }, new { Allocation = allocation, SettledAmount = row.SettledAmount+line.Amount }, ct);
            result.Add(allocation);
        }
        var response = new ShopOpenItemAllocationResult(result.ToArray());
        await request.SaveAsync(db, tx, response, ct);
        await tx.CommitAsync(ct);
        return response;
    }

    internal static async Task ApplySettlementsAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, long orderId,
        CancellationToken ct)
    {
        // The order lock serializes settlement arrivals with shipment and refund updates.
        var item = await db.QuerySingleOrDefaultAsync<SettlementItem>(Cmd("""
            SELECT ReceivableKey,Amount-RefundedAmount-SettledAmount Remaining,COALESCE((SELECT max(d.DeliveredOnUtc) FROM dbo.SalesDelivery d WHERE d.ShopOrderId=@orderId AND d.Status=1),
                DueDate::timestamp AT TIME ZONE 'UTC') RecognizedOn
            FROM dbo.AccountsReceivable WHERE ShopOrderId=@orderId FOR UPDATE
            """, new { orderId }, tx, ct));
        if (item is null || item.Remaining<=0)
            return;
        var settlements = await db.QueryAsync<Settlement>(Cmd("""
            SELECT m.SettlementKey,m.SettledOnUtc,GREATEST(0,m.GrossAmount-m.RefundAmount)-COALESCE(a.Amount,0) Available
            FROM dbo.ShopOrder o JOIN dbo.SettlementMirror m ON m.PlatformShopOrderKey=o.PlatformShopOrderKey
                AND m.PlatformOrderGroupKey=o.PlatformOrderGroupKey
            LEFT JOIN LATERAL (SELECT sum(x.Amount) Amount FROM dbo.PaymentAllocation x WHERE x.SettlementKey=m.SettlementKey) a ON true
            WHERE o.Id=@orderId AND m.SettlementStatus=1 AND m.SettledOnUtc IS NOT NULL AND m.ConfirmedAmount IS NOT NULL
            ORDER BY m.SettledOnUtc,m.SettlementKey
            """, new { orderId }, tx, ct));
        var remaining = item.Remaining;
        foreach (var source in settlements)
        {
            var applied = Math.Min(remaining, source.Available);
            if (applied<=0)
                continue;
            var effective = source.SettledOnUtc > item.RecognizedOn ? source.SettledOnUtc : item.RecognizedOn;
            var allocation = await InsertAsync(db, tx, null, item.ReceivableKey, null, source.SettlementKey, null, applied, effective, actor, ct);
            await IncrementAsync(db, tx, false, item.ReceivableKey, applied, false, ct);
            await ShopAuditWriter.WriteAsync(db, tx, "PaymentAllocation", allocation.AllocationKey, "Settle", actor,
                new { Remaining = remaining }, new { Allocation = allocation, Remaining = remaining-applied }, ct);
            remaining -= applied;
        }
    }

    internal static async Task ReverseRefundAllocationsAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid actor, Guid refundKey, long orderId, decimal receivableRefund, DateTime occurred, CancellationToken ct)
    {
        if (receivableRefund <= 0)
            return;
        var item = await db.QuerySingleOrDefaultAsync<RefundItem>(Cmd("""
            SELECT ReceivableKey,SettledAmount FROM dbo.AccountsReceivable WHERE ShopOrderId=@orderId FOR UPDATE
            """, new { orderId }, tx, ct));
        if (item is null || item.SettledAmount == 0)
            return;
        var amount = Math.Min(receivableRefund, item.SettledAmount);
        var remaining = amount;
        var sources = await db.QueryAsync<ReversibleAllocation>(Cmd("""
            SELECT a.Id,a.AllocationKey,a.AllocatedOnUtc,a.Amount-COALESCE(r.Amount,0) Available
            FROM dbo.PaymentAllocation a LEFT JOIN LATERAL (
                SELECT sum(x.Amount) Amount FROM dbo.PaymentAllocationReversal x WHERE x.AllocationId=a.Id
            ) r ON true
            WHERE a.ReceivableKey=@ReceivableKey AND a.Amount>COALESCE(r.Amount,0)
            ORDER BY a.AllocatedOnUtc DESC,a.Id DESC
            """, item, tx, ct));
        foreach (var source in sources)
        {
            var reversed = Math.Min(remaining, source.Available);
            var effective = occurred > source.AllocatedOnUtc ? occurred : source.AllocatedOnUtc;
            var reversalKey = await db.ExecuteScalarAsync<Guid>(Cmd("""
                INSERT INTO dbo.PaymentAllocationReversal(AllocationId,RefundKey,Amount,ReversedOnUtc,ReversedBy)
                VALUES(@Id,@refundKey,@reversed,@effective,@actor) RETURNING ReversalKey
                """, new { source.Id, refundKey, reversed, effective, actor }, tx, ct));
            await ShopAuditWriter.WriteAsync(db, tx, "PaymentAllocation", reversalKey, "RefundReverse", actor,
                new { source.AllocationKey, source.Available },
                new { refundKey, item.ReceivableKey, Amount = reversed, EffectiveOnUtc = effective }, ct);
            remaining -= reversed;
            if (remaining == 0)
                break;
        }
        if (remaining != 0)
            throw Conflict("应收核销明细与累计核销额不一致。", "allocation_balance_mismatch");
        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.AccountsReceivable SET SettledAmount=SettledAmount-@amount WHERE ReceivableKey=@ReceivableKey
            """, new { amount, item.ReceivableKey }, tx, ct));
    }

    internal static async Task<decimal> AdvanceCapacityAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId,
        CancellationToken ct) => await db.ExecuteScalarAsync<decimal>(Cmd("""
            SELECT COALESCE((SELECT Amount-RefundedAmount-SettledAmount FROM dbo.AccountsReceivable
                WHERE ShopOrderId=@orderId FOR UPDATE),0)
            """, new { orderId }, tx, ct));

    internal static async Task ApplyAdvanceAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, long orderId,
        long voucherId, decimal amount, DateTime occurred, CancellationToken ct)
    {
        if (amount<=0)
            return;
        var item = await db.QuerySingleOrDefaultAsync<SettlementItem>(Cmd("""
            SELECT ReceivableKey,Amount-RefundedAmount-SettledAmount Remaining,DueDate::timestamp AT TIME ZONE 'UTC' RecognizedOn
            FROM dbo.AccountsReceivable WHERE ShopOrderId=@orderId FOR UPDATE
            """, new { orderId }, tx, ct));
        var remaining = Math.Min(amount, item?.Remaining ?? 0);
        if (item is null || remaining<=0 || await db.ExecuteScalarAsync<bool>(Cmd(
            "SELECT EXISTS(SELECT 1 FROM dbo.PaymentAllocation WHERE AdvanceVoucherId=@voucherId)", new { voucherId }, tx, ct)))
            return;

        // The order lock also serializes tagged receipts and their reversal.
        var funds = await db.QueryAsync<AdvanceFund>(Cmd("""
            SELECT f.Id,f.Amount-COALESCE(a.Used,0) Available
            FROM dbo.FundTransaction f JOIN dbo.ShopOrder o ON o.ShopOrderKey=f.SourceId
            LEFT JOIN LATERAL (SELECT sum(x.Amount) Used FROM dbo.PaymentAllocation x WHERE x.FundTransactionId=f.Id) a ON true
            JOIN dbo.Voucher v ON v.SourceType=f.SourceType AND v.SourceId=f.TransactionKey AND v.Status=1 AND NOT v.IsReversal
            WHERE o.Id=@orderId AND f.SourceType IN ('ManualReceipt','RepairReceipt','CleaningReceipt','FilterInstallationReceipt')
                AND f.OccurredOnUtc<=@occurred
                AND NOT EXISTS (SELECT 1 FROM dbo.FundTransaction r WHERE r.ReversesTransactionId=f.Id)
            ORDER BY f.OccurredOnUtc,f.Id
            """, new { orderId, occurred }, tx, ct));
        foreach (var fund in funds)
        {
            var applied = Math.Min(remaining, fund.Available);
            if (applied<=0)
                continue;
            await ApplyAsync(fund.Id, applied);
            remaining -= applied;
        }
        // A carried opening advance can be consumed without a new receipt.
        if (remaining>0)
            await ApplyAsync(null, remaining);

        async Task ApplyAsync(long? fundId, decimal applied)
        {
            var allocation = await InsertAsync(db, tx, null, item.ReceivableKey, fundId, null, null, applied, occurred, actor, ct, voucherId);
            await IncrementAsync(db, tx, false, item.ReceivableKey, applied, false, ct);
            await ShopAuditWriter.WriteAsync(db, tx, "PaymentAllocation", allocation.AllocationKey, "Advance", actor,
                null, allocation, ct);
        }
    }

    private static async Task<decimal> FundRemainingAsync(NpgsqlConnection db, NpgsqlTransaction tx, long fundId,
        bool payable, DateTime now, CancellationToken ct)
    {
        var source = await db.QuerySingleOrDefaultAsync<Funding>(Cmd("""
            SELECT Amount,Direction::int Direction,SourceType,SourceId,OccurredOnUtc FROM dbo.FundTransaction WHERE Id=@fundId FOR UPDATE
            """, new { fundId }, tx, ct))
            ?? throw new ShopOperationException("资金流水不存在。", 404, "fund_not_found");
        if (source.Direction != (payable ? 2 : 1) || source.OccurredOnUtc>now ||
            (payable ? source.SourceType is not ("ManualPayment" or "PurchasePayment") : source.SourceType!="ManualReceipt")
            || await db.ExecuteScalarAsync<bool>(Cmd("""
                SELECT EXISTS(SELECT 1 FROM dbo.FundTransaction WHERE ReversesTransactionId=@fundId)
                    OR EXISTS(SELECT 1 FROM dbo.ShopOrder WHERE @isReceipt AND ShopOrderKey=@SourceId)
                """, new { fundId, isReceipt = !payable, source.SourceId }, tx, ct)))
            throw Conflict("该流水不能用于此核销，已指定订单的预收款由发货结转。", "invalid_allocation_source");
        return source.Amount - await db.ExecuteScalarAsync<decimal>(Cmd("""
            SELECT COALESCE(sum(Amount),0) FROM dbo.PaymentAllocation WHERE FundTransactionId=@fundId
            """, new { fundId }, tx, ct));
    }

    private static Task<IEnumerable<LockedItem>> LockItemsAsync(NpgsqlConnection db, NpgsqlTransaction tx, bool payable,
        Guid[] keys, CancellationToken ct) => db.QueryAsync<LockedItem>(Cmd(payable ? """
            SELECT PayableKey ItemKey,SupplierId PartyId,NULL::bigint OrderId,Amount,0::numeric RefundedAmount,SettledAmount
            FROM dbo.AccountsPayable WHERE PayableKey=ANY(@keys) ORDER BY PayableKey FOR UPDATE
            """ : """
            SELECT a.ReceivableKey ItemKey,o.CustomerId PartyId,a.ShopOrderId OrderId,a.Amount,a.RefundedAmount,a.SettledAmount
            FROM dbo.AccountsReceivable a JOIN dbo.ShopOrder o ON o.Id=a.ShopOrderId
            WHERE a.ReceivableKey=ANY(@keys) ORDER BY a.ReceivableKey FOR UPDATE OF a
            """, new { keys }, tx, ct));

    private static Task IncrementAsync(NpgsqlConnection db, NpgsqlTransaction tx, bool payable, Guid key,
        decimal amount, bool credit, CancellationToken ct) => db.ExecuteAsync(Cmd(payable ? """
            UPDATE dbo.AccountsPayable SET SettledAmount=SettledAmount+@amount,
                Status=CASE WHEN SettledAmount+@amount=abs(Amount) THEN CASE WHEN @credit OR EXISTS(SELECT 1 FROM dbo.PaymentAllocation x
                    WHERE x.PayableKey=@key AND x.CreditPayableKey IS NOT NULL) THEN 3 ELSE 2 END ELSE 1 END
            WHERE PayableKey=@key
            """ : """
            UPDATE dbo.AccountsReceivable SET SettledAmount=SettledAmount+@amount,
                Status=CASE WHEN RefundedAmount+SettledAmount+@amount>=Amount THEN 2 ELSE 1 END WHERE ReceivableKey=@key
            """, new { key, amount, credit }, tx, ct));

    private static async Task<ShopOpenItemAllocation> InsertAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid? payable, Guid? receivable, long? fund, Guid? settlement, Guid? credit, decimal amount, DateTime occurred, Guid actor,
        CancellationToken ct, long? advanceVoucherId = null)
    {
        var id = await db.ExecuteScalarAsync<long>(Cmd("""
            INSERT INTO dbo.PaymentAllocation(PayableKey,ReceivableKey,FundTransactionId,SettlementKey,CreditPayableKey,AdvanceVoucherId,Amount,AllocatedOnUtc,AllocatedBy)
            VALUES(@payable,@receivable,@fund,@settlement,@credit,@advanceVoucherId,@amount,@occurred,@actor) RETURNING Id
            """, new { payable, receivable, fund, settlement, credit, advanceVoucherId, amount, occurred, actor }, tx, ct));
        return await db.QuerySingleAsync<ShopOpenItemAllocation>(Cmd(AllocationSelect + " WHERE a.Id=@id", new { id }, tx, ct));
    }

    private static void CheckQuery(string kind, long? partyId)
    {
        if (kind is not ("payable" or "receivable") || partyId is <= 0)
            throw ShopProcurement.Invalid("未清项类别或往来方无效。");
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static ShopOperationException Conflict(string message, string type) => new(message, 409, type);
    private static ShopOperationException Over() => Conflict("核销金额超过流水或未清项的可用余额。", "over_allocation");
    private static CommandDefinition Cmd(string sql, object? args, NpgsqlTransaction? tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);
    private sealed record LockedItem(Guid ItemKey, long? PartyId, long? OrderId, decimal Amount, decimal RefundedAmount, decimal SettledAmount);
    private sealed record Funding(decimal Amount, int Direction, string SourceType, Guid SourceId, DateTime OccurredOnUtc);
    private sealed record RefundItem(Guid ReceivableKey, decimal SettledAmount);
    private sealed record ReversibleAllocation(long Id, Guid AllocationKey, DateTime AllocatedOnUtc, decimal Available);
    private sealed record AdvanceFund(long Id, decimal Available);
    private sealed record SettlementItem(Guid ReceivableKey, decimal Remaining, DateTime RecognizedOn);
    private sealed record Settlement(Guid SettlementKey, DateTime SettledOnUtc, decimal Available);
}
