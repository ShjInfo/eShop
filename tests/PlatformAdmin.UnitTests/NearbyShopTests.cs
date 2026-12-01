using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task NearbyFiltersSortsPagesAndValidatesQuery()
    {
        var prefix = Guid.NewGuid().ToString("N");
        await using var db = new NpgsqlConnection(ConnectionString);
        var category = await db.ExecuteScalarAsync<int>("SELECT min(Id) FROM dbo.ShopCategory");
        var storage = await db.ExecuteScalarAsync<int>("SELECT min(Id) FROM dbo.ShopStorage");
        await db.ExecuteAsync("""
            WITH owners AS (
                INSERT INTO dbo.Person(PersonGuid,Username,PasswordFormatId,IsTaxExempt,Active,Deleted,Star,IsSystemAccount,CreatedOnUtc,LastActivityDateUtc)
                SELECT gen_random_uuid(),@prefix||'-owner-'||n,1,false,true,false,0,false,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP
                FROM generate_series(1,5000) n RETURNING Id,Username
            ), seeded AS (
                INSERT INTO dbo.Shop(Name,State,OwnerId,ShopCategoryId,StorageId,Url,SslEnabled,AddressId,
                    ShopInstanceKey,DatabaseProvisioningStatus,Rating)
                SELECT @prefix || '-' || n,0,owners.Id,@category,@storage,@prefix || '-' || n,false,0,gen_random_uuid(),2,
                    CASE WHEN n=2 THEN 4.8 END
                FROM owners CROSS JOIN LATERAL (SELECT split_part(owners.Username,'-owner-',2)::int AS n) numbered RETURNING Id,Name
            )
            INSERT INTO dbo.ShopApplication(Id,ApplicantSubject,Name,ContactName,Phone,Description,Status,ShopId,Latitude,Longitude)
            SELECT gen_random_uuid(),Name,Name,'','','',2,Id,
                CASE WHEN Name=@prefix || '-1' THEN 0.001 WHEN Name=@prefix || '-2' THEN 0.008
                     WHEN Name=@prefix || '-3' THEN 0.0108 WHEN Name=@prefix || '-4' THEN NULL WHEN Name=@prefix || '-5' THEN 0 ELSE 10 END,0
            FROM seeded;
            UPDATE dbo.Shop SET CoverImageUrl='/platform-admin-api/api/shops/' || Id || '/cover'
            WHERE Name=@prefix || '-2';
            UPDATE dbo.Shop SET CoverImageUrl='https://example.test/unsafe-for-contract'
            WHERE Name=@prefix || '-1';
            """, new { prefix, category, storage });

        await using var app = await TestAppAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "customer");
        client.DefaultRequestHeaders.Authorization = new("Bearer","customer-token");
        const string path = "/api/shops/nearby";
        const string filter = "?lat=0&lng=0&radiusMeters=1000&categoryId=";
        var page = (await client.GetFromJsonAsync<NearbyShopPage>(path+filter))!;
        Assert.AreEqual(2, page.Total);
        CollectionAssert.AreEqual(new[] { prefix+"-1", prefix+"-2" }, page.Items.Select(x=>x.Name).ToArray());
        Assert.IsNull(page.Items[0].CoverImageUrl);
        Assert.AreEqual($"/platform-admin-api/api/shops/{page.Items[1].Id}/cover", page.Items[1].CoverImageUrl);
        Assert.AreEqual(3000, page.Items[1].DeliveryRadiusMeters);
        Assert.IsTrue(page.Items[1].IsOpen);
        Assert.IsFalse(page.Items[1].SupportsPickup);
        var defaults = (await client.GetFromJsonAsync<NearbyShopPage>(path+"?lat=0&lng=0"))!;
        var explicitRadius = (await client.GetFromJsonAsync<NearbyShopPage>(path+"?lat=0&lng=0&radiusMeters=1000"))!;
        Assert.AreEqual(2, defaults.Total);
        CollectionAssert.AreEqual(explicitRadius.Items, defaults.Items);
        var widerRadius = (await client.GetFromJsonAsync<NearbyShopPage>(path+"?lat=0&lng=0&radiusMeters=3000"))!;
        Assert.AreEqual(3,widerRadius.Total);
        CollectionAssert.AreEqual(new[] { prefix+"-1", prefix+"-2", prefix+"-3" },
            widerRadius.Items.Select(x=>x.Name).ToArray());
        var rating=(await client.GetFromJsonAsync<NearbyShopPage>(path+filter+"&sort=rating&take=1"))!;
        Assert.AreEqual(page.Items[1].Id,rating.Items.Single().Id);
        var second=(await client.GetFromJsonAsync<NearbyShopPage>(path+filter+"&sort=rating&take=1&skip=1"))!;
        Assert.AreEqual(2,second.Total);
        Assert.AreEqual(page.Items[0].Id,second.Items.Single().Id);
        foreach (var invalid in new[] { "?lng=0&radiusMeters=1000", filter.Replace("lat=0","lat=NaN"),
            filter.Replace("lng=0","lng=181"), filter.Replace("1000","1234"),
            filter+"&take=101", filter+"&skip=-1", filter+"&sort=other" })
            Assert.AreEqual(HttpStatusCode.BadRequest,(await client.GetAsync(path+invalid)).StatusCode);
        var watch=Stopwatch.StartNew();
        var measured=(await client.GetFromJsonAsync<NearbyShopPage>(path+filter))!;
        watch.Stop();
        Assert.AreEqual(2,measured.Total);
        Console.WriteLine($"Nearby warmed request, 5000 shops: {watch.Elapsed.TotalMilliseconds:F1} ms");
    }
}
