using Dapper;
using eShop.Chat;
using eShop.PlatformAdmin.API;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task ShopContactPreviewDoesNotWriteAndRequestPinsCurrentOwnerUntilRecipientConsents()
    {
        var ct=CancellationToken.None;var owner=await OwnerAsync();var customer=await OwnerAsync();var stranger=await OwnerAsync();
        var subject="contact-owner-"+Guid.NewGuid();var actor=customer.ToString("D");
        var application=await Repository.SubmitApplicationAsync(subject,Submit(),ct);
        var approved=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(owner),"通过"),true,ct);var shop=approved.ShopId!.Value;
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.shop SET databaseprovisioningstatus=2 WHERE id=@shop;UPDATE dbo.shopapplication SET status=2 WHERE shopid=@shop",new{shop});
        var target=await Repository.ShopContactTargetAsync(shop,actor,customer,ct);
        Assert.AreEqual(owner,target.OwnerPerson);Assert.IsNull(target.Contact);Assert.IsEmpty(await Repository.ContactsAsync(actor,ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.RequestShopContactAsync(shop,new(Guid.NewGuid()),actor,customer,"客户",ct));
        Assert.IsEmpty(await Repository.ContactsAsync(actor,ct));
        var request=await Repository.RequestShopContactAsync(shop,new(owner),actor,customer,"客户",ct);
        Assert.AreEqual("Pending",request.State);Assert.AreEqual(request.Id,(await Repository.RequestShopContactAsync(shop,new(owner),actor,customer,"客户",ct)).Id);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.DecideContactAsync(new(request.Id,true),actor,customer,ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.DecideContactAsync(new(request.Id,true),subject,stranger,ct));
        await Repository.DecideContactAsync(new(request.Id,true),subject,owner,ct);
        Assert.AreEqual("Accepted",(await Repository.ShopContactTargetAsync(shop,actor,customer,ct)).Contact!.State);
        await db.ExecuteAsync("UPDATE dbo.shop SET isdisabled=true WHERE id=@shop",new{shop});
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ShopContactTargetAsync(shop,actor,customer,ct));
    }
}
