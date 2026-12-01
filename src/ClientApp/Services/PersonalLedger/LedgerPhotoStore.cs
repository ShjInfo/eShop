using System.Security.Cryptography;

namespace eShop.ClientApp.Services.PersonalLedger;

public sealed record LedgerAttachment(string Hash, string Name, string ContentType, int Length)
{
    public const int MaxBytes = 4 * 1024 * 1024;
    public void Validate()
    {
        if (Hash is null || Hash.Length != 64 || !Hash.All(Uri.IsHexDigit) || Hash != Hash.ToUpperInvariant() ||
            string.IsNullOrWhiteSpace(Name) || Name.Length > 200 || ContentType is not ("image/jpeg" or "image/png") || Length is < 8 or > MaxBytes)
            throw new FormatException("凭据照片格式无效，每张最多 4 MB，仅支持 JPEG 或 PNG。");
    }
}
public sealed record LedgerPhoto(LedgerAttachment Attachment, byte[] Bytes)
{
    public void Validate()
    {
        Attachment.Validate();
        if (Bytes is null || Bytes.Length != Attachment.Length || Convert.ToHexString(SHA256.HashData(Bytes)) != Attachment.Hash ||
            LedgerPhotoStore.ContentType(Bytes) != Attachment.ContentType) throw new FormatException("凭据照片不完整或校验失败。");
    }
}

public sealed class LedgerPhotoStore(string directory)
{
    public static LedgerPhoto Prepare(byte[] bytes, string name)
    {
        var descriptor = new LedgerAttachment(Convert.ToHexString(SHA256.HashData(bytes)), Path.GetFileName(name), ContentType(bytes), bytes.Length);
        var photo = new LedgerPhoto(descriptor, bytes); photo.Validate(); return photo;
    }
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public static event Action<string> Changed;
    public string PathFor(string owner, LedgerAttachment attachment)
    {
        attachment.Validate();
        return Path.Combine(directory, LedgerEntry.Key("photo-owner", owner), attachment.Hash + (attachment.ContentType == "image/png" ? ".png" : ".jpg"));
    }
    public bool Exists(string owner, LedgerAttachment attachment) => File.Exists(PathFor(owner, attachment));
    public static string ContentType(byte[] bytes) => bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
        ? "image/png" : bytes.Length >= 3 && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255 ? "image/jpeg" : throw new FormatException("请选择 JPEG 或 PNG 凭据照片。");
    public async Task<LedgerAttachment> AddAsync(string owner, Stream stream, string name)
    {
        using var output = new MemoryStream(); byte[] buffer = new byte[81920]; int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            if (output.Length + read > LedgerAttachment.MaxBytes) throw new FormatException("每张凭据照片最多 4 MB，请裁剪或压缩后重选。");
            output.Write(buffer, 0, read);
        }
        var photo = Prepare(output.ToArray(), name);
        await SaveAsync(owner, photo); return photo.Attachment;
    }
    public async Task SaveAsync(string owner, LedgerPhoto photo)
    {
        photo.Validate();
        await Gate.WaitAsync();
        try
        {
            var path = PathFor(owner, photo.Attachment); Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path) && Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))) == photo.Attachment.Hash) return;
            await File.WriteAllBytesAsync(path + ".tmp", photo.Bytes); File.Move(path + ".tmp", path, true);
        }
        finally { Gate.Release(); }
        Changed?.Invoke(owner);
    }
    public async Task<LedgerPhoto> ReadAsync(string owner, LedgerAttachment attachment)
    {
        var photo = new LedgerPhoto(attachment, await File.ReadAllBytesAsync(PathFor(owner, attachment)));
        photo.Validate(); return photo;
    }
}
