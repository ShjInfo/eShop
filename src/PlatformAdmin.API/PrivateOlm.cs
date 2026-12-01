using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    internal sealed record OlmDevice(string DeviceId, JsonElement DeviceKeys, bool Verified, int KeyCount);
    internal sealed record OlmContact(Guid Id, bool Incoming, OlmDevice? Own, OlmDevice? Peer)
    {
        public string OwnUser => MatrixUser(Id, Incoming);
        public string PeerUser => MatrixUser(Id, !Incoming);
        private static string MatrixUser(Guid id, bool incoming) =>
            $"@{(incoming ? 'b' : 'a')}{id:N}:private.jieshanghui.invalid";
    }

    private sealed record OlmDeviceRow(bool Incoming, string DeviceId, string DeviceKeys, string OneTimeKeys, string PublishedKeyIds, bool Verified)
    {
        public OlmDevice ToDevice() => new(DeviceId, OlmJson.Parse(DeviceKeys), Verified, OlmJson.Parse(OneTimeKeys).EnumerateObject().Count());
    }

    private static async Task<OlmDeviceRow[]> ReadOlmDevicesAsync(NpgsqlConnection db, NpgsqlTransaction? tx, Guid id, CancellationToken ct)
    {
        var rows = await db.QueryAsync<OlmDeviceRow>(new CommandDefinition("""
            SELECT Incoming,DeviceId,DeviceKeys::text,OneTimeKeys::text,PublishedKeyIds::text,Verified
            FROM dbo.PlatformContactOlmDevice WHERE ContactId=@id
            """, new {id}, tx, cancellationToken: ct));
        return rows.ToArray();
    }

    internal async Task<OlmContact> OlmStateAsync(Guid id, string actor, Guid person, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        var contact = await RequireAcceptedContactAsync(db, null, id, actor, person, ct);
        var incoming = contact.Recipient == actor;
        var rows = await ReadOlmDevicesAsync(db, null, id, ct);
        return new(id, incoming, rows.SingleOrDefault(x => x.Incoming == incoming)?.ToDevice(),
            rows.SingleOrDefault(x => x.Incoming != incoming)?.ToDevice());
    }

    internal async Task<OlmContact> UploadOlmKeysAsync(Guid id, string actor, Guid person, string device, JsonElement upload, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var contact = await RequireAcceptedContactAsync(db, tx, id, actor, person, ct);
        var incoming = contact.Recipient == actor;
        await LockApplicationAsync(db, tx, "private-olm:" + id, ct);
        var rows = await ReadOlmDevicesAsync(db, tx, id, ct);
        var own = rows.SingleOrDefault(x => x.Incoming == incoming);
        var state = new OlmContact(id, incoming, own?.ToDevice(), rows.SingleOrDefault(x => x.Incoming != incoming)?.ToDevice());
        if (own is not null && device != own.DeviceId) throw OlmJson.DifferentDevice();
        var deviceKeys = OlmJson.Get(upload, "device_keys");
        if (own is null || deviceKeys.ValueKind != JsonValueKind.Undefined)
            OlmJson.CheckDeviceKeys(deviceKeys, state.OwnUser, device);
        if (own is not null && deviceKeys.ValueKind != JsonValueKind.Undefined &&
            !JsonElement.DeepEquals(OlmJson.Parse(own.DeviceKeys), deviceKeys))
            throw OlmJson.DifferentDevice();

        var keys = own is null ? new Dictionary<string,JsonElement>() :
            OlmJson.Parse(own.OneTimeKeys).EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
        var published = own is null ? new HashSet<string>(StringComparer.Ordinal) :
            OlmJson.Parse(own.PublishedKeyIds).EnumerateObject().Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var oneTime = OlmJson.Get(upload, "one_time_keys");
        if (oneTime.ValueKind != JsonValueKind.Undefined)
        {
            foreach (var key in OlmJson.CheckOneTimeKeys(oneTime, state.OwnUser, device))
                if (published.Add(key.Name)) keys.Add(key.Name, key.Value);
        }
        if (keys.Count > 100 || published.Count > 50_000)
            throw new ShopRegistrationException("设备的预密钥数量超出上限。", 409);
        var deviceJson = own?.DeviceKeys ?? deviceKeys.GetRawText();
        var keyJson = JsonSerializer.Serialize(keys);
        var publishedJson = JsonSerializer.Serialize(published.ToDictionary(x => x, _ => true));
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.PlatformContactOlmDevice(ContactId,Incoming,DeviceId,DeviceKeys,OneTimeKeys,PublishedKeyIds)
            VALUES(@id,@incoming,@device,CAST(@deviceJson AS jsonb),CAST(@keyJson AS jsonb),CAST(@publishedJson AS jsonb))
            ON CONFLICT(ContactId,Incoming) DO UPDATE SET OneTimeKeys=EXCLUDED.OneTimeKeys,PublishedKeyIds=EXCLUDED.PublishedKeyIds
            """, new {id, incoming, device, deviceJson, keyJson, publishedJson}, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return state with {Own = new(device, OlmJson.Parse(deviceJson), own?.Verified == true, keys.Count)};
    }

    internal async Task<JsonElement> ClaimOlmKeyAsync(Guid id, string actor, Guid person, string device, string? peerDevice, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var contact = await RequireAcceptedContactAsync(db, tx, id, actor, person, ct);
        var incoming = contact.Recipient == actor;
        await LockApplicationAsync(db, tx, "private-olm:" + id, ct);
        var rows = await ReadOlmDevicesAsync(db, tx, id, ct);
        var own = rows.SingleOrDefault(x => x.Incoming == incoming);
        var peer = rows.SingleOrDefault(x => x.Incoming != incoming);
        if (own?.DeviceId != device || peer is null || peer.DeviceId != peerDevice) throw OlmJson.DifferentDevice();
        if (!own.Verified || !peer.Verified) throw OlmJson.Unverified();
        var keys = OlmJson.Parse(peer.OneTimeKeys).EnumerateObject().ToArray();
        if (keys.Length == 0) throw new ShopRegistrationException("等待对方设备补充预密钥。", 409);
        var first = keys[0];
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.PlatformContactOlmDevice SET OneTimeKeys=OneTimeKeys-@key
            WHERE ContactId=@id AND Incoming<>@incoming
            """, new {id, incoming, key = first.Name}, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return JsonSerializer.SerializeToElement(new Dictionary<string,JsonElement> { [first.Name] = first.Value });
    }

    internal async Task MarkOlmVerifiedAsync(Guid id, string actor, Guid person, string device, string? peerDevice, CancellationToken ct)
    {
        var state = await OlmStateAsync(id, actor, person, ct);
        if (state.Own?.DeviceId != device || state.Peer is null || state.Peer.DeviceId != peerDevice) throw OlmJson.DifferentDevice();
        await using var db = new NpgsqlConnection(_connectionString);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.PlatformContactOlmDevice SET Verified=true
            WHERE ContactId=@id AND Incoming=@Incoming AND DeviceId=@device
            """, new {id, state.Incoming, device}, cancellationToken: ct));
    }
}

internal static class OlmJson
{
    public static JsonElement Parse(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    public static JsonElement Get(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    public static string? String(JsonElement element, string name) =>
        Get(element, name) is {ValueKind: JsonValueKind.String} property ? property.GetString() : null;

    public static ShopRegistrationException DifferentDevice() => new("当前联系人已绑定其它设备，请使用原配对设备。", 409);
    public static ShopRegistrationException Unverified() => new("双方核对配对码后才可聊天。", 409);
    public static ShopRegistrationException Invalid() => new("Matrix 消息或公钥格式无效。", 400);
    public static bool Base64(string? value, int min, int max) =>
        value is not null && value.Length >= min && value.Length <= max &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=');

    public static bool ValidDevice(string? device) =>
        device is {Length: 32} && device.All(char.IsAsciiHexDigit);

    private static bool Signed(JsonElement value, string user, string device)
    {
        var signatures = Get(value, "signatures");
        var byUser = Get(signatures, user);
        return signatures.ValueKind == JsonValueKind.Object && signatures.EnumerateObject().Count() == 1 &&
            byUser.ValueKind == JsonValueKind.Object && byUser.EnumerateObject().Count() == 1 &&
            Base64(String(byUser, "ed25519:" + device), 86, 88);
    }

    public static void CheckDeviceKeys(JsonElement value, string user, string device)
    {
        var keys = Get(value, "keys");
        var algorithms = Get(value, "algorithms");
        if (String(value, "device_id") != device || String(value, "user_id") != user ||
            value.EnumerateObject().Count() != 5 || keys.ValueKind != JsonValueKind.Object ||
            keys.EnumerateObject().Count() != 2 || !Base64(String(keys, "curve25519:" + device), 43, 44) ||
            !Base64(String(keys, "ed25519:" + device), 43, 44) || !Signed(value, user, device) ||
            algorithms.ValueKind != JsonValueKind.Array || algorithms.GetArrayLength() is < 1 or > 2 ||
            algorithms.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String ||
                x.GetString() is not ("m.olm.v1.curve25519-aes-sha2" or "m.megolm.v1.aes-sha2"))) throw Invalid();
    }

    public static JsonProperty[] CheckOneTimeKeys(JsonElement value, string user, string device)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        var keys = value.EnumerateObject().ToArray();
        if (keys.Length > 100 || keys.Any(k => !k.Name.StartsWith("signed_curve25519:", StringComparison.Ordinal) ||
            !Base64(k.Name["signed_curve25519:".Length..], 1, 24) ||
            !Base64(String(k.Value, "key"), 43, 44) || !Signed(k.Value, user, device) ||
            k.Value.EnumerateObject().Count() != 2)) throw Invalid();
        return keys;
    }
}
