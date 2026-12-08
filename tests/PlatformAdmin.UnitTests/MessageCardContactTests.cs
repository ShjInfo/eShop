using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.Community;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task CardMessagesResolveCurrentOwnerOrCaptainAndRejectChangedRecipient()
    {
        var ct=CancellationToken.None;var owner=await OwnerAsync();var captain=await OwnerAsync();var replacement=await OwnerAsync();
        var application=await Repository.SubmitApplicationAsync("card-owner-"+Guid.NewGuid(),Submit(),ct);
        var approved=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(owner),"通过"),true,ct);var shop=approved.ShopId!.Value;
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.shop SET databaseprovisioningstatus=2 WHERE id=@shop; UPDATE dbo.shopapplication SET status=2 WHERE shopid=@shop",new{shop});
        var district=new CommunityDistrict{Name="留言测试小区",CaptainId=captain,CaptainName="测试团长"};
        await db.ExecuteAsync("INSERT INTO community.district(id,document) VALUES(@Id,CAST(@document AS jsonb))",new{district.Id,document=JsonSerializer.Serialize(district,new JsonSerializerOptions(JsonSerializerDefaults.Web))});
        try
        {
        await using var app=await TestAppAsync();using var client=app.GetTestClient();client.DefaultRequestHeaders.Add("X-Test-User","customer");client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var target=(await client.GetFromJsonAsync<MessageCardContact>($"/api/messages/contact-targets/shops/{shop}"))!;Assert.AreEqual(owner,target.PersonId);
        var shopMessage=new SendPlatformMessage(Guid.NewGuid(),"forged-user","店铺留言","送货咨询",ShopId:shop,ExpectedSenderSubject:"endpoint-test-user",ExpectedRecipientPerson:owner);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PostAsJsonAsync("/api/messages",shopMessage)).StatusCode);
        Assert.AreEqual(1,(await Repository.GetMessagesAsync(application.ApplicantSubject,null,ct)).Count);
        var captainTarget=(await client.GetFromJsonAsync<MessageCardContact>($"/api/messages/contact-targets/districts/{district.Id}"))!;Assert.AreEqual(captain,captainTarget.PersonId);
        var message=new SendPlatformMessage(Guid.NewGuid(),"forged-user","小区留言","便民服务咨询",ExpectedSenderSubject:"endpoint-test-user",DistrictId:district.Id,ExpectedRecipientPerson:captain);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PostAsJsonAsync("/api/messages",message)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PostAsJsonAsync("/api/messages",message)).StatusCode);
        var inbox=await Repository.GetMessagesAsync("captain-account",captain,ct);Assert.AreEqual(1,inbox.Count);
        district.CaptainId=replacement;
        await db.ExecuteAsync("UPDATE community.district SET document=CAST(@document AS jsonb) WHERE id=@Id",new{district.Id,document=JsonSerializer.Serialize(district,new JsonSerializerOptions(JsonSerializerDefaults.Web))});
        Assert.AreEqual(HttpStatusCode.Conflict,(await client.PostAsJsonAsync("/api/messages",message with{Id=Guid.NewGuid()})).StatusCode);
        Assert.AreEqual(0,(await Repository.GetMessagesAsync("replacement",replacement,ct)).Count);
        var publicCard=(await Repository.ReadPublicShopCardsAsync(shop,1,ct)).Items.Single();Assert.IsNull(publicCard.Phone);
        await db.ExecuteAsync("UPDATE dbo.shop SET isdisabled=true WHERE id=@shop",new{shop});
        Assert.HasCount(0,(await Repository.ReadPublicShopCardsAsync(shop,1,ct)).Items);
        Assert.AreEqual(HttpStatusCode.Conflict,(await client.GetAsync($"/api/messages/contact-targets/shops/{shop}")).StatusCode);
        }
        finally
        {
            // 共享隔离库：清理本用例小区，避免残留活跃小区影响其他用例的治理规则判定。
            await db.ExecuteAsync("DELETE FROM community.district WHERE id=@Id",new{district.Id});
        }
    }
}
