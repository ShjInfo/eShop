using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace eShop.ClientApp.Services.PersonalLedger;

public sealed record LedgerBackupManifest(int Format, string OwnerHash, DateTime CreatedUtc, LedgerCategorySettings Categories);
public sealed record LedgerBackupPreview(LedgerBackupManifest Manifest, LedgerSyncState State, LedgerPhoto[] Photos)
{
    public int Entries => LedgerRefunds.Visible(State.Records).Length;
    public int Deleted => State.Records.GroupBy(x => x.Id).Count(x => x.All(y => y.Entry is null));
    public int Conflicts => State.Records.GroupBy(x => x.Id).Count(x => x.Select(y => y.Entry).Distinct().Count() > 1);
}

public static class LedgerBackup
{
    public const int MaxBytes = 128 * 1024 * 1024;
    private const int HeaderSize = 6 + 16 + 12 + 16;
    private static ReadOnlySpan<byte> Magic => "ESHLB1"u8;
    private sealed class LimitedWriteStream(Stream inner, int limit) : Stream
    {
        private long _written;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;
        public override long Position { get => _written; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        { if (_written + buffer.Length > limit) throw new FormatException("备份流水元数据超过32 MiB上限。"); inner.Write(buffer); _written += buffer.Length; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
    private static LedgerAttachment[] Descriptors(LedgerSyncState state)
    {
        var groups = state.Records.Where(x => x.Entry is not null).SelectMany(x => x.Entry.Attachments).GroupBy(x => x.Hash).ToArray();
        if (groups.Any(x => x.Select(y => (y.ContentType, y.Length)).Distinct().Count() != 1)) throw new FormatException("相同凭据的描述不一致，请先核对同步数据。");
        return groups.Select(x => x.First()).ToArray();
    }
    private static void Password(string password)
    {
        if (password is null || password.Length is < 10 or > 128) throw new FormatException("备份密码须为10至128个字符，请使用独立的长密码并妥善保管。");
    }
    public static async Task<byte[]> CreateAsync(string owner, string password, LedgerStore store, LedgerPhotoStore photos, LedgerCategorySettings categories)
    {
        Password(password); categories.Validate();
        var snapshot = await store.SnapshotAsync(owner); snapshot.Validate();
        var descriptors = Descriptors(snapshot);
        if (descriptors.Sum(x => (long)x.Length) > 96L * 1024 * 1024) throw new FormatException("本机凭据总量超过首版备份的96 MiB上限，请先妥善另存凭据；本次未生成不完整备份。");
        using var archive = new MemoryStream();
        try
        {
            using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, true))
            {
                void Json(string name, object value)
                { using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open(); using var limited = new LimitedWriteStream(entry, name == "manifest.json" ? 128 * 1024 : 32 * 1024 * 1024); JsonSerializer.Serialize(limited, value, value.GetType()); }
                Json("manifest.json", new LedgerBackupManifest(1, LedgerEntry.Key("backup-owner-v1", owner), DateTime.UtcNow, categories));
                Json("snapshot.json", snapshot);
                foreach (var descriptor in descriptors)
                {
                    if (!photos.Exists(owner, descriptor)) throw new FormatException("有凭据尚未同步到本机，请先补齐图片再创建完整备份。");
                    var photo = await photos.ReadAsync(owner, descriptor);
                    using var entry = zip.CreateEntry("photos/" + descriptor.Hash, CompressionLevel.NoCompression).Open();
                    await entry.WriteAsync(photo.Bytes);
                    if (archive.Length > MaxBytes - HeaderSize) throw new FormatException("备份超过128 MiB上限，本次未生成不完整备份。");
                }
            }
            if (archive.Length > MaxBytes - HeaderSize) throw new FormatException("备份超过128 MiB上限。");
            var plain = archive.GetBuffer().AsSpan(0, checked((int)archive.Length));
            var result = new byte[HeaderSize + plain.Length]; Magic.CopyTo(result);
            RandomNumberGenerator.Fill(result.AsSpan(6, 16)); RandomNumberGenerator.Fill(result.AsSpan(22, 12));
            var key = Rfc2898DeriveBytes.Pbkdf2(password, result.AsSpan(6, 16), 600000, HashAlgorithmName.SHA256, 32);
            try
            {
                using var cipher = new AesGcm(key, 16);
                cipher.Encrypt(result.AsSpan(22, 12), plain, result.AsSpan(HeaderSize), result.AsSpan(34, 16), result.AsSpan(0, 34));
                return result;
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        finally { CryptographicOperations.ZeroMemory(archive.GetBuffer()); }
    }

    public static LedgerBackupPreview Open(string owner, string password, byte[] encrypted)
    {
        Password(password);
        if (encrypted is null || encrypted.Length < HeaderSize || encrypted.Length > MaxBytes || !encrypted.AsSpan(0, 6).SequenceEqual(Magic))
            throw new FormatException("请选择受支持的完整加密备份（.eshlb，最大128 MiB）。");
        var key = Rfc2898DeriveBytes.Pbkdf2(password, encrypted.AsSpan(6, 16), 600000, HashAlgorithmName.SHA256, 32);
        var plain = new byte[encrypted.Length - HeaderSize];
        try
        {
            using var cipher = new AesGcm(key, 16);
            try { cipher.Decrypt(encrypted.AsSpan(22, 12), encrypted.AsSpan(HeaderSize), encrypted.AsSpan(34, 16), plain, encrypted.AsSpan(0, 34)); }
            catch (CryptographicException) { throw new FormatException("密码不正确或备份已损坏，原账本未更改。"); }
            using var input = new MemoryStream(plain, false); using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            if (zip.Entries.Count > 100002 || zip.Entries.Select(x => x.FullName).Distinct(StringComparer.Ordinal).Count() != zip.Entries.Count ||
                zip.Entries.Sum(x => x.Length) > MaxBytes) throw new FormatException("备份目录重复或解压数据超过上限。");
            byte[] Read(string name, int limit)
            {
                var entry = zip.GetEntry(name) ?? throw new FormatException("备份缺少必要内容：" + name);
                if (entry.Length > limit) throw new FormatException("备份内容超过大小上限。");
                using var stream = entry.Open(); using var bytes = new MemoryStream(); var block = new byte[81920]; int count;
                while ((count = stream.Read(block)) > 0)
                { if (bytes.Length + count > limit) throw new FormatException("备份内容超过大小上限。"); bytes.Write(block, 0, count); }
                return bytes.ToArray();
            }
            var manifest = JsonSerializer.Deserialize<LedgerBackupManifest>(Read("manifest.json", 128 * 1024)) ?? throw new FormatException("备份清单无效。");
            if (manifest.Format != 1 || manifest.OwnerHash != LedgerEntry.Key("backup-owner-v1", owner) || manifest.CreatedUtc == default || manifest.Categories is null)
                throw new FormatException("备份版本不支持，或不属于当前账号与后端环境。");
            manifest.Categories.Validate();
            var state = JsonSerializer.Deserialize<LedgerSyncState>(Read("snapshot.json", 32 * 1024 * 1024)) ?? throw new FormatException("备份流水无效。"); state.Validate();
            var descriptors = Descriptors(state);
            if (zip.Entries.Count != descriptors.Length + 2) throw new FormatException("备份包含未声明的文件。");
            var photos = descriptors.Select(x => new LedgerPhoto(x, Read("photos/" + x.Hash, LedgerAttachment.MaxBytes))).ToArray();
            foreach (var photo in photos) photo.Validate();
            return new(manifest, state, photos);
        }
        catch (InvalidDataException) { throw new FormatException("备份内容损坏或格式无效，原账本未更改。"); }
        catch (JsonException) { throw new FormatException("备份内容损坏或格式无效，原账本未更改。"); }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }

    public static async Task<LedgerMergeResult> RestoreAsync(string owner, LedgerBackupPreview backup, LedgerStore store, LedgerPhotoStore photos)
    {
        if (backup.Manifest.OwnerHash != LedgerEntry.Key("backup-owner-v1", owner)) throw new FormatException("备份不属于当前账号与后端环境。");
        backup.State.Validate();
        backup.Manifest.Categories.Validate();
        var expected = Descriptors(backup.State);
        if (expected.Length != backup.Photos.Length || expected.Any(x => !backup.Photos.Any(y => y.Attachment.Hash == x.Hash && y.Attachment.Length == x.Length && y.Attachment.ContentType == x.ContentType)))
            throw new FormatException("备份凭据不完整，未合并流水。");
        foreach (var photo in backup.Photos) { photo.Validate(); await photos.SaveAsync(owner, photo); }
        return await store.MergeAsync(owner, backup.State);
    }
}
