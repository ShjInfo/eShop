using System.Text.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    [DataRow(false,false)] [DataRow(false,true)] [DataRow(true,false)] [DataRow(true,true)]
    public async Task PrivateMailboxConsentMatrix(bool send, bool receive)
    {
        var f=await MailboxFixtureAsync();
        await f.Preference(true,send,false,0); await f.Preference(false,false,receive,0);
        var id=Guid.NewGuid();
        if(send&&receive) await f.A("mail-begin",new {mailId=id,packetCount=1});
        else Assert.AreEqual(412,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(
            ()=>f.A("mail-begin",new {mailId=id,packetCount=1}))).StatusCode);
        await using var db=new NpgsqlConnection(ConnectionString);
        Assert.AreEqual(send&&receive?1:0,await db.ExecuteScalarAsync<int>(
            "SELECT count(*)::int FROM dbo.PlatformPrivateMailbox WHERE ContactId=@id",new {id=f.Id}));
        var p=await Repository.PrivateDeliveryPolicyAsync(f.Id,f.BActor,f.BPerson,CancellationToken.None);
        Assert.AreEqual(receive,p.Own.AllowReceive);Assert.IsFalse(p.PeerAllowsReceive);
    }

    [TestMethod]
    [DataRow(false,false)] [DataRow(false,true)] [DataRow(true,false)] [DataRow(true,true)]
    public async Task PrivateMailboxDeviceVerificationMatrix(bool ownVerified,bool peerVerified)
    {
        var f=await MailboxFixtureAsync();
        await f.Preference(true,true,true,0);await f.Preference(false,true,true,0);
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.PlatformContactOlmDevice SET Verified=CASE WHEN Incoming THEN @peerVerified ELSE @ownVerified END WHERE ContactId=@id",
            new {id=f.Id,ownVerified,peerVerified});
        var input=new {mailId=Guid.NewGuid(),packetCount=1};
        if(ownVerified&&peerVerified)await f.A("mail-begin",input);
        else await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>f.A("mail-begin",input));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.PrivateMailboxActionAsync(
            f.Id,"mail-list",f.AActor,f.APerson,"different-device",f.BDevice,JsonSerializer.SerializeToElement(new {}),CancellationToken.None));
    }

    [TestMethod]
    public async Task PrivateMailboxRejectsMalformedInputsWithoutServerErrors()
    {
        var f=await MailboxFixtureAsync();
        foreach(var json in new[]{"{}","{\"allowSend\":true,\"allowReceive\":true}",
            "{\"allowSend\":true,\"allowReceive\":true,\"revision\":\"0\",\"consentVersion\":1}",
            "{\"allowSend\":true,\"allowReceive\":true,\"revision\":0,\"consentVersion\":null}"})
            Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SavePrivateDeliveryAsync(
                f.Id,f.AActor,f.APerson,JsonSerializer.Deserialize<JsonElement>(json),CancellationToken.None))).StatusCode);
        await f.Preference(true,true,true,0);await f.Preference(false,true,true,0);
        var id=Guid.NewGuid();
        foreach(var input in new object[]{new {mailId=id},new {mailId=id,packetCount="1"},new {mailId=id,packetCount=0},new {mailId=id,packetCount=1101}})
            Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>f.A("mail-begin",input))).StatusCode);
        await f.A("mail-begin",new {mailId=id,packetCount=1});
        foreach(var input in new object[]{new {mailId=id},new {mailId=id,packetCount="1"}})
            Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>f.A("mail-begin",input))).StatusCode);
        foreach(var packet in new object[]{new {content=MailboxCipher(new string('A',43),new string('B',43),"x")},new {position="0",content=new {}},new {position=-1,content=new {}}})
            Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>f.A("mail-put",new {mailId=id,packets=new[]{packet}}))).StatusCode);
    }

    [TestMethod]
    public async Task PrivateMailboxBoundsIsolationExpiryAndConcurrentPreferences()
    {
        var f=await MailboxFixtureAsync();await f.Preference(true,true,true,0);await f.Preference(false,true,true,0);
        var conflict=await Task.WhenAll(Enumerable.Range(0,2).Select(async _=>{
            try{await f.Preference(true,true,true,1);return 200;}catch(ShopRegistrationException e){return e.StatusCode;}}));
        CollectionAssert.AreEquivalent(new[]{200,409},conflict);
        var mail=Guid.NewGuid();var cipher=MailboxCipher(new string('A',43),new string('B',43),"isolated");
        await f.A("mail-begin",new {mailId=mail,packetCount=1});
        Assert.AreEqual(0,JsonSerializer.SerializeToElement(await f.B("mail-list",new {})).GetArrayLength());
        await f.A("mail-put",new {mailId=mail,packets=new[]{new {position=0,content=cipher}}});
        foreach(var action in new[]{"mail-put","mail-commit","mail-status","mail-begin"})
            await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>f.B(action,new {mailId=mail,packetCount=1,packets=new[]{new {position=0,content=cipher}}}));
        await f.A("mail-commit",new {mailId=mail});
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>f.A("mail-fetch",new {mailId=mail,position=0}));
        foreach(var position in new object[]{"0",-1,1})
            Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>f.B("mail-fetch",new {mailId=mail,position}))).StatusCode);
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.PlatformPrivateMailbox SET ExpiresOnUtc=clock_timestamp()-interval '1 minute' WHERE Id=@mail",new {mail});
        Assert.AreEqual(0,JsonSerializer.SerializeToElement(await f.B("mail-list",new {})).GetArrayLength());
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>f.B("mail-fetch",new {mailId=mail,position=0}));
        await PlatformAdminRepository.CleanupPrivateMailboxAsync(db,null,CancellationToken.None);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformPrivateMailboxPacket WHERE MailboxId=@mail",new {mail}));
        // Reservations count against the packet quota even before any packet is uploaded.
        foreach(var count in new[]{1100,1100,1100,700})await f.A("mail-begin",new {mailId=Guid.NewGuid(),packetCount=count});
        Assert.AreEqual(429,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>f.A("mail-begin",new {mailId=Guid.NewGuid(),packetCount=1}))).StatusCode);
        var other=await MailboxFixtureAsync();await other.Preference(true,true,true,0);await other.Preference(false,true,true,0);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>other.A("mail-status",new {mailId=mail}));
        // IDs are unguessable, but even an intentional collision across contacts must be a clean conflict.
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>other.A("mail-begin",new {mailId=mail,packetCount=1}))).StatusCode);
        await db.ExecuteAsync("UPDATE dbo.PlatformPrivateMailbox SET ExpiresOnUtc=clock_timestamp()-interval '8 days' WHERE ContactId=@id",new {id=f.Id});
        await PlatformAdminRepository.CleanupPrivateMailboxAsync(db,null,CancellationToken.None);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformPrivateMailbox WHERE ContactId=@id",new {id=f.Id}));
    }

    [TestMethod]
    public async Task PrivateMailboxDailyLimitAndDirectoryPresenceStayAccountBound()
    {
        var f=await MailboxFixtureAsync();await f.Preference(true,true,true,0);await f.Preference(false,true,true,0);
        var ct=CancellationToken.None;var r=Repository;
        var unknown=(await r.MessageDirectoryAsync(f.AActor,f.APerson,ct)).Single(x=>x.ContactId==f.Id);
        Assert.IsTrue(unknown.HasPresence);Assert.IsNull(unknown.LastSeenUtc);
        await r.RecordMessagePresenceAsync(f.BActor,ct);
        var online=(await r.MessageDirectoryAsync(f.AActor,f.APerson,ct)).Single(x=>x.ContactId==f.Id);
        Assert.IsNotNull(online.LastSeenUtc);Assert.IsLessThan(75,(DateTime.UtcNow-online.LastSeenUtc.Value).TotalSeconds);
        await using var db=new NpgsqlConnection(ConnectionString);await db.OpenAsync(ct);
        await db.ExecuteAsync("UPDATE dbo.PlatformMessagePresence SET LastSeenUtc=clock_timestamp()-interval '5 minutes' WHERE Subject=@actor",new {actor=f.BActor});
        var offline=(await r.MessageDirectoryAsync(f.AActor,f.APerson,ct)).Single(x=>x.ContactId==f.Id);
        Assert.IsGreaterThanOrEqualTo(5,(DateTime.UtcNow-offline.LastSeenUtc!.Value).TotalMinutes);
        Assert.IsEmpty(await r.MessageDirectoryAsync("unrelated-"+Guid.NewGuid(),Guid.NewGuid(),ct));
        var id=Guid.NewGuid();await f.A("mail-begin",new {mailId=id,packetCount=1});
        // Delivered receipts also count towards the rolling 24-hour acceptance quota.
        await db.ExecuteAsync("""
            INSERT INTO dbo.PlatformPrivateMailbox(Id,ContactId,Sender,Incoming,SenderDevice,RecipientDevice,PacketCount,State)
            SELECT gen_random_uuid(),ContactId,Sender,Incoming,SenderDevice,RecipientDevice,1,'Delivered'
            FROM dbo.PlatformPrivateMailbox CROSS JOIN generate_series(1,99) WHERE Id=@id
            """,new {id});
        Assert.AreEqual(429,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>f.A("mail-begin",new {mailId=Guid.NewGuid(),packetCount=1}))).StatusCode);
        // Replaying an already accepted reservation consumes no additional quota.
        await f.A("mail-begin",new {mailId=id,packetCount=1});
        Assert.AreEqual(100,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformPrivateMailbox WHERE Sender=@actor",new {actor=f.AActor}));
    }

    private sealed record MailboxFixture(Guid Id,string AActor,Guid APerson,string BActor,Guid BPerson,string ADevice,string BDevice)
    {
        public Task<object> A(string action,object input)=>Repository.PrivateMailboxActionAsync(Id,action,AActor,APerson,ADevice,BDevice,JsonSerializer.SerializeToElement(input),CancellationToken.None);
        public Task<object> B(string action,object input)=>Repository.PrivateMailboxActionAsync(Id,action,BActor,BPerson,BDevice,ADevice,JsonSerializer.SerializeToElement(input),CancellationToken.None);
        public Task<PrivateDeliveryPolicy> Preference(bool a,bool send,bool receive,long revision)=>Repository.SavePrivateDeliveryAsync(
            Id,a?AActor:BActor,a?APerson:BPerson,JsonSerializer.SerializeToElement(new {allowSend=send,allowReceive=receive,revision,consentVersion=1}),CancellationToken.None);
    }
    private static async Task<MailboxFixture> MailboxFixtureAsync()
    {
        var ap=await OwnerAsync();var bp=Guid.NewGuid();var a=ap.ToString();var b=bp.ToString();var r=Repository;var ct=CancellationToken.None;
        var c=await r.ShareContactAsync(a,ap,"A",b,"B",ct);await r.DecideContactAsync(new(c.Id,true),b,bp,ct);
        var da=Guid.NewGuid().ToString("N");var db=Guid.NewGuid().ToString("N");
        var sa=await r.OlmStateAsync(c.Id,a,ap,ct);var sb=await r.OlmStateAsync(c.Id,b,bp,ct);
        await r.UploadOlmKeysAsync(c.Id,a,ap,da,MailboxKeys(sa.OwnUser,da,new string('A',43)),ct);
        await r.UploadOlmKeysAsync(c.Id,b,bp,db,MailboxKeys(sb.OwnUser,db,new string('B',43)),ct);
        await r.MarkOlmVerifiedAsync(c.Id,a,ap,da,db,ct);await r.MarkOlmVerifiedAsync(c.Id,b,bp,db,da,ct);
        return new(c.Id,a,ap,b,bp,da,db);
    }
}
