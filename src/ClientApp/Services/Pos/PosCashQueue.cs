#nullable enable
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Pos;

internal sealed record PosCashEntry(PosSaleInput Sale, string IdempotencyKey, long TerminalId, DateTimeOffset CreatedAt,
    int Attempts = 0, DateTimeOffset? LastAttempt = null, DateTimeOffset? RetryAt = null,
    string? LastError = null, bool Review = false);

internal sealed record PosCashFile(byte[] Payload, string Sha256);
internal sealed record PosCashItem(string Path, PosCashEntry? Entry)
{
    internal bool NeedsReview => Entry?.Review ?? true;
}

internal sealed class PosCashQueue(string root)
{
    // Status writes replace the same file atomically. Only one sender can act on a local item at a time.
    private static readonly SemaphoreSlim Files = new(1, 1);
    internal static readonly SemaphoreSlim Sender = new(1, 1);

    private string DirectoryFor(PosSaleScope scope, bool direct) =>
        Path.Combine(root, direct ? "direct" : "hosted", scope.ShopId.ToString(CultureInfo.InvariantCulture), scope.Cashier.ToString("N"));

    private string TerminalDirectory(PosSaleScope scope, bool direct, long terminal) =>
        Path.Combine(DirectoryFor(scope, direct), terminal.ToString(CultureInfo.InvariantCulture));

