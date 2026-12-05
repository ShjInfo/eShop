using System.Globalization;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopSettlement
{
    private static readonly Guid SystemActor = new("fcbe7fe5-e81b-4318-88a4-aa10c84353d5");
    private const string Columns = """
        m.SettlementKey,o.Id OrderId,m.PlatformOrderGroupKey,m.PlatformShopOrderKey,m.GrossAmount,m.PlatformFee,m.RefundAmount,
        m.NetAmount ExpectedAmount,COALESCE(f.Amount,0) ActualAmount,m.NetAmount-COALESCE(f.Amount,0) DifferenceAmount,
        m.SettlementStatus::int SettlementStatus,to_char(m.PeriodStart,'YYYY-MM-DD') PeriodStart,
        to_char(m.PeriodEnd,'YYYY-MM-DD') PeriodEnd,m.SettledOnUtc,f.Id FundTransactionId,
        d.Status::int DifferenceStatus,d.DifferenceType,d.Note,d.ResolvedBy,d.ResolvedOnUtc
        """;
    private const string From = """
         FROM dbo.SettlementMirror m
         JOIN dbo.ShopOrder o ON o.PlatformShopOrderKey=m.PlatformShopOrderKey AND o.PlatformOrderGroupKey=m.PlatformOrderGroupKey
         LEFT JOIN dbo.FundTransaction f ON f.SourceType='Settlement' AND f.SourceId=m.SettlementKey AND f.Direction=1
         LEFT JOIN dbo.SettlementDifference d ON d.SettlementKey=m.SettlementKey
        """;
    private const string CollectionColumns = """
        CollectionKey,Amount,CurrencyCode,ReconciliationStatus::int ReconciliationStatus,
        CollectedOnUtc,ReconciledOnUtc,PlatformPaymentKey
        """;

    internal static async Task<ShopSettlementSummary> ApplyAsync(NpgsqlConnection db, ShopSettlementPush push, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        if (!await db.ExecuteScalarAsync<bool>(Cmd(
            "SELECT EXISTS(SELECT 1 FROM dbo.ShopInstance WHERE Id=1 AND ShopInstanceKey=@ShopKey)", push, tx, ct)))
            throw Conflict("结算目标店铺不匹配。", "settlement_shop_mismatch");
        var orderId = await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
            SELECT Id FROM dbo.ShopOrder WHERE PlatformShopOrderKey=@PlatformShopOrderKey
                AND PlatformOrderGroupKey=@PlatformOrderGroupKey AND CurrencyCode=@CurrencyCode FOR UPDATE
            """, push, tx, ct)) ?? throw Conflict("结算订单、订单组或币种不匹配。", "settlement_order_mismatch");
        if(push.SettledOnUtc is not null)
        {
            var mockReceipt=await db.ExecuteScalarAsync<string?>(Cmd("""
                SELECT f.SourceType FROM dbo.FundTransaction f JOIN dbo.ShopOrder o ON o.ShopOrderKey=f.SourceId
                WHERE o.Id=@orderId AND f.SourceType IN ('RepairReceipt','CleaningReceipt','FilterInstallationReceipt') LIMIT 1
                """,new{orderId},tx,ct));
            if(mockReceipt=="RepairReceipt")
                throw Conflict("维修模拟付款已直接入平台钱包，不能再登记结算到账。","repair_mock_receipt_already_funded");
            if(mockReceipt=="CleaningReceipt")
                throw Conflict("保洁模拟付款已直接入平台钱包，不能再登记结算到账。","cleaning_mock_receipt_already_funded");
            if(mockReceipt=="FilterInstallationReceipt")
                throw Conflict("滤网安装模拟付款已直接入平台钱包，不能再登记结算到账。","filter_installation_mock_receipt_already_funded");
        }

        var key = push.SettlementKey;
        await db.ExecuteAsync(Cmd("SELECT pg_advisory_xact_lock(hashtextextended(@lockKey,0))",
            new { lockKey = "settlement:" + key.ToString("D") }, tx, ct));
        var snapshot = await db.QuerySingleOrDefaultAsync<Mirror>(Cmd("""
            SELECT PlatformOrderGroupKey,PlatformShopOrderKey,GrossAmount,PlatformFee,RefundAmount,NetAmount,CurrencyCode,
                to_char(PeriodStart,'YYYY-MM-DD') PeriodStart,to_char(PeriodEnd,'YYYY-MM-DD') PeriodEnd,
                PlatformCreatedOnUtc,SettledOnUtc,ConfirmedAmount
            FROM dbo.SettlementMirror WHERE SettlementKey=@key FOR UPDATE
            """, new { key }, tx, ct));
        var created = Timestamp(push.PlatformCreatedOnUtc);
        var settled = push.SettledOnUtc is { } time ? Timestamp(time) : (DateTime?)null;
        var start = push.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var end = push.PeriodEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (snapshot is not null &&
            ((snapshot.PlatformOrderGroupKey,snapshot.PlatformShopOrderKey,snapshot.GrossAmount,snapshot.PlatformFee,
                snapshot.RefundAmount,snapshot.NetAmount,snapshot.CurrencyCode,snapshot.PlatformCreatedOnUtc) !=
             (push.PlatformOrderGroupKey,push.PlatformShopOrderKey,push.GrossAmount,push.PlatformFee,
                push.RefundAmount,push.NetAmount,push.CurrencyCode,created)
             || (snapshot.PeriodStart is not null && (snapshot.PeriodStart != start || snapshot.PeriodEnd != end))
             || (settled is not null && snapshot.SettledOnUtc is not null && settled != snapshot.SettledOnUtc)
             || (push.PaidAmount is not null && snapshot.ConfirmedAmount is not null && push.PaidAmount != snapshot.ConfirmedAmount)))
            throw Conflict("结算键已用于不同的结算明细或到账确认。", "settlement_conflict");

        if (snapshot is null || snapshot.PeriodStart is null || (snapshot.ConfirmedAmount is null && settled is not null))
        {
            var priorPosting = await db.QuerySingleOrDefaultAsync<ExistingPosting>(Cmd("""
                SELECT Amount,Direction::int Direction FROM dbo.FundTransaction
                WHERE SourceType='Settlement' AND SourceId=@key
                """, new { key }, tx, ct));
            if (settled is not null && priorPosting is not null &&
                (priorPosting.Direction != 1 || priorPosting.Amount != push.PaidAmount))
                throw Conflict("到账确认与已有结算流水不匹配。", "settlement_conflict");

            var args = new
            {
                key, push.PlatformOrderGroupKey, push.PlatformShopOrderKey, push.GrossAmount, push.PlatformFee,
                push.RefundAmount, push.NetAmount, push.CurrencyCode, start, end, created, settled, push.PaidAmount
            };
            await db.ExecuteAsync(Cmd("""
                INSERT INTO dbo.SettlementMirror AS current(SettlementKey,PlatformOrderGroupKey,PlatformShopOrderKey,
                    GrossAmount,PlatformFee,RefundAmount,NetAmount,CurrencyCode,PeriodStart,PeriodEnd,PlatformCreatedOnUtc,
                    SettledOnUtc,SettlementStatus,ConfirmedAmount)
                VALUES(@key,@PlatformOrderGroupKey,@PlatformShopOrderKey,@GrossAmount,@PlatformFee,@RefundAmount,
                    @NetAmount,@CurrencyCode,CAST(@start AS date),CAST(@end AS date),@created,@settled,
                    CASE WHEN CAST(@settled AS timestamptz) IS NULL THEN 0 ELSE 1 END,@PaidAmount)
                ON CONFLICT(SettlementKey) DO UPDATE SET PeriodStart=EXCLUDED.PeriodStart,PeriodEnd=EXCLUDED.PeriodEnd,
                    SettledOnUtc=COALESCE(EXCLUDED.SettledOnUtc,current.SettledOnUtc),
                    SettlementStatus=CASE WHEN EXCLUDED.SettledOnUtc IS NULL THEN current.SettlementStatus ELSE 1 END,
                    ConfirmedAmount=COALESCE(EXCLUDED.ConfirmedAmount,current.ConfirmedAmount),
                    SynchronizedOnUtc=CURRENT_TIMESTAMP
                """, args, tx, ct));

            if (settled is { } paidOn && push.PaidAmount is { } paid)
            {
                await db.ExecuteAsync(Cmd(
                    "SELECT ReceivableKey FROM dbo.AccountsReceivable WHERE ShopOrderId=@orderId FOR UPDATE", new { orderId }, tx, ct));
                if (paid > 0 && priorPosting is null)
                {
                    var account = await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
                        SELECT Id FROM dbo.FundAccount WHERE Kind=2 AND IsDefault AND IsActive ORDER BY Id LIMIT 1
                        """, null, tx, ct)) ?? throw Conflict("缺少启用的默认平台钱包。", "settlement_account_required");
                    await ShopFunds.PostSettlementAsync(db, tx, SystemActor, key, account, paid, paidOn, ct);
                }
                if (priorPosting is null)
                    await ShopPostingRules.SettlementAsync(db, tx, SystemActor, push, paidOn, paid, ct);
                await ShopOpenItems.ApplySettlementsAsync(db, tx, SystemActor, orderId, ct);
                var difference = push.NetAmount - paid;
                if (difference != 0)
                    await db.ExecuteAsync(Cmd("""
                        INSERT INTO dbo.SettlementDifference(SettlementKey,Amount) VALUES(@key,@difference)
                        """, new { key, difference }, tx, ct));
            }

            await ShopAuditWriter.WriteAsync(db, tx, "SettlementMirror", key, settled is null ? "Mirror" : "Settle",
                SystemActor, null, new { push.PlatformShopOrderKey, push.GrossAmount, push.PlatformFee, push.RefundAmount,
                    push.NetAmount, push.PaidAmount, SettledOnUtc = settled }, ct);
        }
        var result = await SummaryAsync(db, tx, key, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<ShopSettlementPage> ListAsync(NpgsqlConnection db, long? orderId, int? differenceStatus,
        int pageIndex, int pageSize, CancellationToken ct)
    {
        if (orderId is <= 0 || differenceStatus is < 0 or > 1 || pageIndex < 0 || pageSize is < 1 or > 100)
            throw Invalid("结算筛选或分页参数无效。");
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        const string where = " WHERE (@orderId IS NULL OR o.Id=@orderId) AND (@differenceStatus IS NULL OR d.Status=@differenceStatus)";
        var args = new { orderId, differenceStatus, pageSize, offset = (long)pageIndex * pageSize };
        var total = await db.ExecuteScalarAsync<long>(Cmd("SELECT count(*)" + From + where, args, tx, ct));
        var rows = await db.QueryAsync<ShopSettlementSummary>(Cmd("SELECT " + Columns + From + where
            + " ORDER BY m.PlatformCreatedOnUtc DESC,m.Id DESC LIMIT @pageSize OFFSET @offset", args, tx, ct));
        await tx.CommitAsync(ct);
        return new(pageIndex, pageSize, total, rows.ToArray());
    }

    internal static async Task<ShopSettlementDetail> DetailAsync(NpgsqlConnection db, Guid key, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var settlement = await SummaryAsync(db, tx, key, ct);
        var payment = await db.QuerySingleAsync<PaymentFacts>(Cmd("""
            SELECT COALESCE(
                (SELECT sum(Amount) FROM dbo.PaymentAllocationMirror WHERE PlatformOrderGroupKey=o.PlatformOrderGroupKey
                 AND PlatformShopOrderKey=o.PlatformShopOrderKey AND PaymentStatus=30 AND CurrencyCode=o.CurrencyCode),
                NULLIF(o.ConfirmedPaidAmount,0)) ConfirmedOrderPayment,
                COALESCE((SELECT sum(Amount) FROM dbo.ShopRefund WHERE ShopOrderId=o.Id),0) PostedOrderRefunds
            FROM dbo.ShopOrder o WHERE Id=@OrderId
            """, settlement, tx, ct));
        var collections = await ReadCollectionsAsync(db, tx, settlement.OrderId, ct);
        await tx.CommitAsync(ct);
        return new(settlement, payment.ConfirmedOrderPayment, payment.PostedOrderRefunds, collections.ToArray());
    }

    internal static Task<IEnumerable<ShopSettlementCollection>> CollectionsAsync(NpgsqlConnection db, long orderId, CancellationToken ct) =>
        ReadCollectionsAsync(db, null, orderId, ct);

    private static Task<IEnumerable<ShopSettlementCollection>> ReadCollectionsAsync(NpgsqlConnection db,
        NpgsqlTransaction? tx, long orderId, CancellationToken ct) => db.QueryAsync<ShopSettlementCollection>(Cmd(
        "SELECT " + CollectionColumns + """
         FROM dbo.CashCollection c WHERE EXISTS(SELECT 1 FROM dbo.ShopOrder o WHERE o.Id=@orderId
             AND o.PlatformOrderGroupKey=c.PlatformOrderGroupKey AND o.PlatformShopOrderKey=c.PlatformShopOrderKey
             AND o.CurrencyCode=c.CurrencyCode) ORDER BY CollectedOnUtc,Id
        """, new { orderId }, tx, ct));

    internal static async Task<ShopSettlementSummary> ResolveAsync(NpgsqlConnection db, Guid actor, Guid key,
        ShopSettlementResolution request, CancellationToken ct)
    {
        var note = ValidateNote(request.Note);
        if (request.DifferenceType is not ("Supplement" or "Deduction" or "OnHold"))
            throw Invalid("差异处理方式无效。");
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var difference = await db.QuerySingleOrDefaultAsync<Difference>(Cmd("""
            SELECT Amount,Status::int Status,DifferenceType,Note FROM dbo.SettlementDifference WHERE SettlementKey=@key FOR UPDATE
            """, new { key }, tx, ct)) ?? throw new ShopOperationException("没有可确认的结算差异。", 404, "not_found");
        if (difference.Status == 1)
        {
            if (difference.DifferenceType != request.DifferenceType || difference.Note != note)
                throw Conflict("结算差异已确认。", "settlement_difference_resolved");
        }
        else
        {
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.SettlementDifference SET DifferenceType=@DifferenceType,Note=@note,Status=1,
                    ResolvedBy=@actor,ResolvedOnUtc=CURRENT_TIMESTAMP WHERE SettlementKey=@key
                """, new { key, actor, request.DifferenceType, note }, tx, ct));
            await ShopAuditWriter.WriteAsync(db, tx, "SettlementDifference", key, "Resolve", actor,
                new { difference.Status, difference.Amount },
                new { Status = 1, difference.Amount, request.DifferenceType, Note = note }, ct);
        }
        var result = await SummaryAsync(db, tx, key, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<ShopSettlementCollection> ResolveCollectionAsync(NpgsqlConnection db, Guid actor, Guid key,
        ShopSettlementCollectionResolution request, CancellationToken ct)
    {
        var note = ValidateNote(request.Note);
        if (request.ReconciliationStatus is not (2 or 3))
            throw Invalid("线下收款对账结果无效。");
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var before = await db.QuerySingleOrDefaultAsync<ShopSettlementCollection>(Cmd("SELECT " + CollectionColumns
            + " FROM dbo.CashCollection WHERE CollectionKey=@key FOR UPDATE", new { key }, tx, ct))
            ?? throw new ShopOperationException("线下收款不存在。", 404, "not_found");
        if (before.ReconciliationStatus is 2 or 3)
            throw Conflict("线下收款已确认。", "collection_reconciled");
        var result = await db.QuerySingleAsync<ShopSettlementCollection>(Cmd("""
            UPDATE dbo.CashCollection SET ReconciliationStatus=@ReconciliationStatus,ReconciledOnUtc=CURRENT_TIMESTAMP
            WHERE CollectionKey=@key RETURNING
            """ + " " + CollectionColumns, new { key, request.ReconciliationStatus }, tx, ct));
        await ShopAuditWriter.WriteAsync(db, tx, "CashCollection", key, "Reconcile", actor,
            new { before.ReconciliationStatus }, new { result.ReconciliationStatus, Note = note }, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task<ShopSettlementSummary> SummaryAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid key, CancellationToken ct) => await db.QuerySingleOrDefaultAsync<ShopSettlementSummary>(Cmd(
            "SELECT " + Columns + From + " WHERE m.SettlementKey=@key", new { key }, tx, ct))
        ?? throw new ShopOperationException("结算镜像不存在。", 404, "not_found");

    private static string ValidateNote(string? input)
    {
        var note = input?.Trim();
        if (note is null || note.Length is < 1 or > 500 || note.Any(char.IsControl))
            throw Invalid("请填写有效的对账说明，最多 500 字。");
        return note;
    }

    private static DateTime Timestamp(DateTimeOffset value) => new(value.UtcTicks - value.UtcTicks % 10, DateTimeKind.Utc);
    private static CommandDefinition Cmd(string sql, object? args, NpgsqlTransaction? tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);
    internal static ShopOperationException Invalid(string detail) => new(detail, 400, "validation_error");
    private static ShopOperationException Conflict(string detail, string type) => new(detail, 409, type);

    private sealed record Mirror(Guid PlatformOrderGroupKey, Guid PlatformShopOrderKey, decimal GrossAmount,
        decimal PlatformFee, decimal RefundAmount, decimal NetAmount, string CurrencyCode, string? PeriodStart, string? PeriodEnd,
        DateTime PlatformCreatedOnUtc, DateTime? SettledOnUtc, decimal? ConfirmedAmount);
    private sealed record ExistingPosting(decimal Amount, int Direction);
    private sealed record Difference(decimal Amount, int Status, string? DifferenceType, string? Note);
    private sealed record PaymentFacts(decimal? ConfirmedOrderPayment, decimal PostedOrderRefunds);
}
