using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

// Accept this projection only from an authenticated channel verifier.
internal sealed record VerifiedPosChannelEvent(Guid ShopKey, string Channel, string Merchant, string EventId,
    string ChannelOrder, string? ChannelRefund, string Currency, decimal Amount, string Outcome);
internal sealed record PosChannelCompletion(Guid LeaseKey, string? Result);
internal sealed record PosChannelLease(long InboxId, Guid LeaseKey, VerifiedPosChannelEvent Event);

public sealed partial class PlatformAdminRepository
{
    internal async Task<long> ReceivePosChannelEventAsync(VerifiedPosChannelEvent evidence, CancellationToken ct)
    {
        if (evidence.ShopKey == Guid.Empty || evidence.Currency != "CNY" ||
            evidence.Amount is <= 0 or >= 100_000_000_000_000m || decimal.Round(evidence.Amount, 4) != evidence.Amount ||
            !ValidChannelId(evidence.Channel) || !ValidChannelId(evidence.Merchant) || !ValidChannelId(evidence.EventId) ||
            !ValidChannelId(evidence.ChannelOrder) || (evidence.ChannelRefund is not null && !ValidChannelId(evidence.ChannelRefund)) ||
            evidence.Outcome is not ("Pending" or "Succeeded" or "Failed"))
            throw new ShopRegistrationException("支付事件无效。", 400);

        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Evidence = evidence with { Amount = 0m },
            Amount = evidence.Amount.ToString("0.0000", CultureInfo.InvariantCulture) }));
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var id = await db.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            INSERT INTO dbo.PosChannelInbox(ShopId,ShopKey,Channel,Merchant,EventId,ChannelOrder,ChannelRefund,Currency,Amount,Outcome,PayloadHash)
            SELECT s.Id,@ShopKey,@Channel,@Merchant,@EventId,@ChannelOrder,@ChannelRefund,@Currency,@Amount,@Outcome,@hash
            FROM dbo.Shop s WHERE s.ShopInstanceKey=@ShopKey
            ON CONFLICT(Channel,Merchant,EventId) DO NOTHING
            RETURNING Id
            """, new { evidence.ShopKey, evidence.Channel, evidence.Merchant, evidence.EventId, evidence.ChannelOrder,
                evidence.ChannelRefund, evidence.Currency, evidence.Amount, evidence.Outcome, hash }, tx, cancellationToken: ct));
        if (id is null)
        {
            var stored = await db.QuerySingleOrDefaultAsync<StoredPosChannelEvent>(new CommandDefinition("""
                SELECT Id,PayloadHash FROM dbo.PosChannelInbox WHERE Channel=@Channel AND Merchant=@Merchant AND EventId=@EventId
                """, evidence, tx, cancellationToken: ct));
            if (stored is null)
                throw new ShopRegistrationException("支付事件所属店铺不存在。", 404);
            if (!CryptographicOperations.FixedTimeEquals(stored.PayloadHash, hash))
                throw new ShopRegistrationException("同一渠道事件号的内容不一致。", 409);
            id = stored.Id;
        }
        else
        {
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.PosChannelDispatch(InboxId,TargetMode)
                SELECT i.Id, CASE WHEN EXISTS (SELECT 1 FROM dbo.ShopApplication a
                    WHERE a.ShopId=i.ShopId AND a.Status=2 AND a.HostingMode='self') THEN 'self' ELSE 'platform' END
                FROM dbo.PosChannelInbox i WHERE i.Id=@id
                """, new { id }, tx, cancellationToken: ct));
        }
        await tx.CommitAsync(ct);
        return id.Value;
    }

    internal async Task<PosChannelLease?> LeasePosChannelEventAsync(int shopId, Guid? generation, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        var leaseKey = Guid.NewGuid();
        var row = await db.QuerySingleOrDefaultAsync<LeasedPosChannelEvent>(new CommandDefinition("""
            WITH next AS (
                SELECT d.InboxId FROM dbo.PosChannelDispatch d
                JOIN dbo.PosChannelInbox i ON i.Id=d.InboxId
                JOIN dbo.Shop s ON s.Id=i.ShopId AND s.ShopInstanceKey=i.ShopKey
                WHERE s.Id=@shopId AND NOT s.IsDisabled AND d.TargetMode=@mode AND d.Result IS NULL
                  AND (@generation IS NULL OR EXISTS (SELECT 1 FROM dbo.ShopSelfHosting h
                      WHERE h.ShopId=s.Id AND h.Generation=@generation FOR SHARE))
                  AND (d.NextAttemptOnUtc<=clock_timestamp() OR
                      (d.LeaseGeneration IS NOT NULL AND d.LeaseGeneration IS DISTINCT FROM @generation))
                  AND (d.LeaseUntilUtc IS NULL OR d.LeaseUntilUtc<=clock_timestamp() OR d.LeaseGeneration IS DISTINCT FROM @generation)
                ORDER BY d.NextAttemptOnUtc,d.InboxId LIMIT 1 FOR UPDATE OF d SKIP LOCKED
            ), leased AS (
                UPDATE dbo.PosChannelDispatch d SET Attempts=Attempts+1,LeaseKey=@leaseKey,LeaseGeneration=@generation,
                    LeaseUntilUtc=clock_timestamp()+interval '2 minutes'
                FROM next WHERE d.InboxId=next.InboxId RETURNING d.InboxId
            )
            SELECT i.Id,i.ShopKey,i.Channel,i.Merchant,i.EventId,i.ChannelOrder,i.ChannelRefund,i.Currency,i.Amount,i.Outcome
            FROM leased JOIN dbo.PosChannelInbox i ON i.Id=leased.InboxId
            """, new { shopId, generation, mode = generation.HasValue ? "self" : "platform", leaseKey }, cancellationToken: ct));
        return row is null ? null : new(row.Id, leaseKey, new(row.ShopKey, row.Channel, row.Merchant, row.EventId,
            row.ChannelOrder, row.ChannelRefund, row.Currency, row.Amount, row.Outcome));
    }

    internal async Task<bool> CompletePosChannelEventAsync(int shopId, Guid? generation, long inboxId, Guid leaseKey,
        string? result, CancellationToken ct)
    {
        if (result is not (null or "Applied" or "Rejected"))
            throw new ShopRegistrationException("投递结果无效。", 400);
        await using var db = new NpgsqlConnection(_connectionString);
        return await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.PosChannelDispatch d SET Result=@result,
                CompletedOnUtc=CASE WHEN CAST(@result AS text) IS NOT NULL THEN clock_timestamp() END,
                NextAttemptOnUtc=clock_timestamp()+LEAST(d.Attempts,60)*interval '5 seconds',
                LeaseKey=NULL,LeaseGeneration=NULL,LeaseUntilUtc=NULL
            FROM dbo.PosChannelInbox i JOIN dbo.Shop s ON s.Id=i.ShopId AND s.ShopInstanceKey=i.ShopKey
            WHERE d.InboxId=i.Id AND i.Id=@inboxId AND i.ShopId=@shopId AND NOT s.IsDisabled
              AND d.Result IS NULL AND d.LeaseKey=@leaseKey AND d.LeaseUntilUtc>clock_timestamp()
              AND d.LeaseGeneration IS NOT DISTINCT FROM @generation
              AND (@generation IS NULL OR EXISTS (SELECT 1 FROM dbo.ShopSelfHosting h
                  WHERE h.ShopId=s.Id AND h.Generation=@generation FOR SHARE))
            """, new { shopId, generation, inboxId, leaseKey, result }, cancellationToken: ct)) == 1;
    }

    private static bool ValidChannelId(string? value) => value is { Length: > 0 and <= 120 } &&
        value == value.Trim() && !value.Any(char.IsControl);

    private sealed record StoredPosChannelEvent(long Id, byte[] PayloadHash);
    private sealed record LeasedPosChannelEvent(long Id, Guid ShopKey, string Channel, string Merchant, string EventId,
        string ChannelOrder, string? ChannelRefund, string Currency, decimal Amount, string Outcome);
}
