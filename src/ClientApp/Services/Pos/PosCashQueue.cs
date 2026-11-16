#nullable enable
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Pos;

internal sealed class PosCashQueue(string root)
{
    private string DirectoryFor(PosSaleScope scope, bool direct) =>
        Path.Combine(root, direct ? "direct" : "hosted", scope.ShopId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            scope.Cashier.ToString("N"));

    internal async Task StoreAsync(PosSaleInput sale, bool direct, CancellationToken ct)
    {
        if (sale.Scope is not { ShopId: > 0 } scope || scope.Cashier == Guid.Empty ||
            sale.SaleKey == Guid.Empty || sale.Tender is not { Provider: "Manual", Method: "Cash" })
            throw new InvalidOperationException("只有已绑定店铺与收银员的手工现金单可以进入队列。");

        var directory = Directory.CreateDirectory(DirectoryFor(scope, direct)).FullName;
        var target = Path.Combine(directory, sale.SaleKey.ToString("N") + ".json");
        var temp = Path.Combine(directory, Convert.ToHexString(RandomNumberGenerator.GetBytes(12)) + ".part");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, sale, PosQueueJson.Default.PosSaleInput, ct);
                await stream.FlushAsync(ct);
                stream.Flush(flushToDisk: true);
            }
            try { File.Move(temp, target); }
            catch (IOException) when (File.Exists(target))
            {
                var previous = await File.ReadAllBytesAsync(target, ct);
                var current = await File.ReadAllBytesAsync(temp, ct);
                if (!previous.AsSpan().SequenceEqual(current)) throw;
            }
        }
        finally { File.Delete(temp); }
    }

    internal Task<IReadOnlyList<PosSaleInput>> ReadAsync(PosSaleScope scope, bool direct, CancellationToken ct) =>
        ReadFilesAsync(scope, direct, ".json", ct);

    internal Task<IReadOnlyList<PosSaleInput>> ReadReviewsAsync(PosSaleScope scope, bool direct, CancellationToken ct) =>
        ReadFilesAsync(scope, direct, ".review", ct);

    private async Task<IReadOnlyList<PosSaleInput>> ReadFilesAsync(PosSaleScope scope, bool direct, string extension, CancellationToken ct)
    {
        var directory = DirectoryFor(scope, direct);
        if (!Directory.Exists(directory)) return [];
        var items = new List<PosSaleInput>();
        foreach (var file in Directory.EnumerateFiles(directory, "*" + extension).OrderBy(File.GetCreationTimeUtc))
        {
            try
            {
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var sale = await JsonSerializer.DeserializeAsync(stream, PosQueueJson.Default.PosSaleInput, ct);
                if (sale is null || sale.Scope != scope || sale.SaleKey.ToString("N") != Path.GetFileNameWithoutExtension(file))
                    throw new InvalidDataException("收银队列订单归属不一致。");
                items.Add(sale);
            }
            catch (FileNotFoundException) { } // Another window finished submitting the same order.
        }
        return items;
    }

    internal void Complete(PosSaleInput sale, bool direct) => File.Delete(SalePath(sale, direct, ".json"));

    internal void FlagStockConflict(PosSaleInput sale, bool direct)
    {
        var pending = SalePath(sale, direct, ".json");
        var review = SalePath(sale, direct, ".review");
        try { File.Move(pending, review); }
        catch (IOException) when (File.Exists(review)) { File.Delete(pending); }
    }

    internal void CompleteReview(PosSaleInput sale, bool direct) =>
        File.Delete(SalePath(sale, direct, ".review"));

    internal void RecordReturnedCash(PosSaleInput sale, bool direct) =>
        File.Move(SalePath(sale, direct, ".review"), SalePath(sale, direct, ".returned"));

    private string SalePath(PosSaleInput sale, bool direct, string extension) =>
        Path.Combine(DirectoryFor(sale.Scope!, direct), sale.SaleKey.ToString("N") + extension);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PosSaleInput))]
[JsonSerializable(typeof(PosCachedProduct))]
internal partial class PosQueueJson : JsonSerializerContext;
