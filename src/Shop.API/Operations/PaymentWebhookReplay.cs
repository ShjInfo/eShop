using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class PaymentWebhookReplay
{
    internal static async Task<T?> ClaimAsync<T>(NpgsqlConnection db, NpgsqlTransaction tx,
        PaymentWebhookEnvelope? envelope, CancellationToken ct) where T : class
    {
        if (envelope is null) return null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (envelope.Timestamp < now - 300 || envelope.Timestamp > now + 300)
            throw new ShopOperationException("回调时间已超出有效期。", 401, "payment_timestamp_expired");
        await db.ExecuteAsync(Command("""
            DELETE FROM dbo.PaymentWebhookNonce WHERE ExpiresAt < clock_timestamp()
            """, null));
        var expires = DateTimeOffset.FromUnixTimeSeconds(envelope.Timestamp + 301);
        if (await db.ExecuteAsync(Command("""
            INSERT INTO dbo.PaymentWebhookNonce(Nonce,ExpiresAt) VALUES(@Nonce,@expires) ON CONFLICT DO NOTHING
            """, new { envelope.Nonce, expires })) == 0)
            throw new ShopOperationException("回调 nonce 已使用。", 409, "payment_nonce_replayed");

        if (await db.ExecuteAsync(Command("""
            INSERT INTO dbo.PaymentWebhookEvent(EventId,Fingerprint) VALUES(@EventId,@Fingerprint) ON CONFLICT DO NOTHING
            """, envelope)) == 1) return null;

        var existing = await db.QuerySingleAsync<StoredEvent>(Command("""
            SELECT Fingerprint,ResultJson::text AS Result FROM dbo.PaymentWebhookEvent WHERE EventId=@EventId
            """, envelope));
        if (!CryptographicOperations.FixedTimeEquals(existing.Fingerprint, envelope.Fingerprint))
            throw new ShopOperationException("回调事件标识已用于其他正文。", 409, "payment_event_conflict");
        return JsonSerializer.Deserialize<T>(existing.Result, ShopRefundSignature.Json)
            ?? throw new InvalidOperationException("Payment event result is missing.");

        CommandDefinition Command(string sql, object? args) => new(sql, args, tx, cancellationToken: ct);
    }

    internal static async Task SaveAsync<T>(NpgsqlConnection db, NpgsqlTransaction tx,
        PaymentWebhookEnvelope? envelope, T result, CancellationToken ct)
    {
        if (envelope is null) return;
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.PaymentWebhookEvent SET ResultJson=CAST(@json AS jsonb) WHERE EventId=@EventId
            """, new { envelope.EventId, json = JsonSerializer.Serialize(result, ShopRefundSignature.Json) },
            tx, cancellationToken: ct));
    }

    private sealed record StoredEvent(byte[] Fingerprint, string Result);
}
