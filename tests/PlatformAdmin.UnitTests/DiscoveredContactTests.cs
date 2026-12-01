using Dapper;
using eShop.Chat;
using eShop.PlatformAdmin.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task DiscoveryUsesConsentWithoutCreatingDevicesOrShopChatConversations()
    {
        var ct=CancellationToken.None;var first=await OwnerAsync();var second=await OwnerAsync();var outsider=await OwnerAsync();
        var a=first.ToString("D");var b=second.ToString("D");var target=new ContactDiscoveryRecipient(b,second,"发现对象");
        var request=await Repository.RequestDiscoveredContactAsync(target,a,first,"发现发起方",ct);
        Assert.AreEqual("Pending",request.State);
        Assert.AreEqual(request.Id,(await Repository.RequestDiscoveredContactAsync(target,a,first,"发现发起方",ct)).Id);
        Assert.IsEmpty(await Repository.ContactsAsync(outsider.ToString("D"),ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.WitnessCasesAsync(request.Id,a,first,ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.DecideContactAsync(new(request.Id,true),outsider.ToString("D"),outsider,ct));
        await Repository.DecideContactAsync(new(request.Id,true),b,second,ct);
        Assert.AreEqual("Accepted",(await Repository.ContactsAsync(a,ct)).Single().State);
        Assert.AreEqual("Accepted",(await Repository.ContactsAsync(b,ct)).Single().State);
        Assert.IsEmpty(await Repository.WitnessCasesAsync(request.Id,a,first,ct));
        await using var db=new NpgsqlConnection(ConnectionString);await db.OpenAsync(ct);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformContactOlmDevice WHERE ContactId=@id",new{id=request.Id}));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformChatConversation WHERE CustomerSubject IN (@a,@b)",new{a,b}));
    }
}
