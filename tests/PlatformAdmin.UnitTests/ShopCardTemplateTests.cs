using System.Security.Claims;
using Dapper;
using eShop.Community;
using eShop.PlatformAdmin.API;
using Npgsql;

namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task CardTemplatesPersistWithOwnerIsolationAndCaptainScheduleRestoresOriginalContent()
    {
        var ct=CancellationToken.None;var admin=await OwnerAsync();var captain=await OwnerAsync();var other=await OwnerAsync();var owner=await OwnerAsync();
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("INSERT INTO dbo.personroles(person_id,customerrole_id) SELECT p.id,r.id FROM dbo.person p CROSS JOIN dbo.customerrole r WHERE p.personguid=@admin AND r.systemname='PlatformAdministrators' ON CONFLICT DO NOTHING",new{admin});
        var application=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit(),ct);
        var approved=await Repository.ReviewApplicationAsync(application.Id,admin,new(Shop(owner),"通过"),true,ct);var shop=approved.ShopId!.Value;
        await db.ExecuteAsync("UPDATE dbo.shop SET databaseprovisioningstatus=2 WHERE id=@shop; UPDATE dbo.shopapplication SET status=2 WHERE shopid=@shop",new{shop});
        var service=new CommunityCaptainService(Configuration,new CommunityUnusedHttpClients());
        ClaimsPrincipal User(Guid person)=>new(new ClaimsIdentity(new[]{new Claim("global_person_id",person.ToString()),new Claim(ClaimTypes.Role,"Registered")}.Concat(person==admin?[new Claim(ClaimTypes.Role,"PlatformAdministrators")]:Array.Empty<Claim>()),"test"));
        var created=await service.Create(User(admin),new(){Name="名片模板隔离小区",Text="测试"},ct);
        async Task Send(Guid person,CommunityCommand command){var d=(await service.Read(User(admin),ct)).Districts.Single(d=>d.Id==created.Id);await service.Command(User(person),created.Id,command with{Version=d.Version},ct);}
        await Send(admin,new(){Action="appoint",PersonId=captain,Text="正式任命"});
        await Send(admin,new(){Action="shop",ShopId=shop,Text="关联店铺"});
        var before=(await Repository.ReadPublicShopCardsAsync(shop,1,ct)).Items.Single();
        var style=await Repository.SaveCardStyleAsync(shop,new("plain-cyan"),owner,ct);
        Assert.AreEqual("plain-cyan",(await Repository.ReadCardStyleAsync(shop,ct)).TemplateId);
        Assert.AreEqual(403,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SaveCardStyleAsync(shop,new("spring",style.Revision),other,ct))).StatusCode);
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SaveCardStyleAsync(shop,new("spring",0),owner,ct))).StatusCode);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SaveCardStyleAsync(shop,new("<bad>",style.Revision),owner,ct))).StatusCode);
        var start=DateTimeOffset.UtcNow.AddHours(1);var end=start.AddDays(2);
        await Send(captain,new(){Action="card-theme",CardTheme=new("festival-red",start,end)});
        Assert.AreEqual("plain-cyan",(await Repository.EffectiveCardStyleAsync(shop,ct,start.AddSeconds(-1))).Id);
        Assert.AreEqual("festival-red",(await Repository.EffectiveCardStyleAsync(shop,ct,start)).Id);
        Assert.AreEqual("plain-cyan",(await Repository.EffectiveCardStyleAsync(shop,ct,end)).Id);
        Assert.AreEqual(before,(await Repository.ReadPublicShopCardsAsync(shop,1,ct)).Items.Single());
        Assert.AreEqual(403,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Send(other,new(){Action="card-theme",CardTheme=null}))).StatusCode);
        await Send(captain,new(){Action="card-theme",CardTheme=null});
        Assert.AreEqual("plain-cyan",(await Repository.EffectiveCardStyleAsync(shop,ct,start)).Id);
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM community.audit WHERE district_id=@id AND action='card-theme'",new{id=created.Id}));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.shop_card_style_audit WHERE shop_id=@shop",new{shop}));
        // 共享隔离库：停用本用例小区（保留审计行），避免残留活跃团长小区使后续用例的团长计数断言失败。
        await db.ExecuteAsync("UPDATE community.district SET document=jsonb_set(document,'{active}','false') WHERE id=@id",new{id=created.Id});
    }
}
