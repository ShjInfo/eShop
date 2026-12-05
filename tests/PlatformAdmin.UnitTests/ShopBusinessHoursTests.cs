using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task BusinessHoursAreDurableOwnerScopedVersionedAndPublicWithRestNotice()
    {
        var owner=await OwnerAsync();
        var application=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit(),CancellationToken.None);
        var approved=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(owner),"通过"),true,CancellationToken.None);
        var id=approved.ShopId!.Value;
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.shop SET databaseprovisioningstatus=2,supportspickup=true WHERE id=@id; UPDATE dbo.shopapplication SET status=2 WHERE shopid=@id",new{id});
        var path=$"/api/shops/{id}/business-hours";
        await using var app=await TestAppAsync();
        using var anonymous=app.GetTestClient();
        using var customer=app.GetTestClient();
        customer.DefaultRequestHeaders.Add("X-Test-User","customer");
        customer.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        using var manager=app.GetTestClient();
        manager.DefaultRequestHeaders.Add("X-Test-User","shop-owner");
        manager.DefaultRequestHeaders.Add("X-Test-Person",owner.ToString());
        manager.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await anonymous.GetAsync(path+"/settings")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await customer.GetAsync(path+"/settings")).StatusCode);
        var initial=(await manager.GetFromJsonAsync<ShopBusinessHours>(path+"/settings"))!;
        Assert.AreEqual(0L,initial.Revision);
        Assert.IsFalse(initial.Enabled);
        foreach (var time in new[] { "2026-12-06T00:00:00+08:00", "2026-12-06T12:00:00+08:00", "2026-12-06T23:59:00+08:00" })
            Assert.IsTrue(ShopBusinessClock.Evaluate(id, true, false, initial, DateTimeOffset.Parse(time)).IsOpen);
        Assert.IsTrue(await Repository.PickupIsOpenAsync(id,CancellationToken.None));
        var closed=initial with { Enabled=true,Weekly=[] };
        Assert.AreEqual(HttpStatusCode.Forbidden,(await customer.PutAsJsonAsync(path+"/settings",closed)).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await manager.PutAsJsonAsync(path+"/settings",closed with {TimeZoneId="bad"})).StatusCode);
        var updates=await Task.WhenAll(manager.PutAsJsonAsync(path+"/settings",closed),manager.PutAsJsonAsync(path+"/settings",closed));
        try {
            Assert.AreEqual(1,updates.Count(reply=>reply.StatusCode==HttpStatusCode.OK));
            Assert.AreEqual(1,updates.Count(reply=>reply.StatusCode==HttpStatusCode.Conflict));
        } finally { foreach(var reply in updates) reply.Dispose(); }
        // A fresh host reads the same persisted rules, without a cached timer or previous process state.
        await using var restarted=await TestAppAsync();
        using var visitor=restarted.GetTestClient();
        var status=(await visitor.GetFromJsonAsync<ShopBusinessStatus>(path))!;
        Assert.IsFalse(status.IsOpen);
        Assert.IsTrue(status.AcceptingOrders);
        Assert.AreEqual(ShopBusinessClock.RestMessage,status.Message);
        Assert.AreEqual(1L,status.Hours.Revision);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.shop_business_hours_audit WHERE shop_id=@id",new{id}));
        Assert.IsTrue(await Repository.PickupEnabledAsync(id,CancellationToken.None));
        Assert.IsFalse(await Repository.PickupIsOpenAsync(id,CancellationToken.None));
        var nearby=await Repository.GetNearbyShopsAsync(31.2,121.4,1000,null,false,100,0,CancellationToken.None);
        Assert.AreEqual(ShopBusinessClock.RestMessage,nearby.Items.Single(shop=>shop.Id==id).BusinessHoursMessage);
        Assert.IsFalse(nearby.Items.Single(shop=>shop.Id==id).IsOpen);
        var directory=(await manager.GetFromJsonAsync<ShopDirectoryEntry[]>($"/api/shops/directory?shopId={id}"))!;
        Assert.IsFalse(directory.Single().IsOpen);
        await db.ExecuteAsync("UPDATE dbo.shop SET isdisabled=true WHERE id=@id",new{id});
        Assert.AreEqual(HttpStatusCode.NotFound,(await visitor.GetAsync(path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await manager.PutAsJsonAsync(path+"/settings",closed with {Revision=1})).StatusCode);
    }
}
