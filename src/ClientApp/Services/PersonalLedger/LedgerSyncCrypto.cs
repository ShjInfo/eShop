using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace eShop.ClientApp.Services.PersonalLedger;

public static class LedgerSyncCrypto
{
    public const int MaxPacketBytes = 8 * 1024 * 1024;
    private static readonly byte[] Header = Encoding.ASCII.GetBytes("ESHL1");
    public static string CreatePairingKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
    public static byte[] Key(string pairingKey, string account)
    {
        var normalized = pairingKey?.Replace("-", "").Replace(" ", "").Trim().ToUpperInvariant() ?? "";
        if (normalized.Length != 40 || !normalized.All(Uri.IsHexDigit)) throw new FormatException("请输入另一台设备提供的 40 位同步口令。");
        return HMACSHA256.HashData(Convert.FromHexString(normalized), Encoding.UTF8.GetBytes("eshop-ledger-key-v1:" + account));
    }
    public static string Room(byte[] key) => Convert.ToHexString(HMACSHA256.HashData(key, "eshop-ledger-room-v1"u8.ToArray()));
    public static bool IsPhoto(byte[] packet) => packet.Length >= 65 && packet.AsSpan(0, 5).SequenceEqual("ESHA1"u8);
    public static byte[] EncryptPhoto(LedgerPhoto photo, byte[] key)
    {
        photo.Validate();
        using var output = new MemoryStream();
        using (var zip = new BrotliStream(output, CompressionLevel.Fastest, true)) JsonSerializer.Serialize(zip, photo);
        var plain = output.ToArray();
        if (plain.Length + 65 > MaxPacketBytes) throw new FormatException("凭据同步包超过大小限制。");
        var packet = new byte[65 + plain.Length];
        "ESHA1"u8.CopyTo(packet);
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("photo:" + photo.Attachment.Hash)).CopyTo(packet, 5);
        RandomNumberGenerator.Fill(packet.AsSpan(37, 12));
        using var cipher = new AesGcm(key, 16);
        cipher.Encrypt(packet.AsSpan(37, 12), plain, packet.AsSpan(65), packet.AsSpan(49, 16), packet.AsSpan(0, 37));
        return packet;
    }
    public static LedgerPhoto DecryptPhoto(byte[] packet, byte[] key)
    {
        if (!IsPhoto(packet) || packet.Length > MaxPacketBytes) throw new FormatException("凭据同步包格式错误。");
        var plain = new byte[packet.Length - 65];
        using var cipher = new AesGcm(key, 16);
        cipher.Decrypt(packet.AsSpan(37, 12), packet.AsSpan(65), packet.AsSpan(49, 16), plain, packet.AsSpan(0, 37));
        using var zip = new BrotliStream(new MemoryStream(plain), CompressionMode.Decompress);
        using var output = new MemoryStream(); var buffer = new byte[81920]; int read;
        while ((read = zip.Read(buffer)) > 0)
        {
            if (output.Length + read > 6 * 1024 * 1024) throw new FormatException("凭据同步包解压后过大。");
            output.Write(buffer, 0, read);
        }
        var photo = JsonSerializer.Deserialize<LedgerPhoto>(output.ToArray()) ?? throw new FormatException("凭据同步包为空。");
        photo.Validate();
        if (!packet.AsSpan(5, 32).SequenceEqual(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("photo:" + photo.Attachment.Hash))))
            throw new FormatException("凭据同步包编号不匹配。");
        return photo;
    }
    public static byte[] Encrypt(LedgerSyncState state, byte[] key)
    {
        state.Validate();
        using var compressed = new MemoryStream();
        using (var zip = new BrotliStream(compressed, CompressionLevel.Fastest, true)) JsonSerializer.Serialize(zip, state);
        byte[] plain = compressed.ToArray();
        if (plain.Length + 33 > MaxPacketBytes) throw new FormatException("账本同步数据超过 8 MB，请减少过大的备注后重试。");
        byte[] packet = new byte[Header.Length + 12 + 16 + plain.Length];
        Header.CopyTo(packet, 0);
        RandomNumberGenerator.Fill(packet.AsSpan(Header.Length, 12));
        using var cipher = new AesGcm(key, 16);
        cipher.Encrypt(packet.AsSpan(5, 12), plain, packet.AsSpan(33), packet.AsSpan(17, 16), Header);
        return packet;
    }
    public static LedgerSyncState Decrypt(byte[] packet, byte[] key)
    {
        if (packet.Length is < 33 or > MaxPacketBytes || !packet.AsSpan(0, 5).SequenceEqual(Header)) throw new FormatException("同步数据格式无效。");
        byte[] plain = new byte[packet.Length - 33];
        using var cipher = new AesGcm(key, 16);
        cipher.Decrypt(packet.AsSpan(5, 12), packet.AsSpan(33), packet.AsSpan(17, 16), plain, Header);
        using var zip = new BrotliStream(new MemoryStream(plain), CompressionMode.Decompress);
        using var output = new MemoryStream();
        byte[] buffer = new byte[81920]; int read;
        while ((read = zip.Read(buffer)) > 0)
        {
            if (output.Length + read > 64 * 1024 * 1024) throw new FormatException("同步数据解压后超过上限。");
            output.Write(buffer, 0, read);
        }
        var state = JsonSerializer.Deserialize<LedgerSyncState>(output.ToArray()) ?? throw new FormatException("同步数据为空。");
        state.Validate(); return state;
    }
}
