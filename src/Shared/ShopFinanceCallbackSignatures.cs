using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace eShop.Shop.API;

public static class ShopRefundSignature
{
    public const string TimestampHeader = "X-Refund-Timestamp";
    public const string SignatureHeader = "X-Refund-Signature";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int BodyLimit = 4096;

    public static byte[] Sign(string secret, string timestamp, string path, ReadOnlySpan<byte> body) =>
        SignPayload("shop-refund-v1", secret, timestamp, path, body);

    internal static byte[] SignPayload(string domain, string secret, string timestamp, string path, ReadOnlySpan<byte> body)
    {
        using var hash = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));
        hash.AppendData(Encoding.UTF8.GetBytes(domain + "\n" + timestamp + "\n" + path + "\n"));
        hash.AppendData(body);
        return hash.GetHashAndReset();
    }

    public static Task<(bool Trusted, ShopRefundConfirmation? Confirmation)> ReadAsync(HttpRequest request,
        string? secret, CancellationToken ct) => ReadPayloadAsync<ShopRefundConfirmation>(
            request, secret, "shop-refund-v1", TimestampHeader, SignatureHeader, ct);

    internal static async Task<(bool Trusted, T? Confirmation)> ReadPayloadAsync<T>(HttpRequest request,
        string? secret, string domain, string timestampHeader, string signatureHeader, CancellationToken ct) where T : class
    {
        var (trusted, confirmation, _) = await ReadCallbackAsync<T>(request, secret, domain, timestampHeader,
            signatureHeader, ct);
        return (trusted, confirmation);
    }

    internal static async Task<(bool Trusted, T? Confirmation, PaymentWebhookEnvelope? Envelope)> ReadCallbackAsync<T>(
        HttpRequest request, string? secret, string domain, string timestampHeader, string signatureHeader,
        CancellationToken ct, bool useEnvelope = false, bool requireEnvelope = false) where T : class
    {
        if (secret is not { Length: >= 32 }
            || !request.Headers.TryGetValue(timestampHeader, out var timestamps) || timestamps.Count != 1
            || !request.Headers.TryGetValue(signatureHeader, out var signatures) || signatures.Count != 1
            || !long.TryParse(timestamps[0], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds < DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 300
            || seconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300
            || signatures[0] is not { Length: 64 } hex || request.ContentLength > BodyLimit)
            return (false, null, null);
        byte[] signature;
        try { signature = Convert.FromHexString(hex); }
        catch (FormatException) { return (false, null, null); }
        var bytes = new byte[BodyLimit + 1];
        var length = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, ct);
        if (length > BodyLimit || !CryptographicOperations.FixedTimeEquals(signature,
                SignPayload(domain, secret, timestamps[0]!, request.Path.Value!, bytes.AsSpan(0, length))))
            return (false, null, null);
        PaymentWebhookEnvelope? envelope = null;
        if (useEnvelope && !PaymentWebhookSignature.TryRead(request, secret, bytes.AsSpan(0, length),
                requireEnvelope, out envelope))
            return (false, null, null);
        try { return (true, JsonSerializer.Deserialize<T>(bytes.AsSpan(0, length), Json), envelope); }
        catch (JsonException) { return (true, null, null); }
    }
}

public static class ShopSettlementSignature
{
    public const string TimestampHeader = "X-Settlement-Timestamp";
    public const string SignatureHeader = "X-Settlement-Signature";
    private const string Domain = "shop-settlement-v1";

    public static byte[] Sign(string secret, string timestamp, string path, ReadOnlySpan<byte> body) =>
        ShopRefundSignature.SignPayload(Domain, secret, timestamp, path, body);

    internal static Task<(bool Trusted, ShopSettlementPush? Confirmation)> ReadAsync(HttpRequest request, string? secret,
        CancellationToken ct) => ShopRefundSignature.ReadPayloadAsync<ShopSettlementPush>(request,
            secret, Domain, TimestampHeader, SignatureHeader, ct);
}
