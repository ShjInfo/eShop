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