    internal async Task<PosCashItem> StoreAsync(PosSaleInput sale, bool direct, CancellationToken ct)
    {
        if (sale.Scope is not { ShopId: > 0 } scope || scope.Cashier == Guid.Empty || sale.SaleKey == Guid.Empty ||
            sale.ShiftId <= 0 || sale.TerminalId is not > 0 || sale.TerminalKey is null || sale.TerminalKey == Guid.Empty ||
            sale.Tender is not { Provider: "Manual", Method: "Cash" })
            throw new InvalidOperationException("现金单必须绑定店铺、终端、班次和收银员。");

        var entry = new PosCashEntry(sale, sale.SaleKey.ToString("N"), sale.TerminalId.Value, DateTimeOffset.UtcNow);
        var path = Path.Combine(TerminalDirectory(scope, direct, entry.TerminalId), entry.IdempotencyKey + ".cash");
        await Files.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path))
            {
                try
                {
                    // A sale is eligible to send only after the durable temp file is renamed into the live queue.
                    await WriteAsync(path, entry, ct, overwrite: false);
                    return new(path, entry);
                }
                catch (IOException) when (File.Exists(path)) { }
            }

            var previous = await DecodeAsync(path, scope, entry.TerminalId, ct);
            if (!JsonSerializer.SerializeToUtf8Bytes(previous.Sale, PosQueueJson.Default.PosSaleInput).AsSpan()
                .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(sale, PosQueueJson.Default.PosSaleInput)))
                throw new IOException("该销售键已用于另一张现金单。");
            return new(path, previous);
        }
        finally { Files.Release(); }
    }

    internal async Task<IReadOnlyList<PosCashItem>> ReadAsync(PosSaleScope scope, bool direct, long terminal, CancellationToken ct)
    {
        var items = new List<PosCashItem>();
        await Files.WaitAsync(ct);
        try
        {
            var directory = TerminalDirectory(scope, direct, terminal);
            foreach (var path in Enumerate(directory, "*.cash"))
            {
                if (await ReadItemAsync(path, scope, terminal, ct) is { } item)
                    items.Add(item);
            }

            // B7/F4 files lack terminal metadata. Keep their original wire payload and shift.
            foreach (var path in Enumerate(DirectoryFor(scope, direct), "*").Where(path =>
                Path.GetExtension(path) is ".json" or ".review" or ".cash"))
            {
                if (await ReadItemAsync(path, scope, 0, ct) is { } item)
                    items.Add(item);
            }

            // If interrupted while upgrading a legacy file, the committed envelope wins.
            return items.GroupBy(row => Path.Combine(Path.GetDirectoryName(row.Path)!, Path.GetFileNameWithoutExtension(row.Path)),
                    StringComparer.OrdinalIgnoreCase)
                .Select(group => group.FirstOrDefault(row => Path.GetExtension(row.Path) == ".cash") ?? group.First())
                .OrderBy(row => row.Entry?.CreatedAt).ToArray();
        }
        finally { Files.Release(); }
    }

    internal static async Task<PosCashItem?> ReadItemAsync(string path, PosSaleScope scope, long terminal, CancellationToken ct)
    {
        try
        {
            if (Path.GetExtension(path) == ".cash")
                return new(path, await DecodeAsync(path, scope, terminal, ct));
            if (File.Exists(Path.ChangeExtension(path, ".cash"))) return null;

            var sale = await ReadJsonAsync(path, PosQueueJson.Default.PosSaleInput, ct);
            if (sale is null || sale.Scope != scope || sale.SaleKey.ToString("N") != Path.GetFileNameWithoutExtension(path))
                throw new InvalidDataException("旧版现金单归属不一致。");
            var review = Path.GetExtension(path) == ".review";
            return new(path, new(sale, sale.SaleKey.ToString("N"), 0, File.GetCreationTimeUtc(path),
                LastError: review ? "旧版库存冲突" : null, Review: review));
        }
        catch (FileNotFoundException) { return null; }
        catch (Exception error) when (error is JsonException or InvalidDataException) { return new(path, null); }
    }

    internal async Task RecordFailureAsync(PosCashItem item, bool permanent, string error, DateTimeOffset now, CancellationToken ct)
    {
        var previous = item.Entry!;
        var attempts = Math.Min(previous.Attempts + 1, 9);
        var seconds = Math.Min(300, 1 << attempts);
        var next = previous with { Attempts = attempts, LastAttempt = now, RetryAt = permanent ? null : now.AddSeconds(seconds),
            LastError = error, Review = permanent || previous.Review };
        await Files.WaitAsync(ct);
        try
        {
            var target = Path.ChangeExtension(item.Path, ".cash");
            await WriteAsync(target, next, ct);
            if (target != item.Path) File.Delete(item.Path);
        }
        finally { Files.Release(); }
    }

    internal async Task ResolveAsync(PosCashItem item, bool archive, CancellationToken ct)
    {
        await Files.WaitAsync(ct);
        try
        {
            // Remove any older legacy copy first so that a crash cannot resurrect it.
            if (Path.GetExtension(item.Path) == ".cash" && item.Entry is { TerminalId: 0 })
            {
                File.Delete(Path.ChangeExtension(item.Path, ".json"));
                File.Delete(Path.ChangeExtension(item.Path, ".review"));
            }
            if (archive)
                File.Move(item.Path, item.Path + ".archived", overwrite: false);
            else
                File.Delete(item.Path);
        }
        finally { Files.Release(); }
    }

    internal static FileStream? TryLock(PosCashItem item)
    {
        try
        {
            return new FileStream(Path.Combine(Path.GetDirectoryName(item.Path)!, ".sync.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) { return null; }
    }

    private static IEnumerable<string> Enumerate(string directory, string pattern) =>
        Directory.Exists(directory) ? Directory.EnumerateFiles(directory, pattern) : [];

    private static async Task<PosCashEntry> DecodeAsync(string path, PosSaleScope scope, long terminal, CancellationToken ct)
    {
        var file = await ReadJsonAsync(path, PosQueueJson.Default.PosCashFile, ct);
        if (file is not { Payload.Length: > 0 } ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(file.Payload)), file.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException("现金单校验失败。");
        var entry = JsonSerializer.Deserialize(file.Payload, PosQueueJson.Default.PosCashEntry);
        if (entry?.Sale is not { } sale || sale.Scope != scope || sale.ShiftId <= 0 || entry.TerminalId != terminal ||
            (terminal > 0 && (sale.TerminalId != terminal || sale.TerminalKey is null)) ||
            entry.IdempotencyKey != sale.SaleKey.ToString("N") || entry.IdempotencyKey != Path.GetFileNameWithoutExtension(path) ||
            sale.SaleKey == Guid.Empty || sale.Lines is not { Length: > 0 } || sale.Tender is not { Provider: "Manual", Method: "Cash" })
            throw new InvalidDataException("现金单归属或内容无效。");
        return entry;
    }

    private static async Task<T?> ReadJsonAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            4096, useAsync: true);
        return await JsonSerializer.DeserializeAsync(stream, type, ct);
    }

    private static async Task WriteAsync(string path, PosCashEntry entry, CancellationToken ct, bool overwrite = true)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(entry, PosQueueJson.Default.PosCashEntry);
        var file = new PosCashFile(payload, Convert.ToHexString(SHA256.HashData(payload)));
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, file, PosQueueJson.Default.PosCashFile, ct);
                await stream.FlushAsync(ct);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PosSaleInput))]
[JsonSerializable(typeof(PosCashEntry))]
[JsonSerializable(typeof(PosCashFile))]
[JsonSerializable(typeof(PosCachedProduct))]
internal partial class PosQueueJson : JsonSerializerContext;
