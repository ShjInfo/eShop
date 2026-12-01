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
    public async Task OwnerLocationChangesAreDurableVersionedAuditedAndVisibleOnPublicMap()
    {
        var owner = await OwnerAsync();
        var application = await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(), Submit(), CancellationToken.None);
        var approved = await Repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(), new(Shop(owner), "通过"), true, CancellationToken.None);
        var id = approved.ShopId!.Value;
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.shop SET databaseprovisioningstatus=2 WHERE id=@id; UPDATE dbo.shopapplication SET status=2 WHERE shopid=@id", new { id });
        var path = $"/api/shops/{id}/location/settings";
        await using var app = await TestAppAsync();
        using var guest = app.GetTestClient();
        using var manager = app.GetTestClient();
        manager.DefaultRequestHeaders.Add("X-Test-User", "shop-owner");
        manager.DefaultRequestHeaders.Add("X-Test-Person", owner.ToString());
        manager.DefaultRequestHeaders.Authorization = new("Bearer", "customer-token");
        using var stranger = app.GetTestClient();
        stranger.DefaultRequestHeaders.Add("X-Test-User", "shop-owner");
        stranger.DefaultRequestHeaders.Add("X-Test-Person", Guid.NewGuid().ToString());
        stranger.DefaultRequestHeaders.Authorization = new("Bearer", "customer-token");
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await guest.GetAsync(path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await stranger.GetAsync(path)).StatusCode);
        var initial = (await manager.GetFromJsonAsync<ShopLocationSettings>(path))!;
        var input = initial with { Location = "新店址 18 号", Latitude = 30.248, Longitude = 120.1675 };
        Assert.AreEqual(HttpStatusCode.Forbidden, (await stranger.PutAsJsonAsync(path, input)).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await manager.PutAsJsonAsync(path, input with { Latitude = 0, Longitude = 0 })).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await manager.PutAsJsonAsync(path, input with { ApplicationId = Guid.NewGuid() })).StatusCode);
        var updates = await Task.WhenAll(manager.PutAsJsonAsync(path, input), manager.PutAsJsonAsync(path, input));
        try { Assert.AreEqual(1, updates.Count(r => r.StatusCode == HttpStatusCode.OK)); Assert.AreEqual(1, updates.Count(r => r.StatusCode == HttpStatusCode.Conflict)); }
        finally { foreach (var update in updates) update.Dispose(); }
        await using var restarted = await TestAppAsync();
        using var reader = restarted.GetTestClient();
        reader.DefaultRequestHeaders.Add("X-Test-User", "shop-owner");
        reader.DefaultRequestHeaders.Add("X-Test-Person", owner.ToString());
        reader.DefaultRequestHeaders.Authorization = new("Bearer", "customer-token");
        var persisted = (await reader.GetFromJsonAsync<ShopLocationSettings>(path))!;
        Assert.AreEqual(input.Location, persisted.Location); Assert.AreEqual(initial.Revision + 1, persisted.Revision);
        var nearby = await Repository.GetNearbyShopsAsync(30.248, 120.1675, 1000, null, false, 100, 0, CancellationToken.None);
        var pin = nearby.Items.Single(s => s.Id == id);
        Assert.AreEqual(input.Location, pin.Address); Assert.AreEqual(input.Latitude, pin.Latitude);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopApplicationLocationChange WHERE ApplicationId=@Id", new { Id = application.Id }));
        await db.ExecuteAsync("UPDATE dbo.shop SET isdisabled=true WHERE id=@id", new { id });
        Assert.AreEqual(HttpStatusCode.Forbidden, (await manager.PutAsJsonAsync(path, persisted)).StatusCode);
    }
}
