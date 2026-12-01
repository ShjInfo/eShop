using System.Net;
using System.Text.Json;
using Dapper;
using eShop.Chat;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task InvitationIsReadOnlyExpiresAndStillNeedsRecipientConsent()
    {
        var ct=CancellationToken.None;var owner=await OwnerAsync();var visitor=await OwnerAsync();var actor=visitor.ToString("D");var subject=owner.ToString("D");
        var card=await Repository.IssueContactCardAsync(subject,owner,"邀请人",ct);var id=ContactInvitations.Id(card.Code);
        var preview=await Repository.PublicContactInvitationAsync(id,ct);Assert.IsNotNull(preview);Assert.AreEqual(card.Name,preview.Name);
        await using var app=await TestAppAsync();using var browser=app.GetTestClient();using var publicRead=await browser.GetAsync($"/api/public/contact-invites/{id:D}");
        Assert.AreEqual(HttpStatusCode.OK,publicRead.StatusCode);Assert.Contains("no-store",publicRead.Headers.CacheControl!.ToString());
        using var publicJson=JsonDocument.Parse(await publicRead.Content.ReadAsStringAsync());Assert.AreEqual(2,publicJson.RootElement.EnumerateObject().Count());
        Assert.IsTrue(publicJson.RootElement.TryGetProperty("name",out _));Assert.IsTrue(publicJson.RootElement.TryGetProperty("expiresOnUtc",out _));
        Assert.IsEmpty(await Repository.ContactsAsync(actor,ct));
        var link=ContactInvitations.Link("https://jieshanghui.cn",id);
        Assert.AreEqual(card.Code,(await Repository.PreviewContactCardAsync(link,actor,ct)).Code);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.PreviewContactCardAsync(link,subject,ct));
        var request=await Repository.RequestContactAsync(link,actor,visitor,"客户",ct);Assert.AreEqual("Pending",request.State);
        Assert.AreEqual(request.Id,(await Repository.RequestContactAsync(card.Code,actor,visitor,"客户",ct)).Id);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.DecideContactAsync(new(request.Id,true),actor,visitor,ct));
        await Repository.DecideContactAsync(new(request.Id,true),subject,owner,ct);
        Assert.AreEqual("Accepted",(await Repository.ContactsAsync(actor,ct)).Single().State);
        await using var db=new NpgsqlConnection(ConnectionString);await db.ExecuteAsync("UPDATE dbo.PlatformContactCard SET ExpiresOnUtc=clock_timestamp()-interval '1 second' WHERE Id=@id",new{id});
        Assert.IsNull(await Repository.PublicContactInvitationAsync(id,ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.RequestContactAsync(link,actor,visitor,"客户",ct));
    }
}
