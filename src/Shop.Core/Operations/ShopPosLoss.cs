using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static partial class ShopPos
{
    private static readonly PosLossRules DefaultLossRules = new(new(3, "Warn"), null, null, null, null);

    private sealed record LossPolicyRow(string Rules, Guid Revision);
    private sealed record LossTrigger(string Type, decimal Value, PosLossLimit Limit, string Detail);

    private sealed class LossDenied(Guid actor, string mode, string hash, Guid revision, LossTrigger trigger, LossTrigger[] triggers)
        : ShopOperationException(trigger.Limit.Action == "Block" ? "该操作已被店铺防损规则拦截。" :
            "该操作需防损审批。请联系审批人，在五分钟内用相同内容重试。", 403,
            trigger.Limit.Action == "Block" ? "pos_loss_blocked" : "pos_loss_approval_required")
    {
        internal Guid Actor { get; } = actor;
        internal string Mode { get; } = mode;
        internal string Hash { get; } = hash;
        internal Guid Revision { get; } = revision;
        internal LossTrigger Trigger { get; } = trigger;
        internal LossTrigger[] Triggers { get; } = triggers;
    }

    private static async Task<(PosLossRules Rules, Guid Revision)> ReadLossPolicyAsync(
        NpgsqlConnection db, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<LossPolicyRow>(Cmd(
            "SELECT Rules::text Rules,Revision FROM dbo.PosLossPolicy WHERE Id=1", null, tx, ct));
        return row is null ? (DefaultLossRules, Guid.Empty) : (JsonSerializer.Deserialize<PosLossRules>(row.Rules)!, row.Revision);
    }

    internal static async Task<PosLossRules> GetLossRulesAsync(NpgsqlConnection db, CancellationToken ct) =>
        (await ReadLossPolicyAsync(db, null, ct)).Rules;

    internal static async Task<PosLossRules> SetLossRulesAsync(NpgsqlConnection db, Guid actor, PosLossRules rules, CancellationToken ct)
    {
        ValidateLimit(rules.DuplicateScan, 60, true);
        ValidateLimit(rules.Discount, 100);
        ValidateLimit(rules.RefundAmount, 1000000000);
        ValidateLimit(rules.RefundCount, 1000000, true);
        ValidateLimit(rules.CloseDifference, 1000000000);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var revision = Guid.NewGuid();
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.PosLossPolicy(Id,Rules,Revision) VALUES(1,CAST(@rules AS jsonb),@revision)
            ON CONFLICT(Id) DO UPDATE SET Rules=excluded.Rules,Revision=excluded.Revision
            """, new { rules = JsonSerializer.Serialize(rules), revision }, tx, ct));
        await Audit(db, tx, actor, "PosLossPolicy", revision, "Update", rules, ct);
        await tx.CommitAsync(ct);
        return rules;
    }

    private static void ValidateLimit(PosLossLimit? limit, decimal maximum, bool integer = false)
    {
        if (limit is not null && (limit.Threshold < 0 || limit.Threshold > maximum ||
            integer && decimal.Truncate(limit.Threshold) != limit.Threshold ||
            limit.Action is not ("Warn" or "Block" or "Approve")))
            throw Invalid("防损阈值或动作无效。");
    }

    private static async Task<string[]?> CheckLossAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, string mode,
        string operation, string key, object input, Guid revision, CancellationToken ct, params LossTrigger[] triggers)
    {
        if (triggers.Length == 0)
            return null;
        List<string> warnings = [];
        var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { operation, key, input })));
        if (Array.Find(triggers, trigger => trigger.Limit.Action == "Block") is { } blocked)
            throw new LossDenied(actor, mode, hash, revision, blocked, triggers);
        foreach (var trigger in triggers)
        {
            if (trigger.Limit.Action == "Warn")
            {
                await AddLossEventAsync(db, tx, actor, mode, hash, revision, trigger, ct);
                warnings.Add(trigger.Type switch
                {
                    "Discount" => "折扣超过阈值",
                    "RefundAmount" => "退款金额超过阈值",
                    "RefundCount" => "营业日退款次数超过阈值",
                    "CloseDifference" => "关班差异超过阈值",
                    _ => "短时间内重复扫码"
                });
                continue;
            }

            if (trigger.Limit.Action == "Approve" && await db.ExecuteAsync(Cmd("""
                UPDATE dbo.PosLossEvent SET Status='Used'
                WHERE Id=(SELECT Id FROM dbo.PosLossEvent
                    WHERE Mode=@mode AND Cashier=@actor AND OperationHash=@hash AND PolicyRevision=@revision
                        AND Type=@Type AND Status='Approved' AND ExpiresOnUtc>clock_timestamp()
                    ORDER BY CreatedOnUtc DESC,Id LIMIT 1)
                  AND Status='Approved'
                """, new { mode, actor, hash, revision, trigger.Type }, tx, ct)) == 1)
                continue;

            throw new LossDenied(actor, mode, hash, revision, trigger, triggers);
        }
        return warnings.Count == 0 ? null : warnings.ToArray();
    }

    private static async Task AddLossEventAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, string mode,
        string hash, Guid revision, LossTrigger trigger, CancellationToken ct, bool approvalAvailable = true)
    {
        await LockRequestAsync(db, tx, new Guid(Convert.FromHexString(hash)[..16]), ct);
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.PosLossEvent(Id,Type,Mode,Cashier,OperationHash,PolicyRevision,Action,Value,Threshold,Detail,ExpiresOnUtc,Status)
            SELECT @id,@Type,@mode,@actor,@hash,@revision,@Action,@Value,@Threshold,@Detail,
                CASE WHEN @approval THEN clock_timestamp()+interval '5 minutes' END,
                CASE WHEN @approval THEN 'Pending' ELSE 'Logged' END
            WHERE NOT EXISTS (
                SELECT 1 FROM dbo.PosLossEvent WHERE Mode=@mode AND Cashier=@actor AND OperationHash=@hash
                    AND PolicyRevision=@revision AND Type=@Type
                    AND (ExpiresOnUtc IS NULL OR ExpiresOnUtc>clock_timestamp()))
            """, new { id = Guid.NewGuid(), mode, actor, hash, revision, trigger.Type, trigger.Value,
                trigger.Limit.Action, trigger.Limit.Threshold, approval = approvalAvailable && trigger.Limit.Action == "Approve",
                Detail = trigger.Detail[..Math.Min(trigger.Detail.Length, 1600)] }, tx, ct));
    }

    private static async Task PersistLossDenialAsync(NpgsqlConnection db, LossDenied error, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        foreach (var trigger in error.Triggers)
            await AddLossEventAsync(db, tx, error.Actor, error.Mode, error.Hash, error.Revision, trigger, ct,
                approvalAvailable: error.Trigger.Limit.Action != "Block");
        var denied = await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.PosLossEvent WHERE Mode=@Mode AND Cashier=@Actor
                AND OperationHash=@Hash AND PolicyRevision=@Revision AND Type=@Type
                AND Status='Rejected' AND ExpiresOnUtc>clock_timestamp())
            """, new { error.Mode, error.Actor, error.Hash, error.Revision, error.Trigger.Type }, tx, ct));
        await tx.CommitAsync(ct);
        if (denied)
            throw new ShopOperationException("防损审批已拒绝，请修改或取消本次操作。", 403, "pos_loss_rejected");
    }

    internal static async Task<PosLossLogRow[]> ListLossAsync(NpgsqlConnection db, string mode, string? type,
        Guid? cashier, DateTimeOffset? from, DateTimeOffset? to, bool pending, CancellationToken ct) =>
        (await db.QueryAsync<PosLossLogRow>(Cmd("""
            SELECT Id,Type,Cashier,Action,Value,Threshold,Detail,CreatedOnUtc,ExpiresOnUtc,
                CASE WHEN Status IN ('Pending','Approved') AND ExpiresOnUtc<=clock_timestamp() THEN 'Expired' ELSE Status END Status,
                DecidedBy,DecidedOnUtc,Reason
            FROM dbo.PosLossEvent WHERE Mode=@mode AND (CAST(@type AS text) IS NULL OR Type=@type) AND (CAST(@cashier AS uuid) IS NULL OR Cashier=@cashier)
                AND (CAST(@from AS timestamptz) IS NULL OR CreatedOnUtc>=@from) AND (CAST(@to AS timestamptz) IS NULL OR CreatedOnUtc<@to)
                AND (NOT @pending OR (Status='Pending' AND ExpiresOnUtc>clock_timestamp()))
            ORDER BY CreatedOnUtc DESC,Id DESC LIMIT 200
            """, new { mode, type, cashier, from = from?.UtcDateTime, to = to?.UtcDateTime, pending }, null, ct))).ToArray();

    internal static async Task<PosLossDecision> DecideLossAsync(NpgsqlConnection db, Guid actor, string mode,
        Guid id, PosLossDecision decision, CancellationToken ct)
    {
        var reason = decision.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw Invalid("请填写审批原因（最多 500 字）。");
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var changed = await db.ExecuteAsync(Cmd("""
            UPDATE dbo.PosLossEvent SET Status=@status,DecidedBy=@actor,DecidedOnUtc=clock_timestamp(),Reason=@reason
            WHERE Id=@id AND Mode=@mode AND Status='Pending' AND ExpiresOnUtc>clock_timestamp()
                AND PolicyRevision=COALESCE((SELECT Revision FROM dbo.PosLossPolicy WHERE Id=1),'00000000-0000-0000-0000-000000000000'::uuid)
            """, new { id, mode, actor, reason, status = decision.Approve ? "Approved" : "Rejected" }, tx, ct));
        if (changed == 0)
            throw Conflict("审批不存在、已处理或已过期。", "pos_loss_approval_unavailable");
        await Audit(db, tx, actor, "PosLossEvent", id, decision.Approve ? "Approve" : "Reject", new { reason }, ct);
        await tx.CommitAsync(ct);
        return decision with { Reason = reason };
    }

    internal static Task<PosLossScan> RecordLossScanAsync(NpgsqlConnection db, Guid actor, string mode, PosLossScan scan,
        CancellationToken ct) =>
        WriteAsync(db, actor, mode, "PosLossScan", scan.ScanId.ToString("N"), scan, async tx =>
        {
            if (scan.ScanId == Guid.Empty || scan.ProductId <= 0 || scan.ElapsedSeconds is < 0 or > 60)
                throw Invalid("扫码记录无效。");
            var (rules, revision) = await ReadLossPolicyAsync(db, tx, ct);
            if (rules.DuplicateScan is { Threshold: >0 } limit && scan.ElapsedSeconds <= limit.Threshold)
            {
                var trigger = new LossTrigger("DuplicateScan", scan.ElapsedSeconds, limit,
                    $"商品 #{scan.ProductId}" + (scan.Offline ? "，离线上报" : ""));
                if (scan.Offline)
                    await AddLossEventAsync(db, tx, actor, mode, ChannelHash(scan), revision,
                        trigger, ct, approvalAvailable: false);
                else
                    await CheckLossAsync(db, tx, actor, mode, "scan", scan.ScanId.ToString("N"), scan, revision, ct, trigger);
            }
            return scan;
        }, bindMode: false, ct);

    private static Task<string[]?> CheckSaleDiscountAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, string mode,
        string operation, string key, object input, PosSaleLine[] lines, decimal original, decimal subtotal, decimal discount,
        PosLossRules rules, Guid revision, CancellationToken ct)
    {
        if (rules.Discount is null || original <= 0)
            return Task.FromResult<string[]?>(null);
        var percent = Math.Max(0, (original - subtotal + discount) * 100 / original);
        var detail = $"商品 {string.Join(",", lines.Select(line => line.ProductId))}，优惠金额 {Math.Max(0, original - subtotal + discount):0.####}";
        return CheckLossAsync(db, tx, actor, mode, operation, key, new { input, original, subtotal, discount }, revision, ct,
            Exceeds("Discount", percent, rules.Discount, detail));
    }

    private static Task LockLossRefundsAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct) =>
        db.ExecuteAsync(Cmd("SELECT pg_advisory_xact_lock(3070473132341245383)", null, tx, ct));

    private static async Task<string[]?> CheckRefundLossAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, string mode,
        string operation, string key, object input, decimal amount, string detail, CancellationToken ct)
    {
        var (rules, revision) = await ReadLossPolicyAsync(db, tx, ct);
        LossTrigger[] countTriggers = [];
        if (rules.RefundCount is { } limit)
        {
            var count = await db.ExecuteScalarAsync<long>(Cmd("""
                SELECT (SELECT count(*) FROM dbo.PosRefund r JOIN dbo.SalesReturn s ON s.Id=r.SalesReturnId
                    WHERE ((s.CreatedOnUtc AT TIME ZONE 'Asia/Shanghai') -
                        (i.PosDayCut-time '00:00'))::date =
                        ((clock_timestamp() AT TIME ZONE 'Asia/Shanghai') - (i.PosDayCut-time '00:00'))::date)
                    + (SELECT count(*) FROM dbo.PosRefundRequest r
                      JOIN dbo.PosShift sh ON sh.Id=(r.ReturnInput->>'ShiftId')::bigint
                      WHERE r.State IN ('Pending','Confirmed') AND sh.BusinessDay =
                        ((clock_timestamp() AT TIME ZONE 'Asia/Shanghai') - (i.PosDayCut-time '00:00'))::date)
                FROM dbo.ShopInstance i WHERE i.Id=1
                """, null, tx, ct));
            countTriggers = Exceeds("RefundCount", count + 1, limit, detail);
        }
        return await CheckLossAsync(db, tx, actor, mode, operation, key, new { input, amount }, revision, ct,
            [.. Exceeds("RefundAmount", amount, rules.RefundAmount, detail), .. countTriggers]);
    }

    private static LossTrigger[] Exceeds(string type, decimal value, PosLossLimit? limit, string detail) =>
        limit is not null && value > limit.Threshold ? [new(type, value, limit, detail)] : [];
}
