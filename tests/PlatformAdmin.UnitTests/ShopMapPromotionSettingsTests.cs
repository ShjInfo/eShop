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
    public async Task MapPromotionSettingsAreOwnerScopedDurableVersionedAndAudited()
    {
        var owner=await OwnerAsync();
        var application=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit(),CancellationToken.None);
        var approved=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(owner),"通过"),true,CancellationToken.None);
        var id=approved.ShopId!.Value;
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.shop SET databaseprovisioningstatus=2 WHERE id=@id; UPDATE dbo.shopapplication SET status=2 WHERE shopid=@id",new{id});
        await using var app=await TestAppAsync();
        using var guest=app.GetTestClient();using var manager=app.GetTestClient();using var other=app.GetTestClient();
        manager.DefaultRequestHeaders.Add("X-Test-User","shop-owner");manager.DefaultRequestHeaders.Add("X-Test-Person",owner.ToString());manager.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        other.DefaultRequestHeaders.Add("X-Test-User","shop-owner");other.DefaultRequestHeaders.Add("X-Test-Person",Guid.NewGuid().ToString());other.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var path=$"/api/shops/{id}/map-promotion/settings";
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await guest.GetAsync(path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await other.GetAsync(path)).StatusCode);
        var initial=(await manager.GetFromJsonAsync<ShopMapPromotionSettings>(path))!;Assert.IsFalse(initial.Enabled);
        var input=initial with{Title="下期活动暂不展示"};
        Assert.AreEqual(HttpStatusCode.Forbidden,(await other.PutAsJsonAsync(path,input)).StatusCode);
        var results=await Task.WhenAll(manager.PutAsJsonAsync(path,input),manager.PutAsJsonAsync(path,input));
        try{Assert.AreEqual(1,results.Count(r=>r.StatusCode==HttpStatusCode.OK));Assert.AreEqual(1,results.Count(r=>r.StatusCode==HttpStatusCode.Conflict));}
        finally{foreach(var result in results)result.Dispose();}
        Assert.AreEqual(1L,(await Repository.ReadMapPromotionSettingsAsync(id,CancellationToken.None)).Revision);
        Assert.AreEqual(input.Title,(await Repository.ReadMapPromotionSettingsAsync(id,CancellationToken.None)).Title);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.shop_map_promotion_audit WHERE shop_id=@id",new{id}));
        var previousEnd=DateTimeOffset.UtcNow;
        await db.ExecuteAsync("INSERT INTO dbo.shop_map_promotion_slot(shop_id,starts_at,ends_at,interval_days,policy_version) VALUES(@id,@start,@end,15,0)",new{id,start=previousEnd.AddDays(-3),end=previousEnd});
        Assert.AreEqual(HttpStatusCode.Conflict,(await manager.PutAsJsonAsync(path,input with{Revision=1,Enabled=true,ProductId=7,StartsAt=previousEnd.AddDays(15),EndsAt=previousEnd.AddDays(18)})).StatusCode);
        Assert.AreEqual(previousEnd.AddDays(15).ToUnixTimeSeconds(),(await Repository.ReadMapPromotionSettingsAsync(id,CancellationToken.None)).NextStartAfter!.Value.ToUnixTimeSeconds());
        await db.ExecuteAsync("UPDATE dbo.shop SET isdisabled=true WHERE id=@id",new{id});
        Assert.AreEqual(HttpStatusCode.Forbidden,(await manager.PutAsJsonAsync(path,input with{Revision=1})).StatusCode);
    }
}
