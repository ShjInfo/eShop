using System.Security.Claims;
using System.Text.Json;
using Dapper;
using eShop.Community;
using eShop.PlatformAdmin.API;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task DistrictPolicySupervisionRevocationAndOwnerCannotClearPause()
    {
        var ct=CancellationToken.None;var admin=await OwnerAsync();var captain=await OwnerAsync();var other=await OwnerAsync();var owner=await OwnerAsync();
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("INSERT INTO dbo.personroles(person_id,customerrole_id) SELECT p.id,r.id FROM dbo.person p CROSS JOIN dbo.customerrole r WHERE p.personguid=@admin AND r.systemname='PlatformAdministrators' ON CONFLICT DO NOTHING",new{admin});
        var application=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit(),ct);
        var approved=await Repository.ReviewApplicationAsync(application.Id,admin,new(Shop(owner),"通过"),true,ct);var shop=approved.ShopId!.Value;
        await db.ExecuteAsync("UPDATE dbo.shop SET databaseprovisioningstatus=2 WHERE id=@shop; UPDATE dbo.shopapplication SET status=2 WHERE shopid=@shop",new{shop});
        var service=new CommunityCaptainService(Configuration,new CommunityUnusedHttpClients());
        ClaimsPrincipal User(Guid person)=>new(new ClaimsIdentity(new[]{new Claim("global_person_id",person.ToString()),new Claim(ClaimTypes.Role,"Registered")}.Concat(person==admin?[new Claim(ClaimTypes.Role,"PlatformAdministrators")]:Array.Empty<Claim>()),"test"));
        var created=await service.Create(User(admin),new(){Name="街图监督隔离小区",Text="测试范围"},ct);
        async Task<CommunityDistrict> District()=>(await service.Read(User(admin),ct)).Districts.Single(d=>d.Id==created.Id);
        async Task Send(Guid person,CommunityCommand command)=>await service.Command(User(person),created.Id,command with{Version=(await District()).Version},ct);
        await Send(admin,new(){Action="appoint",PersonId=captain,Text="正式任命"});
        await Send(admin,new(){Action="shop",ShopId=shop,Text="指定本区店铺"});
        await Send(captain,new(){Action="map-promotion-policy",MapPromotionPolicy=new(3,15)});
        await Send(captain,new(){Action="office",Office=new("社区服务站","09:00–17:00","对外服务电话",30.248,120.1675)});
        var offices=await Repository.ReadCommunityMapOfficesAsync(30.248,120.1675,1000,ct);
        Assert.IsTrue(offices.Items.Any(p=>p.Id==created.Id&&p.Address=="社区服务站"));
        Assert.IsFalse((await Repository.ReadCommunityMapOfficesAsync(36.85,121.74,1000,ct)).Items.Any(p=>p.Id==created.Id));
        Assert.AreEqual(3,(await Repository.ReadMapPromotionSettingsAsync(shop,ct)).DisplayDays);
        Assert.IsFalse((await service.MapPromotionReviews(User(captain),ct)).Single().Configured);
        var ad=new ShopMapPromotionSettings(true,7,"待核对促销","说明",DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(3),1);
        await db.ExecuteAsync("INSERT INTO dbo.shop_map_promotion(shop_id,document,revision,updated_by) VALUES(@shop,CAST(@document AS jsonb),1,'test')",new{shop,document=JsonSerializer.Serialize(ad)});
        var denied=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Send(other,new(){Action="map-promotion-hide",ShopId=shop,Text="其他人员越权"}));Assert.AreEqual(403,denied.StatusCode);
        await Send(captain,new(){Action="map-promotion-hide",ShopId=shop,Text="活动说明需核对"});
        var hidden=await Repository.ReadMapPromotionSettingsAsync(shop,ct);Assert.IsTrue(hidden.Suppressed);Assert.IsFalse(hidden.ActiveAt(DateTimeOffset.UtcNow));
        Assert.AreEqual("活动说明需核对",(await service.MapPromotionReviews(User(captain),ct)).Single().Reason);
        await using var app=await TestAppAsync();var runtime=app.Services.GetRequiredService<HostedShopRuntime>();
        await Repository.SaveMapPromotionSettingsAsync(shop,ad with{Enabled=false,Suppressed=false},owner,"owner",runtime,ct);
        Assert.IsTrue((await Repository.ReadMapPromotionSettingsAsync(shop,ct)).Suppressed);
        await Send(captain,new(){Action="map-promotion-restore",ShopId=shop,Text="整改后复核通过"});
        Assert.IsFalse((await Repository.ReadMapPromotionSettingsAsync(shop,ct)).Suppressed);
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT isdisabled FROM dbo.shop WHERE id=@shop",new{shop}));
        await Send(admin,new(){Action="revoke-captain",Text="结束任命"});
        denied=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Send(captain,new(){Action="map-promotion-policy",MapPromotionPolicy=new(2,10)}));Assert.AreEqual(403,denied.StatusCode);
        Assert.AreEqual(0,(await service.MapPromotionReviews(User(captain),ct)).Length);
        Assert.IsFalse((await Repository.ReadCommunityMapOfficesAsync(30.248,120.1675,1000,ct)).Items.Any(p=>p.Id==created.Id));
        Assert.AreEqual(3,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM community.audit WHERE district_id=@id AND action LIKE 'map-promotion-%'",new{id=created.Id}));
        // 共享隔离库：停用本用例小区（保留审计行），避免残留活跃小区污染后续用例的协商参与者判定。
        await db.ExecuteAsync("UPDATE community.district SET document=jsonb_set(document,'{active}','false') WHERE id=@id",new{id=created.Id});
    }
}
