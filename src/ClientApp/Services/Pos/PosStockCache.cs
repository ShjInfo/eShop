#nullable enable
using System.Globalization;
using System.Text.Json;
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Pos;

internal sealed record PosCachedProduct(PosProduct Product, DateTimeOffset SampledAt);

internal sealed class PosStockCache(string root)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private string DirectoryFor(PosSaleScope scope, bool direct, long terminal) =>
        Path.Combine(root, direct ? "direct" : "hosted", scope.ShopId.ToString(CultureInfo.InvariantCulture),
            scope.Cashier.ToString("N"), terminal.ToString(CultureInfo.InvariantCulture));

    internal async Task RememberAsync(PosSaleScope scope, bool direct, long terminal, PosProduct[] products, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(DirectoryFor(scope, direct, terminal)).FullName;
        var now = DateTimeOffset.UtcNow;
        await Gate.WaitAsync(ct);
        try
        {
            foreach (var product in products.Where(item => item.TrackInventory.HasValue))
                await WriteAsync(ProductPath(dir, product.Id), new(product, now), ct);
        }
        finally { Gate.Release(); }
    }

    internal async Task<PosCachedProduct[]> MatchAsync(PosSaleScope scope, bool direct, long terminal, string text, CancellationToken ct)
    {
        var dir = DirectoryFor(scope, direct, terminal);
        if (!Directory.Exists(dir)) return [];
        var results = new List<PosCachedProduct>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            var row = await ReadAsync(file, ct);
            if (row is not null && (string.Equals(row.Product.Barcode, text, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(row.Product.Sku, text, StringComparison.OrdinalIgnoreCase) ||
                row.Product.Name.Contains(text, StringComparison.OrdinalIgnoreCase)))
                results.Add(row);
        }
        return results.OrderByDescending(row => string.Equals(row.Product.Barcode, text, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(row => string.Equals(row.Product.Sku, text, StringComparison.OrdinalIgnoreCase))
            .ThenBy(row => row.Product.Id).Take(30).ToArray();
    }

    internal async Task<bool> CoversAsync(PosSaleScope scope, bool direct, long terminal,
        PosSaleLine[] lines, IReadOnlyList<PosSaleInput> outstanding, CancellationToken ct)
    {
        var dir = DirectoryFor(scope, direct, terminal);
        var pending = outstanding.SelectMany(sale => sale.Lines).GroupBy(line => line.ProductId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));
        foreach (var line in lines)
        {
            var row = await ReadAsync(ProductPath(dir, line.ProductId), ct);
            if (row is null || row.Product.TrackInventory is null ||
                row.Product.TrackInventory == true && (row.Product.Available ?? 0) - pending.GetValueOrDefault(line.ProductId) < line.Quantity)
                return false;
        }
        return true;
    }

    internal async Task DebitAsync(PosSaleScope scope, bool direct, long terminal, PosSaleLine[] lines, CancellationToken ct)
    {
        var dir = DirectoryFor(scope, direct, terminal);
        await Gate.WaitAsync(ct);
        try
        {
            foreach (var line in lines)
            {
                var path = ProductPath(dir, line.ProductId);
                var row = await ReadAsync(path, ct);
                if (row?.Product.Available is { } available && row.Product.TrackInventory == true)
                    await WriteAsync(path, row with { Product = row.Product with { Available = Math.Max(0, available - line.Quantity) } }, ct);
            }
        }
        finally { Gate.Release(); }
    }

    private static string ProductPath(string directory, long product) =>
        Path.Combine(directory, product.ToString(CultureInfo.InvariantCulture) + ".json");

    private static async Task<PosCachedProduct?> ReadAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return await JsonSerializer.DeserializeAsync(stream, PosQueueJson.Default.PosCachedProduct, ct);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or JsonException) { return null; }
    }

    private static async Task WriteAsync(string path, PosCachedProduct snapshot, CancellationToken ct)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
                await JsonSerializer.SerializeAsync(stream, snapshot, PosQueueJson.Default.PosCachedProduct, ct);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
