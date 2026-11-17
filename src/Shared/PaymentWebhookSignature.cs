using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace eShop.Shop.API;

public sealed record PaymentWebhookEnvelope(Guid EventId, string Nonce, long Timestamp, byte[] Fingerprint);

public static class PaymentWebhookSignature
{
    public const string Signature = "X-Payment-Signature";
    public const string Timestamp = "X-Payment-Timestamp";
    public const string Nonce = "X-Payment-Nonce";
    public const string EventId = "X-Payment-Event-Id";

    public static byte[] Sign(string secret, string timestamp, string nonce, ReadOnlySpan<byte> body)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));
        hmac.AppendData(Encoding.UTF8.GetBytes(timestamp + nonce));
        hmac.AppendData(body);
        return hmac.GetHashAndReset();
    }

    internal static bool TryRead(HttpRequest request, string secret, ReadOnlySpan<byte> body,
        bool required, out PaymentWebhookEnvelope? envelope)
    {
        envelope = null;
        var headers = request.Headers;
        var present = headers.ContainsKey(Signature) || headers.ContainsKey(Timestamp) ||
            headers.ContainsKey(Nonce) || headers.ContainsKey(EventId);
        if (!present) return !required;

        var timestamp = Single(Timestamp);
        var nonce = Single(Nonce);
        var signature = Single(Signature);
        if (timestamp is null || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            nonce is not { Length: 32 } || !nonce.All(char.IsAsciiHexDigit) ||
            signature is not { Length: 64 } || !signature.All(char.IsAsciiHexDigit) ||
            !Guid.TryParseExact(Single(EventId), "D", out var eventId) || eventId == Guid.Empty)
            return false;

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (seconds < now - 300 || seconds > now + 300 ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(signature), Sign(secret, timestamp, nonce, body)))
            return false;

        try
        {
            var reader = new Utf8JsonReader(body);
            using var json = JsonDocument.ParseValue(ref reader);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("eventId", out var id) || id.ValueKind != JsonValueKind.String ||
                !id.TryGetGuid(out var bodyId) || eventId != bodyId) return false;
        }
        catch (JsonException) { return false; }

        var fingerprint = SHA256.HashData(body);
        envelope = new(eventId, nonce.ToUpperInvariant(), seconds, fingerprint);
        return true;

        string? Single(string name) => headers.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;
    }
}
