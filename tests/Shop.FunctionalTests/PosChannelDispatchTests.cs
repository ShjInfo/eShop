using System.Reflection;
using System.Runtime.Loader;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task PosChannelDispatchPersistsReplaysAndRejectsStaleLeases() => WithShopsAsync(async fixture =>
    {
        await using var db = new NpgsqlConnection(fixture.Platform);
        var shopKey = await db.ExecuteScalarAsync<Guid>("SELECT ShopInstanceKey FROM dbo.Shop WHERE Id=1");
        var generation = Guid.NewGuid();
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopApplication(Id,ApplicantSubject,Name,ContactName,Phone,Description,Status,ShopId,HostingMode)
            VALUES(gen_random_uuid(),'fixture','fixture','fixture','','',2,1,'self');
            INSERT INTO dbo.ShopSelfHosting(ShopId,Generation,KeyHash,Stage) VALUES(1,@generation,decode('00','hex'),'Online');
            """, new { generation });

        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(HostPath("PlatformAdmin.API"));
        var repositoryType = assembly.GetType("eShop.PlatformAdmin.API.PlatformAdminRepository", throwOnError: true)!;
        var eventType = assembly.GetType("eShop.PlatformAdmin.API.VerifiedPosChannelEvent", throwOnError: true)!;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:platformdb"] = fixture.Platform }).Build();
        var repo = Activator.CreateInstance(repositoryType, configuration)!;
        object Evidence(decimal amount) => Activator.CreateInstance(eventType, shopKey, "fixture", "merchant", "event-1",
            "order-1", null, "CNY", amount, "Succeeded")!;

        var id = (long)(await Invoke("ReceivePosChannelEventAsync", Evidence(10m), Ct))!;
        Assert.AreEqual(id, (long)(await Invoke("ReceivePosChannelEventAsync", Evidence(10.00m), Ct))!);
        await AssertConflictAsync();
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosChannelDispatch"));
        Assert.IsNull(await Invoke("LeasePosChannelEventAsync", 1, null, Ct));
        Assert.IsNull(await Invoke("LeasePosChannelEventAsync", 2, generation, Ct));
        var claims = await Task.WhenAll(Invoke("LeasePosChannelEventAsync", 1, generation, Ct),
            Invoke("LeasePosChannelEventAsync", 1, generation, Ct));
        var first = ReadKey(claims.Single(value => value is not null)!);

        await db.ExecuteAsync("UPDATE dbo.PosChannelDispatch SET LeaseUntilUtc=clock_timestamp()-interval '1 second'");
        var afterExpiry = ReadKey((await Invoke("LeasePosChannelEventAsync", 1, generation, Ct))!);
        Assert.AreNotEqual(first, afterExpiry);
        Assert.IsFalse((bool)(await Invoke("CompletePosChannelEventAsync", 1, generation, id, first, "Applied", Ct))!);

        var replacement = Guid.NewGuid();
        await db.ExecuteAsync("UPDATE dbo.ShopSelfHosting SET Generation=@replacement WHERE ShopId=1", new { replacement });
        Assert.IsFalse((bool)(await Invoke("CompletePosChannelEventAsync", 1, generation, id, afterExpiry, "Applied", Ct))!);
        var current = ReadKey((await Invoke("LeasePosChannelEventAsync", 1, replacement, Ct))!);
        Assert.IsFalse((bool)(await Invoke("CompletePosChannelEventAsync", 2, replacement, id, current, "Applied", Ct))!);
        Assert.IsTrue((bool)(await Invoke("CompletePosChannelEventAsync", 1, replacement, id, current, null, Ct))!);
        Assert.IsNull(await Invoke("LeasePosChannelEventAsync", 1, replacement, Ct));
        await db.ExecuteAsync("UPDATE dbo.PosChannelDispatch SET NextAttemptOnUtc=clock_timestamp()-interval '1 second'");
        var retry = ReadKey((await Invoke("LeasePosChannelEventAsync", 1, replacement, Ct))!);
        Assert.IsTrue((bool)(await Invoke("CompletePosChannelEventAsync", 1, replacement, id, retry, "Applied", Ct))!);
        Assert.IsNull(await Invoke("LeasePosChannelEventAsync", 1, replacement, Ct));
        Assert.AreEqual(4, await db.ExecuteScalarAsync<int>("SELECT Attempts FROM dbo.PosChannelDispatch"));

        var hostedKey = await db.ExecuteScalarAsync<Guid>("SELECT ShopInstanceKey FROM dbo.Shop WHERE Id=2");
        var hosted = Activator.CreateInstance(eventType, hostedKey, "fixture", "merchant", "event-2",
            "order-2", null, "CNY", 20m, "Pending")!;
        var hostedId = (long)(await Invoke("ReceivePosChannelEventAsync", hosted, Ct))!;
        Assert.IsNull(await Invoke("LeasePosChannelEventAsync", 2, replacement, Ct));
        var hostedLease = ReadKey((await Invoke("LeasePosChannelEventAsync", 2, null, Ct))!);
        Assert.IsTrue((bool)(await Invoke("CompletePosChannelEventAsync", 2, null, hostedId, hostedLease, "Applied", Ct))!);

        async Task AssertConflictAsync()
        {
            try
            {
                await Invoke("ReceivePosChannelEventAsync", Evidence(11m), Ct);
                Assert.Fail("An event ID cannot be reused for different evidence.");
            }
            catch (Exception error) when (error.GetType().Name == "ShopRegistrationException")
            {
                Assert.AreEqual(409, (int)error.GetType().GetProperty("StatusCode")!.GetValue(error)!);
            }
        }

        async Task<object?> Invoke(string name, params object?[] args)
        {
            var task = (Task)repositoryType.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(repo, args)!;
            await task;
            return task.GetType().GetProperty("Result")!.GetValue(task);
        }

        static Guid ReadKey(object value) => (Guid)value.GetType().GetProperty("LeaseKey")!.GetValue(value)!;
    });
}
