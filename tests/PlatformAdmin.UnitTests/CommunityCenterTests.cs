using System.Security.Claims;
using System.Text.Json;
using Dapper;
using eShop.Community;
using eShop.PlatformAdmin.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task CenterSuggestionUsesOnlyAssignedOperatingShopsAndDoesNotSave()
    {
        var ct=CancellationToken.None;var admin=await OwnerAsync();var outsider=await OwnerAsync();
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("""
            INSERT INTO dbo.personroles(person_id,customerrole_id)
            SELECT p.id,r.id FROM dbo.person p CROSS JOIN dbo.customerrole r
            WHERE p.personguid=@admin AND r.systemname='PlatformAdministrators' ON CONFLICT DO NOTHING
            """,new{admin});
        ClaimsPrincipal User(Guid id)=>new(new ClaimsIdentity(new[]{new Claim("global_person_id",id.ToString()),new Claim(ClaimTypes.Role,"Registered")}.Concat(id==admin?[new Claim(ClaimTypes.Role,"PlatformAdministrators")]:Array.Empty<Claim>()),"test"));
        var service=new CommunityCaptainService(Configuration,new CommunityUnusedHttpClients());
        var d=await service.Create(User(admin),new(){Name="地图中心测试"+Guid.NewGuid().ToString("N"),Text="隔离测试"},ct);
        async Task<int> ShopAt(double lat,double lng,bool assigned=true,bool disabled=false)
        {
            var owner=await OwnerAsync();
            var application=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit() with{Latitude=lat,Longitude=lng},ct);
            var approved=await Repository.ReviewApplicationAsync(application.Id,admin,new(Shop(owner),"通过"),true,ct);
            var id=approved.ShopId!.Value;
            await db.ExecuteAsync("UPDATE dbo.shop SET databaseprovisioningstatus=2,isdisabled=@disabled WHERE id=@id; UPDATE dbo.shopapplication SET status=2 WHERE shopid=@id",new{id,disabled});
            if(assigned)d=await service.Command(User(admin),d.Id,new(){Action="shop",ShopId=id,Text="测试店铺归属",Version=d.Version},ct);
            return id;
        }
        await ShopAt(36,121);await ShopAt(36.02,121.02);
        await ShopAt(40,130,assigned:false);await ShopAt(50,140,disabled:true);
        var missing=await ShopAt(45,135);
        await db.ExecuteAsync("UPDATE dbo.shopapplication SET latitude=NULL,longitude=NULL WHERE shopid=@missing",new{missing});
        var before=d.Version;var audits=await db.ExecuteScalarAsync<int>("SELECT count(*) FROM community.audit WHERE district_id=@id",new{id=d.Id});
        var suggestion=await service.SuggestCenter(User(admin),d.Id,ct);
        Assert.AreEqual(4,suggestion.TotalShops);Assert.AreEqual(2,suggestion.UsedShops);Assert.AreEqual(before,suggestion.Version);
        Assert.IsNotNull(suggestion.Center);Assert.AreEqual(36.01,suggestion.Center.Latitude!.Value,0.00001);
        Assert.AreEqual(before,(await service.Read(User(admin),ct)).Districts.Single(x=>x.Id==d.Id).Version);
        Assert.AreEqual(audits,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM community.audit WHERE district_id=@id",new{id=d.Id}));
        var denied=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.SuggestCenter(User(outsider),d.Id,ct));Assert.AreEqual(403,denied.StatusCode);
        var saved=await service.Command(User(admin),d.Id,new(){Action="center",Center=suggestion.Center,Text="地图确认建议点",Version=before},ct);
        Assert.AreEqual(before+1,saved.Version);Assert.AreEqual(suggestion.Center,(await service.Read(User(admin),ct)).Districts.Single(x=>x.Id==d.Id).Center);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.Command(User(admin),d.Id,new(){Action="center",Center=new(37,122),Text="过期页面",Version=before},ct));
        // 共享隔离库：停用本用例小区（保留审计行），避免残留活跃小区污染后续用例的协商参与者判定。
        await db.ExecuteAsync("UPDATE community.district SET document=jsonb_set(document,'{active}','false') WHERE id=@id",new{id=d.Id});
    }
    [TestMethod]
    public async Task NearestPlatformDistrictUsesActiveConfiguredCenterRatherThanOfficeOrCaptain()
    {
        await using var db=new NpgsqlConnection(ConnectionString);
        var near=new CommunityDistrict{Name="最近平台小区",Center=new(36.001,121)};
        var far=new CommunityDistrict{Name="较远平台小区",Center=new(36.1,121)};
        var inactive=new CommunityDistrict{Name="停用平台小区",Active=false,Center=new(36,121)};
        var officeOnly=new CommunityDistrict{Name="只有服务点",Office=new("服务点","全天","",36,121)};
        var districts=new[]{near,far,inactive,officeOnly};
        foreach(var district in districts)await db.ExecuteAsync("INSERT INTO community.district(id,document,version) VALUES(@id,CAST(@json AS jsonb),0)",new{id=district.Id,json=JsonSerializer.Serialize(district,new JsonSerializerOptions(JsonSerializerDefaults.Web))});
        try{
            var selected=await Repository.ReadNearestCommunityAsync(36,121,CancellationToken.None);
            Assert.IsNotNull(selected);Assert.AreEqual(near.Id,selected.Id);Assert.AreEqual(36.001,selected.Latitude);
            Assert.IsTrue(selected.DistanceMeters is >100 and <120);
            var json=JsonSerializer.Serialize(selected);Assert.DoesNotContain("Customers",json);Assert.DoesNotContain("Captain",json);
            var adjacent=await Repository.ReadAdjacentCommunitiesAsync(36,121,CancellationToken.None);
            Assert.AreEqual(near.Id,adjacent[0].Id);Assert.IsTrue(adjacent.Any(x=>x.Id==far.Id));
            Assert.IsFalse(adjacent.Any(x=>x.Id==inactive.Id||x.Id==officeOnly.Id));
            Assert.IsNotNull(await Repository.ReadPublicCommunityAsync(near.Id,CancellationToken.None));
            Assert.IsNull(await Repository.ReadPublicCommunityAsync(inactive.Id,CancellationToken.None));
        }finally{await db.ExecuteAsync("DELETE FROM community.district WHERE id=ANY(@ids)",new{ids=districts.Select(d=>d.Id).ToArray()});}
    }
}
