using Dapper;
using eShop.PlatformAdmin.API;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task FormalLetterUsesAcceptedContactIdentityRatherThanDisplayNameAndRejectsContextChanges()
    {
        var f=await MailboxFixtureAsync();var r=Repository;var ct=CancellationToken.None;
        Assert.AreEqual(f.BActor,await r.FormalLetterRecipientAsync(f.Id,f.AActor,f.APerson,ct));
        var request=new SendPlatformMessage(Guid.NewGuid(),"任意昵称，不作为账号","正式通知","由已同意联系人编号投递",ExpectedSenderSubject:f.AActor,ContactId:f.Id);
        await r.SendMessagesAsync(request,f.AActor,[f.BActor],"店主",ct,f.APerson);
        await r.SendMessagesAsync(request with{RecipientUserName="另一个昵称"},f.AActor,[f.BActor],"店主",ct,f.APerson);
        Assert.HasCount(1,await r.GetMessagesAsync(f.BActor,f.BPerson,ct));
        Assert.IsEmpty(await r.GetMessagesAsync("mallory",Guid.NewGuid(),ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.SendMessagesAsync(request with{Id=Guid.NewGuid()},f.AActor,[f.AActor],"店主",ct,f.APerson));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.SendMessagesAsync(request with{Id=Guid.NewGuid()},f.AActor,[f.BActor],"店主",ct,Guid.NewGuid()));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.SendMessagesAsync(request with{Id=Guid.NewGuid(),ShopId=1},f.AActor,[f.BActor],"店主",ct,f.APerson));
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.PlatformContactRequest SET State='Pending' WHERE Id=@id",new {id=f.Id});
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.FormalLetterRecipientAsync(f.Id,f.AActor,f.APerson,ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.SendMessagesAsync(request with{Id=Guid.NewGuid()},f.AActor,[f.BActor],"店主",ct,f.APerson));
    }
}
