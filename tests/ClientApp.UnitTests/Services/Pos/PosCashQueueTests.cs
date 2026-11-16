using eShop.ClientApp.Services.Pos;
using eShop.Shop.API;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class PosCashQueueTests
{
    [TestMethod]
    public async Task TenOrdersRecoverWithStableKeysAndAreIsolatedByTerminalAndScope()
    {
        var root = Path.Combine(Path.GetTempPath(), $"eshop-pos-cash-{Guid.NewGuid():N}");
        var scope = new PosSaleScope(21, Guid.NewGuid());
        var ct = CancellationToken.None;
        try
        {
            var queue = new PosCashQueue(root);
            var sales = Enumerable.Range(0, 10).Select(_ => Sale(scope, 1)).ToArray();
            foreach (var sale in sales)
                await queue.StoreAsync(sale, false, ct);
            await queue.StoreAsync(sales[0], false, ct);
            await Assert.ThrowsExactlyAsync<IOException>(() =>
                queue.StoreAsync(sales[0] with { ShiftId = 18 }, false, ct));

            var other = await queue.StoreAsync(Sale(scope, 2), false, ct);
            await File.WriteAllTextAsync(other.Path + ".interrupted.part", "{", ct);
            var reopened = new PosCashQueue(root);
            var entries = await reopened.ReadAsync(scope, false, 1, ct);
            Assert.HasCount(10, entries);
            CollectionAssert.AreEquivalent(sales.Select(sale => sale.SaleKey).ToArray(),
                entries.Select(item => item.Entry!.Sale.SaleKey).ToArray());
            Assert.IsTrue(entries.All(item => item.Entry is { TerminalId: 1, Sale.ShiftId: 17 } value &&
                value.Sale.Scope == scope && value.IdempotencyKey == value.Sale.SaleKey.ToString("N")));
            Assert.HasCount(1, await reopened.ReadAsync(scope, false, 2, ct));
            using (var lease = PosCashQueue.TryLock(other))
            {
                Assert.IsNotNull(lease);
                Assert.IsNull(PosCashQueue.TryLock(other));
            }
            using var afterRelease = PosCashQueue.TryLock(other);
            Assert.IsNotNull(afterRelease);
            Assert.IsEmpty(await reopened.ReadAsync(scope, true, 1, ct));
            Assert.IsEmpty(await reopened.ReadAsync(scope with { Cashier = Guid.NewGuid() }, false, 1, ct));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task BackoffAndPermanentFailureSurviveReopenAndCorruptionIsVisible()
    {
        var root = Path.Combine(Path.GetTempPath(), $"eshop-pos-cash-{Guid.NewGuid():N}");
        var scope = new PosSaleScope(21, Guid.NewGuid());
        var ct = CancellationToken.None;
        var now = DateTimeOffset.UtcNow;
        try
        {
            var queue = new PosCashQueue(root);
            var item = await queue.StoreAsync(Sale(scope, 1), false, ct);
            await queue.RecordFailureAsync(item, false, "503", now, ct);
            var reopened = new PosCashQueue(root);
            item = (await reopened.ReadAsync(scope, false, 1, ct)).Single();
            Assert.AreEqual(now.AddSeconds(2), item.Entry!.RetryAt);
            await reopened.RecordFailureAsync(item, false, "503", now, ct);
            item = (await reopened.ReadAsync(scope, false, 1, ct)).Single();
            Assert.AreEqual(now.AddSeconds(4), item.Entry!.RetryAt);
            for (var attempt = 2; attempt < 11; attempt++)
            {
                await reopened.RecordFailureAsync(item, false, "503", now, ct);
                item = (await reopened.ReadAsync(scope, false, 1, ct)).Single();
            }
            Assert.AreEqual(now.AddMinutes(5), item.Entry!.RetryAt);
            await reopened.RecordFailureAsync(item, true, "409", now, ct);
            item = (await reopened.ReadAsync(scope, false, 1, ct)).Single();
            Assert.IsTrue(item.NeedsReview);
            Assert.IsNull(item.Entry!.RetryAt);
            Assert.AreEqual("409", item.Entry.LastError);
            await reopened.ResolveAsync(item, archive: true, ct);
            Assert.IsTrue(File.Exists(item.Path + ".archived"));

            item = await queue.StoreAsync(Sale(scope, 1), false, ct);
            var json = await File.ReadAllTextAsync(item.Path, ct);
            await File.WriteAllTextAsync(item.Path, json.Insert(json.IndexOf("sha256", StringComparison.Ordinal) + 9, "0"), ct);
            var corrupt = (await reopened.ReadAsync(scope, false, 1, ct)).Single();
            Assert.IsTrue(corrupt.NeedsReview);
            Assert.IsNull(corrupt.Entry);
            Assert.IsTrue(File.Exists(item.Path));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task LegacyCashSaleKeepsItsOriginalWirePayloadThroughReview()
    {
        var root = Path.Combine(Path.GetTempPath(), $"eshop-pos-cash-{Guid.NewGuid():N}");
        var scope = new PosSaleScope(21, Guid.NewGuid());
        var ct = CancellationToken.None;
        try
        {
            var queued = Sale(scope, 1) with { TerminalId = null, TerminalKey = null };
            var directory = Directory.CreateDirectory(Path.Combine(root, "hosted", "21", scope.Cashier.ToString("N")));
            var old = Path.Combine(directory.FullName, queued.SaleKey.ToString("N") + ".json");
            var payload = System.Text.Json.JsonSerializer.Serialize(queued, PosQueueJson.Default.PosSaleInput);
            await File.WriteAllTextAsync(old, payload, ct);
            var queue = new PosCashQueue(root);
            var pending = (await queue.ReadAsync(scope, false, 1, ct)).Single();
            await queue.RecordFailureAsync(pending, true, "403", DateTimeOffset.UtcNow, ct);
            var review = (await queue.ReadAsync(scope, false, 1, ct)).Single();
            Assert.IsTrue(review.NeedsReview);
            Assert.AreEqual(payload, System.Text.Json.JsonSerializer.Serialize(review.Entry!.Sale, PosQueueJson.Default.PosSaleInput));
            await queue.ResolveAsync(review, archive: true, ct);
            Assert.IsEmpty(await queue.ReadAsync(scope, false, 1, ct));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task OfflineCacheCountsOutstandingSalesAndReviewWithinTerminal()
    {
        var root = Path.Combine(Path.GetTempPath(), $"eshop-pos-cash-{Guid.NewGuid():N}");
        var scope = new PosSaleScope(21, Guid.NewGuid());
        var ct = CancellationToken.None;
        try
        {
            var cache = new PosStockCache(Path.Combine(root, "stock"));
            var sale = Sale(scope, 1);
            await cache.RememberAsync(scope, false, 1, [new PosProduct(8, "1234", "F5", "F5 fixture", 10, TrackInventory: true, Available: 1, ReorderPoint: 2)], ct);
            var reopened = new PosStockCache(Path.Combine(root, "stock"));
            Assert.IsTrue(await reopened.CoversAsync(scope, false, 1, sale.Lines, [], ct));
            Assert.IsFalse(await reopened.CoversAsync(scope, false, 2, sale.Lines, [], ct));
            Assert.IsFalse(await reopened.CoversAsync(scope, false, 1, sale.Lines, [sale], ct));
            await reopened.DebitAsync(scope, false, 1, sale.Lines, ct);
            Assert.IsFalse(await reopened.CoversAsync(scope, false, 1, sale.Lines, [], ct));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static PosSaleInput Sale(PosSaleScope scope, long terminal) =>
        new(Guid.NewGuid(), 17, [new(8, 1)], new("Manual", "Cash", 10), ExpectedAmount: 10, Scope: scope)
        {
            TerminalId = terminal,
            TerminalKey = Guid.NewGuid()
        };
}
