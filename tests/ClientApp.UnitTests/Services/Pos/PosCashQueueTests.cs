using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using eShop.ClientApp.Services.Pos;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class PosCashQueueTests
{
    private static readonly Assembly App = typeof(PosHardwareOptions).Assembly;
    private static readonly Type QueueType = App.GetType("eShop.ClientApp.Services.Pos.PosCashQueue", throwOnError: true)!;
    private static readonly Type QueueJson = App.GetType("eShop.ClientApp.Services.Pos.PosQueueJson", throwOnError: true)!;
    private static readonly JsonTypeInfo SaleType = (JsonTypeInfo)QueueJson.GetProperty("PosSaleInput")!
        .GetValue(QueueJson.GetProperty("Default")!.GetValue(null))!;

    [TestMethod]
    public async Task SavedCashSaleSurvivesReopenAndIsNotReassignedOrDuplicated()
    {
        var root = Path.Combine(Path.GetTempPath(), $"eshop-pos-cash-{Guid.NewGuid():N}");
        var cashier = Guid.NewGuid();
        var key = Guid.NewGuid();
        var sale = MakeSale(21, cashier, 17);
        var scope = ReadProperty(sale, "Scope");
        try
        {
            var queue = Activator.CreateInstance(QueueType, root)!;
            await (Task)Call(queue, "StoreAsync", sale, false, CancellationToken.None)!;
            await (Task)Call(queue, "StoreAsync", sale, false, CancellationToken.None)!;
            await Assert.ThrowsExactlyAsync<IOException>(() =>
                (Task)Call(queue, "StoreAsync", MakeSale(21, cashier, 18), false, CancellationToken.None)!);

            var reopened = Activator.CreateInstance(QueueType, root)!;
            var saved = (await Read(reopened, scope, false)).Cast<object>().Single();
            Assert.AreEqual(key, ReadProperty(saved, "SaleKey"));
            Assert.AreEqual(17L, ReadProperty(saved, "ShiftId"));
            Assert.AreEqual(scope, ReadProperty(saved, "Scope"));
            Assert.IsEmpty((await Read(reopened, ReadProperty(MakeSale(22, cashier, 17), "Scope"), false)).Cast<object>());
            Assert.IsEmpty((await Read(reopened, ReadProperty(MakeSale(21, Guid.NewGuid(), 17), "Scope"), false)).Cast<object>());
            Assert.IsEmpty((await Read(reopened, scope, true)).Cast<object>());
            Call(reopened, "Complete", saved, false);
            Call(reopened, "Complete", saved, false);
            Assert.IsEmpty((await Read(reopened, scope, false)).Cast<object>());
            Assert.IsEmpty(Directory.GetFiles(root, "*.part", SearchOption.AllDirectories));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }

        object MakeSale(int shopId, Guid actor, long shiftId) => JsonSerializer.Deserialize($$"""
            {"saleKey":"{{key}}","shiftId":{{shiftId}},"lines":[{"productId":8,"quantity":2}],
             "tender":{"provider":"Manual","method":"Cash","received":25},"expectedAmount":20,
             "scope":{"shopId":{{shopId}},"cashier":"{{actor}}"} }
            """, SaleType)!;
    }

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task OfflineInventoryAccountsForPendingCashAndPersistsStockConflicts()
    {
        var ct = TestContext.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"eshop-pos-stock-{Guid.NewGuid():N}");
        var cashier = Guid.NewGuid();
        var sale = JsonSerializer.Deserialize($$"""
            {"saleKey":"{{Guid.NewGuid()}}","shiftId":17,"lines":[{"productId":8,"quantity":1}],
             "tender":{"provider":"Manual","method":"Cash","received":10},"expectedAmount":10,
             "scope":{"shopId":21,"cashier":"{{cashier}}"} }
            """, SaleType)!;
        var scope = ReadProperty(sale, "Scope");
        var lines = (Array)ReadProperty(sale, "Lines");
        var productType = App.GetType("eShop.Shop.API.PosProduct", throwOnError: true)!;
        var cacheType = App.GetType("eShop.ClientApp.Services.Pos.PosStockCache", throwOnError: true)!;
        var product = Activator.CreateInstance(productType, 8L, "5901234123457", "F4", "库存样例", 10m, true, 1m, 2m)!;
        var productArray = Array.CreateInstance(productType, 1);
        productArray.SetValue(product, 0);
        try
        {
            var queue = Activator.CreateInstance(QueueType, Path.Combine(root, "queue"))!;
            var cache = Activator.CreateInstance(cacheType, Path.Combine(root, "stock"))!;
            await (Task)Invoke(cache, "RememberAsync", scope, false, 1L, productArray, ct)!;
            var reopened = Activator.CreateInstance(cacheType, Path.Combine(root, "stock"))!;
            var empty = Array.CreateInstance(sale.GetType(), 0);
            Assert.IsTrue(await Check(reopened, 1, empty));
            Assert.IsFalse(await Check(reopened, 2, empty));
            await (Task)Call(queue, "StoreAsync", sale, false, ct)!;
            var pending = await Read(queue, scope, false);
            Assert.IsFalse(await Check(reopened, 1, pending));

            Call(queue, "FlagStockConflict", sale, false);
            Call(queue, "FlagStockConflict", sale, false);
            var restarted = Activator.CreateInstance(QueueType, Path.Combine(root, "queue"))!;
            var readReview = (Task)Call(restarted, "ReadReviewsAsync", scope, false, ct)!;
            await readReview;
            var review = (IEnumerable)ReadProperty(readReview, "Result");
            Assert.AreEqual(ReadProperty(sale, "SaleKey"), ReadProperty(review.Cast<object>().Single(), "SaleKey"));
            Assert.IsEmpty((await Read(restarted, scope, false)).Cast<object>());
            Assert.IsFalse(await Check(reopened, 1, review));
            Call(restarted, "RecordReturnedCash", sale, false);
            var after = (Task)Call(restarted, "ReadReviewsAsync", scope, false, ct)!;
            await after;
            Assert.IsEmpty(((IEnumerable)ReadProperty(after, "Result")).Cast<object>());
            Assert.HasCount(1, Directory.GetFiles(root, "*.returned", SearchOption.AllDirectories));
            await (Task)Invoke(reopened, "DebitAsync", scope, false, 1L, lines, ct)!;
            Assert.IsFalse(await Check(reopened, 1, empty));

            async Task<bool> Check(object reader, long terminal, object outstanding) =>
                await (Task<bool>)Invoke(reader, "CoversAsync", scope, false, terminal, lines, outstanding, ct)!;
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static object? Invoke(object target, string name, params object[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);

    private static object ReadProperty(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target)!;
    private static object? Call(object target, string name, params object[] args) =>
        QueueType.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);

    private static async Task<IEnumerable> Read(object queue, object scope, bool direct)
    {
        var pending = (Task)Call(queue, "ReadAsync", scope, direct, CancellationToken.None)!;
        await pending;
        return (IEnumerable)ReadProperty(pending, "Result");
    }
}
