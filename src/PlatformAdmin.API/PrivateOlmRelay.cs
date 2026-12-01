using System.Text.Json;

namespace eShop.PlatformAdmin.API;

internal sealed record PrivateOlmEvent(string Type, string Sender, JsonElement Content);
internal sealed record PrivateOlmReceive(PrivateOlmEvent? Event);

internal sealed class PrivateOlmRelay
{
    private readonly object _gate = new();
    private readonly Dictionary<(Guid, bool, string), TaskCompletionSource<PrivateOlmEvent>> _listeners = [];
    private readonly Dictionary<string,int> _accounts = [];

    public bool IsListening(Guid id, bool incoming, string? device)
    {
        lock (_gate)
            return device is not null && _listeners.TryGetValue((id, incoming, device), out var listener) &&
                !listener.Task.IsCompleted;
    }

    public bool Deliver(Guid id, bool incoming, string device, PrivateOlmEvent message)
    {
        lock (_gate)
            return _listeners.TryGetValue((id,incoming,device), out var listener) && listener.TrySetResult(message);
    }

    public async Task<PrivateOlmReceive> ReceiveAsync(Guid id, bool incoming, string device, string actor, CancellationToken ct)
    {
        var key = (id,incoming,device);
        var listener = new TaskCompletionSource<PrivateOlmEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_listeners.Count >= 256 || _accounts.GetValueOrDefault(actor) >= 4 || !_listeners.TryAdd(key, listener))
                throw new ShopRegistrationException("已有接收连接，请稍后重试。", 429);
            _accounts[actor] = _accounts.GetValueOrDefault(actor) + 1;
        }
        try { return new(await listener.Task.WaitAsync(TimeSpan.FromSeconds(6), ct)); }
        catch (TimeoutException) { return new(null); }
        finally
        {
            lock (_gate)
            {
                _listeners.Remove(key);
                if (--_accounts[actor] == 0) _accounts.Remove(actor);
            }
        }
    }

    public static void CheckEncrypted(JsonElement content, JsonElement own, JsonElement peer, string ownDevice, string peerDevice)
    {
        var senderKey = OlmJson.String(OlmJson.Get(own,"keys"), "curve25519:" + ownDevice);
        var recipientKey = OlmJson.String(OlmJson.Get(peer,"keys"), "curve25519:" + peerDevice);
        var ciphertext = OlmJson.Get(content, "ciphertext");
        var entry = OlmJson.Get(ciphertext, recipientKey!);
        var kind = OlmJson.Get(entry, "type");
        var messageId = OlmJson.Get(content,"org.matrix.msgid");
        if (content.EnumerateObject().Count() != (messageId.ValueKind == JsonValueKind.Undefined ? 3 : 4) ||
            (messageId.ValueKind != JsonValueKind.Undefined &&
                (messageId.ValueKind != JsonValueKind.String || messageId.GetString() is not {Length: > 0 and <= 128} value ||
                    value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '+' or '/' or '=')))) ||
            OlmJson.String(content, "algorithm") != "m.olm.v1.curve25519-aes-sha2" ||
            OlmJson.String(content, "sender_key") != senderKey ||
            ciphertext.ValueKind != JsonValueKind.Object || ciphertext.EnumerateObject().Count() != 1 ||
            entry.ValueKind != JsonValueKind.Object || entry.EnumerateObject().Count() != 2 ||
            !OlmJson.Base64(OlmJson.String(entry, "body"), 32, 22000) ||
            kind.ValueKind != JsonValueKind.Number || !kind.TryGetInt32(out var n) || n is not (0 or 1))
            throw OlmJson.Invalid();
    }

    public static void CheckVerification(string type, JsonElement content, string device)
    {
        var fields = type switch
        {
            "m.key.verification.request" => "from_device methods timestamp",
            "m.key.verification.ready" => "from_device methods",
            "m.key.verification.start" => "from_device method key_agreement_protocols hashes message_authentication_codes short_authentication_string",
            "m.key.verification.accept" => "method commitment key_agreement_protocol hash message_authentication_code short_authentication_string",
            "m.key.verification.key" => "key",
            "m.key.verification.mac" => "keys mac",
            "m.key.verification.done" => "",
            "m.key.verification.cancel" => "code reason",
            _ => throw OlmJson.Invalid()
        };
        var transaction = OlmJson.String(content, "transaction_id");
        if (transaction is null || transaction.Length > 128 ||
            transaction.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) ||
            content.GetRawText().Length > 3500 ||
            content.EnumerateObject().Any(p => p.Name != "transaction_id" && !fields.Split(' ').Contains(p.Name)) ||
            (fields.Contains("from_device", StringComparison.Ordinal) && OlmJson.String(content,"from_device") != device))
            throw OlmJson.Invalid();
    }
}
