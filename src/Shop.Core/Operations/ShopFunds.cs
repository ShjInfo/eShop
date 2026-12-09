using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopFunds
{
    private const string AccountColumns = """
        Id,AccountKey,Name,Kind::int Kind,BankName,right(AccountNo,4) AccountNoLastFour,
        CurrencyCode::text CurrencyCode,IsDefault,IsActive,RowVersion
        """;
    private const string TransactionColumns = """
        t.Id,t.TransactionKey,t.FundAccountId AccountId,t.Direction::int Direction,t.Amount,t.CounterAccountId,
        t.SourceType,t.SourceId,t.OccurredOnUtc,t.Remark,t.CreatedBy,t.CreatedOnUtc,t.BalanceAfter,
        (t.Direction=2 AND t.BalanceAfter<0) Overdrawn,t.ReversesTransactionId
        """;
    private static readonly string[] Sources =
        ["ManualReceipt", "ManualPayment", "PurchasePayment", "Refund", "Settlement", "PosSale", "PosRefund", "Opening", "Adjustment", "RepairReceipt", "CleaningReceipt", "FilterInstallationReceipt"];

    internal static Task<IEnumerable<ShopFundAccount>> AccountsAsync(NpgsqlConnection db, CancellationToken ct) =>
        db.QueryAsync<ShopFundAccount>(Command("SELECT " + AccountColumns + " FROM dbo.FundAccount ORDER BY Id", null, null, ct));

    internal static async Task<ShopFundAccount> CreateAccountAsync(NpgsqlConnection db, Guid actor,
        ShopFundAccountCreate request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        if (request.AccountKey == Guid.Empty)
            throw Invalid("请提供资金账户键。");
        var fields = AccountFields.Create(request.Name, request.Kind, request.BankName, request.AccountNo, request.IsDefault);
        var account = await db.QuerySingleOrDefaultAsync<ShopFundAccount>(Command("""
            INSERT INTO dbo.FundAccount(AccountKey,Name,Kind,BankName,AccountNo,IsDefault)
            VALUES(@AccountKey,@Name,@Kind,@BankName,@AccountNo,@IsDefault)
            ON CONFLICT(AccountKey) DO NOTHING RETURNING
            """ + " " + AccountColumns, Parameters(fields, new { request.AccountKey }), tx, ct))
            ?? throw Conflict("资金账户键已存在。", "duplicate_request");
        return await AuditAccountAsync(db, tx, actor, "Create", null, account, ct);
    }

    internal static async Task<ShopFundAccount> UpdateAccountAsync(NpgsqlConnection db, Guid actor,
        ShopFundAccountUpdate request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var before = await LockAccountAsync(db, tx, request.Id, ct);
        CheckVersion(before, request.RowVersion);
        var fields = AccountFields.Create(request.Name, request.Kind, request.BankName, request.AccountNo, request.IsDefault);
        var account = await db.QuerySingleAsync<ShopFundAccount>(Command("""
            UPDATE dbo.FundAccount SET Name=@Name,Kind=@Kind,BankName=@BankName,
                AccountNo=CASE WHEN @replaceNumber THEN @AccountNo ELSE AccountNo END,
                IsDefault=@IsDefault,RowVersion=RowVersion+1 WHERE Id=@Id RETURNING
            """ + " " + AccountColumns, Parameters(fields, new { request.Id, replaceNumber = request.AccountNo is not null }), tx, ct));
        return await AuditAccountAsync(db, tx, actor, "Update", before, account, ct);
    }

    internal static async Task<ShopFundAccount> ToggleAccountAsync(NpgsqlConnection db, Guid actor,
        long id, ShopFundAccountToggle request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var before = await LockAccountAsync(db, tx, id, ct);
        CheckVersion(before, request.RowVersion);
        if (before.IsActive == request.IsActive)
        {
            await tx.CommitAsync(ct);
            return before;
        }
        var account = await db.QuerySingleAsync<ShopFundAccount>(Command("""
            UPDATE dbo.FundAccount SET IsActive=@IsActive,RowVersion=RowVersion+1 WHERE Id=@id RETURNING
            """ + " " + AccountColumns, new { id, request.IsActive }, tx, ct));
        return await AuditAccountAsync(db, tx, actor, request.IsActive ? "Enable" : "Disable", before, account, ct);
    }

    internal static async Task<ShopFundTransactionPage> TransactionsAsync(NpgsqlConnection db, long? accountId,
        DateTime? from, DateTime? to, string? sourceType, int pageIndex, int pageSize, CancellationToken ct, string? channel = null)
    {
        CheckRange(from, to);
        if (accountId is <= 0 || pageIndex < 0 || pageSize is < 1 or > 100 ||
            (sourceType is not null && !Sources.Contains(sourceType, StringComparer.Ordinal)))
            throw Invalid("流水筛选或分页参数无效。");

        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        const string filter = """
             FROM dbo.FundTransaction t
             WHERE (@accountId IS NULL OR t.FundAccountId=@accountId)
               AND (CAST(@from AS timestamptz) IS NULL OR t.OccurredOnUtc>=@from)
               AND (CAST(@to AS timestamptz) IS NULL OR t.OccurredOnUtc<@to)
               AND (@sourceType IS NULL OR t.SourceType=@sourceType)
               AND (@channel IS NULL OR CASE COALESCE(
                   (SELECT original.SourceType FROM dbo.FundTransaction original WHERE original.Id=t.ReversesTransactionId),t.SourceType)
                   WHEN 'PosSale' THEN 'InStore' WHEN 'PosRefund' THEN 'InStore'
                   WHEN 'Settlement' THEN 'Platform' WHEN 'Refund' THEN 'Platform' WHEN 'RepairReceipt' THEN 'Platform'
                   WHEN 'CleaningReceipt' THEN 'Platform' WHEN 'FilterInstallationReceipt' THEN 'Platform' END=@channel)
            """;
        var args = new { accountId, from, to, sourceType, channel, pageSize, offset = (long)pageIndex * pageSize };
        var count = await db.ExecuteScalarAsync<long>(Command("SELECT count(*)" + filter, args, tx, ct));
        var rows = await db.QueryAsync<ShopFundTransaction>(Command("SELECT " + TransactionColumns + filter
            + " ORDER BY t.OccurredOnUtc DESC,t.Id DESC LIMIT @pageSize OFFSET @offset", args, tx, ct));
        await tx.CommitAsync(ct);
        return new(pageIndex, pageSize, count, rows.ToArray());
    }

    internal static async Task<ShopFundBalance[]> BalancesAsync(NpgsqlConnection db, long? accountId,
        DateTime? from, DateTime? to, CancellationToken ct)
    {
        CheckRange(from, to);
        if (accountId is <= 0)
            throw Invalid("资金账户无效。");
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var accounts = (await db.QueryAsync<ShopFundAccount>(Command("SELECT " + AccountColumns
            + " FROM dbo.FundAccount WHERE (@accountId IS NULL OR Id=@accountId) ORDER BY Id",
            new { accountId }, tx, ct))).ToArray();
        if (accountId is not null && accounts.Length == 0)
            throw NotFound();
        var totals = (await db.QueryAsync<BalanceTotals>(Command("""
            SELECT t.FundAccountId AccountId,
                   COALESCE(sum(CASE t.Direction WHEN 1 THEN t.Amount ELSE -t.Amount END)
                            FILTER (WHERE flags.IsOpening),0) Opening,
                   COALESCE(sum(t.Amount) FILTER (WHERE NOT flags.IsOpening AND t.Direction=1),0) Receipts,
                   COALESCE(sum(t.Amount) FILTER (WHERE NOT flags.IsOpening AND t.Direction=2),0) Payments
            FROM dbo.FundTransaction t
            LEFT JOIN dbo.FundTransaction original ON original.Id=t.ReversesTransactionId
            CROSS JOIN LATERAL (SELECT COALESCE(t.OccurredOnUtc<@from,false)
                              OR COALESCE(original.SourceType,t.SourceType)='Opening' AS IsOpening) flags
            WHERE t.FundAccountId=ANY(@ids) AND (CAST(@to AS timestamptz) IS NULL OR t.OccurredOnUtc<@to)
            GROUP BY t.FundAccountId
            """, new { ids = accounts.Select(account => account.Id).ToArray(), from, to }, tx, ct)))
            .ToDictionary(total => total.AccountId);
        await tx.CommitAsync(ct);
        return accounts.Select(account =>
        {
            var total = totals.GetValueOrDefault(account.Id) ?? new BalanceTotals(account.Id, 0, 0, 0);
            return new ShopFundBalance(account, total.Opening, total.Receipts, total.Payments,
                total.Opening + total.Receipts - total.Payments);
        }).ToArray();
    }

    internal static async Task<ShopFundTransaction> RecordManualAsync(NpgsqlConnection db, Guid actor, int direction,
        string? requestKey, ShopFundPost request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var manual = direction == 1 ? "ManualReceipt" : "ManualPayment";
        var source = request.SourceType ?? manual;
        if ((source != manual && source != "Opening") || request.SourceId == Guid.Empty || request.AccountId <= 0 ||
            request.Amount <= 0 || request.Amount >= 100_000_000_000_000m || decimal.Round(request.Amount, 4) != request.Amount)
            throw Invalid("资金来源、账户或金额无效，金额最多四位小数。");

        var advanceOrderId = source == "ManualReceipt" && request.SourceId.HasValue
            ? await db.QuerySingleOrDefaultAsync<long?>(Command(
                "SELECT Id FROM dbo.ShopOrder WHERE ShopOrderKey=@SourceId FOR UPDATE", request, tx, ct))
            : null;
        var posting = new Posting(request.TransactionKey, request.AccountId, direction, request.Amount, source,
            request.SourceId ?? request.TransactionKey, NormalizeTime(request.OccurredOnUtc), Clean(request.Remark, 500), null);
        var result = await PostAsync(db, tx, actor, requestKey, posting, ct, advanceOrderId: advanceOrderId);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<ShopFundTransaction> ReverseAsync(NpgsqlConnection db, Guid actor, long originalId,
        string? requestKey, ShopFundReverse request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        await db.ExecuteAsync(Command("""
            SELECT o.Id FROM dbo.FundTransaction f JOIN dbo.ShopOrder o ON o.ShopOrderKey=f.SourceId
            WHERE f.Id=@originalId AND f.SourceType='ManualReceipt' FOR UPDATE OF o
            """, new { originalId }, tx, ct));
        var original = await db.QuerySingleOrDefaultAsync<ShopFundTransaction>(Command(
            "SELECT " + TransactionColumns + " FROM dbo.FundTransaction t WHERE t.Id=@originalId FOR UPDATE OF t",
            new { originalId }, tx, ct)) ?? throw NotFound();
        if (original.SourceType is not ("ManualReceipt" or "ManualPayment" or "Opening"))
            throw Conflict("该来源流水不能手工冲销。", "invalid_state");
        var voucherKey=await db.ExecuteScalarAsync<Guid?>(Command(
            "SELECT VoucherKey FROM dbo.Voucher WHERE SourceType=@SourceType AND SourceId=@TransactionKey AND NOT IsReversal",original,tx,ct));
        if(voucherKey.HasValue&&await ShopVouchers.HasLiveCorrectionAsync(db,tx,voucherKey.Value,ct))
            throw Conflict("关联凭证已有科目更正流程，请连同更正记录统一核查，不能单独冲销资金流水。","voucher_correction_conflict");

        if (await db.ExecuteScalarAsync<bool>(Command(
            "SELECT EXISTS(SELECT 1 FROM dbo.PaymentAllocation WHERE FundTransactionId=@originalId)", new { originalId }, tx, ct)))
            throw Conflict("已用于核销的资金流水不能直接冲销。", "fund_already_allocated");

        var occurred = NormalizeTime(request.OccurredOnUtc);
        if (occurred < original.OccurredOnUtc)
            throw Invalid("冲销时间不能早于原流水。");

        var posting = new Posting(request.TransactionKey, original.AccountId, original.Direction == 1 ? 2 : 1,
            original.Amount, "Adjustment", original.TransactionKey, occurred, Clean(request.Remark, 500), originalId);
        var result = await PostAsync(db, tx, actor, requestKey, posting, ct, original.OccurredOnUtc);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static Task<ShopFundTransaction> PostRefundAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid actor, Guid refundKey, long accountId, decimal amount, DateTime occurredOnUtc, CancellationToken ct) =>
        PostAsync(db, tx, actor, null,
            new Posting(refundKey, accountId, 2, amount, "Refund", refundKey, occurredOnUtc, null, null), ct);

    internal static Task<ShopFundTransaction> PostMockOrderReceiptAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        Guid actor,Guid payment,Guid order,long accountId,decimal amount,DateTime occurred,string source,string summary,CancellationToken ct) =>
        PostAsync(db,tx,actor,null,new Posting(payment,accountId,1,amount,source,order,occurred,summary,null),ct);

    internal static Task<ShopFundTransaction> PostPosAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid actor, Guid key, long accountId, decimal amount, bool refund, CancellationToken ct,bool simulated=false) =>
        PostAsync(db, tx, actor, null,
            new Posting(key, accountId, refund ? 2 : 1, amount, refund ? "PosRefund" : "PosSale", key, null,
                simulated?refund?"模拟POS退款（未退真钱）":"模拟POS销售收款（未扣真钱）":null, null), ct);

    internal static Task<ShopFundTransaction> PostSettlementAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid actor, Guid settlementKey, long accountId, decimal amount, DateTime occurredOnUtc, CancellationToken ct)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("Settlement:" + settlementKey.ToString("D"));
        var key = new Guid(System.Security.Cryptography.SHA256.HashData(bytes).AsSpan(0, 16));
        return PostAsync(db, tx, actor, null,
            new Posting(key, accountId, 1, amount, "Settlement", settlementKey, occurredOnUtc, null, null), ct);
    }

    internal static Task<ShopFundTransaction> PostOpeningAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid actor,
        Guid shopKey,long accountId,decimal difference,CancellationToken ct,DateTime? occurredOnUtc=null)
    {
        var key=new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"ShopOpening:{shopKey:D}:{accountId}")).AsSpan(0,16));
        return PostAsync(db,tx,actor,null,new Posting(key,accountId,difference>0?1:2,Math.Abs(difference),
            "Opening",shopKey,occurredOnUtc,"开店期初：补齐至店主核对余额",null),ct);
    }

    private static async Task<ShopFundTransaction> PostAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid actor, string? requestKey, Posting posting, CancellationToken ct, DateTime? originalOn = null, long? advanceOrderId = null)
    {
        if (posting.TransactionKey == Guid.Empty)
            throw Invalid("请提供资金流水键。");

        var transactionLock = "fund:transaction:" + posting.TransactionKey.ToString("D");
        var headerLock = requestKey is null ? transactionLock : "fund:header:" + requestKey;
        await db.ExecuteAsync(Command("""
            SELECT pg_advisory_xact_lock(keys.LockId)
            FROM (SELECT DISTINCT hashtextextended(value,0) AS LockId FROM unnest(@keys) AS value) keys
            ORDER BY keys.LockId
            """, new { keys = new[] { transactionLock, headerLock } }, tx, ct));

        var matches = (await db.QueryAsync<PostedRequest>(Command("""
            SELECT t.Id,t.TransactionKey,t.FundAccountId AccountId,t.Direction::int Direction,t.Amount,
                   t.SourceType,t.SourceId,t.RequestedOnUtc,t.Remark,t.ReversesTransactionId
            FROM dbo.FundTransaction t WHERE t.TransactionKey=@TransactionKey OR t.Id=(
                SELECT FundTransactionId FROM dbo.FundTransactionRequest WHERE RequestKey=@requestKey)
            """, Parameters(posting, new { requestKey }), tx, ct))).ToArray();
        if (matches.Length > 1 || (matches.Length == 1 && !matches[0].Matches(posting)))
            throw Conflict("幂等键与已有请求冲突。", "duplicate_request");

        long id;
        if (matches.Length == 1)
        {
            id = matches[0].Id;
        }
        else
        {
            // This row serializes postings, reversals and account changes for a single account.
            var account = await LockAccountAsync(db, tx, posting.AccountId, ct);
            if (!account.IsActive && posting.ReversesTransactionId is null)
                throw Conflict("资金账户已停用。", "invalid_state");
            var balance = await db.ExecuteScalarAsync<decimal>(Command("""
                SELECT COALESCE(sum(CASE Direction WHEN 1 THEN Amount ELSE -Amount END),0)
                FROM dbo.FundTransaction WHERE FundAccountId=@AccountId
                """, new { posting.AccountId }, tx, ct));
            var balanceAfter = balance + (posting.Direction == 1 ? posting.Amount : -posting.Amount);
            id = await db.QuerySingleOrDefaultAsync<long?>(Command("""
                INSERT INTO dbo.FundTransaction(TransactionKey,FundAccountId,Direction,Amount,SourceType,SourceId,
                    OccurredOnUtc,RequestedOnUtc,IdempotencyKey,Remark,CreatedBy,BalanceAfter,ReversesTransactionId)
                VALUES(@TransactionKey,@AccountId,@Direction,@Amount,@SourceType,@SourceId,
                    COALESCE(@RequestedOnUtc,GREATEST(clock_timestamp(),@originalOn)),@RequestedOnUtc,
                    @storedKey,@Remark,@actor,@balanceAfter,@ReversesTransactionId)
                ON CONFLICT(ReversesTransactionId) DO NOTHING RETURNING Id
                """, Parameters(posting, new
                {
                    actor,
                    balanceAfter,
                    storedKey = requestKey is null ? transactionLock["fund:".Length..] : "header:" + requestKey,
                    originalOn
                }), tx, ct)) ?? throw Conflict("原流水已冲销。", "invalid_state");

            var occurred = await db.ExecuteScalarAsync<DateTime>(Command(
                "SELECT OccurredOnUtc FROM dbo.FundTransaction WHERE Id=@id", new { id }, tx, ct));
            await ShopAccounting.RejectClosedDateAsync(db, tx, occurred.Year, occurred.Month, ct);
            if (posting.SourceType is "ManualReceipt" or "ManualPayment" or "PurchasePayment" or "Adjustment")
                await ShopPostingRules.FundAsync(db, tx, actor, posting.TransactionKey, posting.SourceType,
                    posting.Direction, posting.Amount, account.Kind, posting.AccountId, occurred, posting.ReversesTransactionId, advanceOrderId, ct);
            await ShopAuditWriter.WriteAsync(db, tx, "FundTransaction", posting.TransactionKey,
                posting.ReversesTransactionId is null ? "Create" : "Reverse", actor, null,
                new { posting.AccountId, posting.Direction, posting.Amount, posting.SourceType, posting.SourceId,
                    posting.ReversesTransactionId, BalanceAfter = balanceAfter }, ct);
        }

        if (requestKey is not null)
            await db.ExecuteAsync(Command("""
                INSERT INTO dbo.FundTransactionRequest(RequestKey,FundTransactionId) VALUES(@requestKey,@id)
                ON CONFLICT(RequestKey) DO NOTHING
                """, new { requestKey, id }, tx, ct));

        return await db.QuerySingleAsync<ShopFundTransaction>(Command(
            "SELECT " + TransactionColumns + " FROM dbo.FundTransaction t WHERE t.Id=@id", new { id }, tx, ct));
    }

    private static async Task<ShopFundAccount> LockAccountAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long id, CancellationToken ct) => await db.QuerySingleOrDefaultAsync<ShopFundAccount>(Command(
            "SELECT " + AccountColumns + " FROM dbo.FundAccount WHERE Id=@id FOR UPDATE",
            new { id }, tx, ct)) ?? throw NotFound();

    private static async Task<ShopFundAccount> AuditAccountAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid actor, string action, ShopFundAccount? before, ShopFundAccount after, CancellationToken ct)
    {
        await ShopAuditWriter.WriteAsync(db, tx, "FundAccount", after.AccountKey, action, actor,
            AccountAudit(before), AccountAudit(after), ct);
        await tx.CommitAsync(ct);
        return after;
    }

    private static object? AccountAudit(ShopFundAccount? account) => account is null ? null :
        new { account.Id, account.Name, account.Kind, account.IsDefault, account.IsActive, account.RowVersion };

    private static void CheckVersion(ShopFundAccount account, long version)
    {
        if (version <= 0)
            throw Invalid("请提供账户版本。");
        if (account.RowVersion != version)
            throw Conflict("资金账户已更新，请刷新后重试。", "stale_version");
    }

    private static void CheckRange(DateTime? from, DateTime? to)
    {
        if (from >= to)
            throw Invalid("结束时间必须晚于开始时间。");
    }

    private static DateTime? NormalizeTime(DateTimeOffset? value) => value is { } time
        ? new DateTime(time.UtcTicks - time.UtcTicks % 10, DateTimeKind.Utc) : null;

    private static string? Clean(string? text, int limit)
    {
        var value = text?.Trim();
        if (value?.Length > limit || value?.Contains('\0') == true)
            throw Invalid("文本长度或格式无效。");
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static DynamicParameters Parameters(object fields, object extras)
    {
        var args = new DynamicParameters(fields);
        args.AddDynamicParams(extras);
        return args;
    }

    private static CommandDefinition Command(string sql, object? args, NpgsqlTransaction? tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);

    internal static ShopOperationException Invalid(string message) => new(message, 400);
    private static ShopOperationException NotFound() => new("资金账户或流水不存在。", 404, "not_found");
    private static ShopOperationException Conflict(string message, string type) => new(message, 409, type);

    private sealed record AccountFields(string Name, int Kind, string? BankName, string? AccountNo, bool IsDefault)
    {
        internal static AccountFields Create(string? name, int kind, string? bankName, string? accountNo, bool isDefault)
        {
            if (kind is < 0 or > 3)
                throw Invalid("资金账户类型无效。");
            return new(Clean(name, 120) ?? throw Invalid("请填写账户名称。"), kind,
                Clean(bankName, 120), Clean(accountNo, 80), isDefault);
        }
    }

    private sealed record BalanceTotals(long AccountId, decimal Opening, decimal Receipts, decimal Payments);

    private sealed record Posting(Guid TransactionKey, long AccountId, int Direction, decimal Amount, string SourceType,
        Guid SourceId, DateTime? RequestedOnUtc, string? Remark, long? ReversesTransactionId);

    private sealed record PostedRequest(long Id, Guid TransactionKey, long AccountId, int Direction, decimal Amount,
        string SourceType, Guid SourceId, DateTime? RequestedOnUtc, string? Remark, long? ReversesTransactionId)
    {
        internal bool Matches(Posting request) =>
            (TransactionKey, AccountId, Direction, Amount, SourceType, SourceId, RequestedOnUtc, Remark, ReversesTransactionId) ==
            (request.TransactionKey, request.AccountId, request.Direction, request.Amount, request.SourceType, request.SourceId,
                request.RequestedOnUtc, request.Remark, request.ReversesTransactionId);
    }
}
