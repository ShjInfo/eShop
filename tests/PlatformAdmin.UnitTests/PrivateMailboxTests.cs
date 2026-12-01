using System.Text.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task PrivateMailboxRequiresBothConsentsVerifiedDevicesAndRecipientAcknowledgement()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));var ct=timeout.Token;
        var ap=await OwnerAsync();var bp=Guid.NewGuid();var a=ap.ToString();var b=bp.ToString();
        var r=Repository;var contact=await r.ShareContactAsync(a,ap,"A",b,"B",ct);
        await r.DecideContactAsync(new(contact.Id,true),b,bp,ct);
        var da=Guid.NewGuid().ToString("N");var dbid=Guid.NewGuid().ToString("N");
        var ca=new string('A',43);var cb=new string('B',43);
        var sa=await r.OlmStateAsync(contact.Id,a,ap,ct);var sb=await r.OlmStateAsync(contact.Id,b,bp,ct);
        await r.UploadOlmKeysAsync(contact.Id,a,ap,da,MailboxKeys(sa.OwnUser,da,ca),ct);
        await r.UploadOlmKeysAsync(contact.Id,b,bp,dbid,MailboxKeys(sb.OwnUser,dbid,cb),ct);
        var policy=await r.PrivateDeliveryPolicyAsync(contact.Id,a,ap,ct);
        Assert.IsFalse(policy.Own.AllowSend);Assert.IsFalse(policy.Own.AllowReceive);Assert.IsFalse(policy.PeerAllowsReceive);
        var mail=Guid.NewGuid();
        Task<object> A(string action,object value)=>r.PrivateMailboxActionAsync(contact.Id,action,a,ap,da,dbid,JsonSerializer.SerializeToElement(value),ct);
        Task<object> B(string action,object value)=>r.PrivateMailboxActionAsync(contact.Id,action,b,bp,dbid,da,JsonSerializer.SerializeToElement(value),ct);
        var begin=new {mailId=mail,packetCount=2};
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>A("mail-begin",begin));
        await r.MarkOlmVerifiedAsync(contact.Id,a,ap,da,dbid,ct);await r.MarkOlmVerifiedAsync(contact.Id,b,bp,dbid,da,ct);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>A("mail-begin",begin));
        var prefs=JsonSerializer.SerializeToElement(new {allowSend=true,allowReceive=false,revision=0,consentVersion=1});
        await r.SavePrivateDeliveryAsync(contact.Id,a,ap,prefs,ct);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.SavePrivateDeliveryAsync(contact.Id,a,ap,prefs,ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>A("mail-begin",begin));
        await r.SavePrivateDeliveryAsync(contact.Id,b,bp,JsonSerializer.SerializeToElement(new {allowSend=false,allowReceive=true,revision=0,consentVersion=1}),ct);
        await A("mail-begin",begin);await A("mail-begin",begin);
        // Changing the recipient's setting stops NEW acceptance, not the already accepted upload.
        await r.SavePrivateDeliveryAsync(contact.Id,b,bp,JsonSerializer.SerializeToElement(new {allowSend=false,allowReceive=false,revision=1,consentVersion=1}),ct);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>A("mail-begin",new {mailId=Guid.NewGuid(),packetCount=1}));
        var first=MailboxCipher(ca,cb,"packet-1");var second=MailboxCipher(ca,cb,"packet-2");
        var put=new {mailId=mail,packets=new[]{new {position=0,content=first}}};
        await A("mail-put",put);await A("mail-put",put);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>A("mail-put",new {mailId=mail,packets=new[]{new {position=0,content=second}}}));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>A("mail-commit",new {mailId=mail}));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>A("mail-put",new {mailId=mail,packets=new[]{new {position=1,content=new {text="must-never-persist"}}}}));
        await A("mail-put",new {mailId=mail,packets=new[]{new {position=1,content=second}}});
        var queued=JsonSerializer.SerializeToElement(await A("mail-commit",new {mailId=mail}),new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.AreEqual("Queued",queued.GetProperty("state").GetString());
        await A("mail-commit",new {mailId=mail});
        var directory=(await r.MessageDirectoryAsync(b,bp,ct)).Single(x=>x.ContactId==contact.Id);
        Assert.IsTrue(directory.Unread);Assert.AreEqual("加密留言 · 待领取",directory.Preview);Assert.IsNull(directory.ThreadId);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>A("mail-ack",new {mailId=mail}));
        var inbox=JsonSerializer.SerializeToElement(await B("mail-list",new {}));Assert.AreEqual(1,inbox.GetArrayLength());
        await B("mail-fetch",new {mailId=mail,position=0});await B("mail-fetch",new {mailId=mail,position=0});
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.PrivateMailboxActionAsync(contact.Id,"mail-fetch","stranger",Guid.NewGuid(),dbid,da,JsonSerializer.SerializeToElement(new {mailId=mail,position=0}),ct));
        await using var db=new NpgsqlConnection(ConnectionString);await db.OpenAsync(ct);
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformPrivateMailboxPacket WHERE MailboxId=@mail",new {mail}));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>B("mail-ack",new {mailId=mail}));
        var receipt=MailboxCipher(cb,ca,"receipt-1");
        await B("mail-ack",new {mailId=mail,content=receipt});await B("mail-ack",new {mailId=mail,content=receipt});
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformPrivateMailboxPacket WHERE MailboxId=@mail",new {mail}));
        var delivered=JsonSerializer.SerializeToElement(await A("mail-status",new {mailId=mail}),new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.AreEqual("Delivered",delivered.GetProperty("state").GetString());
        Assert.AreEqual("m.room.encrypted",delivered.GetProperty("receipt").GetProperty("type").GetString());
        Assert.IsFalse(delivered.GetProperty("deliveredOnUtc").ValueKind==JsonValueKind.Null);
        Assert.IsEmpty(await r.WitnessCasesAsync(contact.Id,a,ap,ct));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformChatExcerptWitness WHERE ContactId=@id AND Excerpt IS NOT NULL",new {id=contact.Id}));
        // Expiry removes ciphertext; retrying an expired mailbox never recreates it.
        await r.SavePrivateDeliveryAsync(contact.Id,b,bp,JsonSerializer.SerializeToElement(new {allowSend=false,allowReceive=true,revision=2,consentVersion=1}),ct);
        var exp=Guid.NewGuid();await A("mail-begin",new {mailId=exp,packetCount=1});
        await A("mail-put",new {mailId=exp,packets=new[]{new {position=0,content=first}}});
        await db.ExecuteAsync("UPDATE dbo.PlatformPrivateMailbox SET ExpiresOnUtc=clock_timestamp()-interval '1 minute' WHERE Id=@exp",new {exp});
        var expired=JsonSerializer.SerializeToElement(await A("mail-status",new {mailId=exp}),new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.AreEqual("Expired",expired.GetProperty("state").GetString());
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformPrivateMailboxPacket WHERE MailboxId=@exp",new {exp}));
        await db.ExecuteAsync("UPDATE dbo.PlatformContactOlmDevice SET Verified=false WHERE ContactId=@id",new {id=contact.Id});
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>B("mail-list",new {}));
    }

    private static JsonElement MailboxCipher(string sender,string recipient,string msgid)=>JsonSerializer.SerializeToElement(new Dictionary<string,object>{
        ["algorithm"]="m.olm.v1.curve25519-aes-sha2",["sender_key"]=sender,["org.matrix.msgid"]=msgid,
        ["ciphertext"]=new Dictionary<string,object>{[recipient]=new {type=0,body=new string('A',80)}}});
    private static JsonElement MailboxKeys(string user,string device,string curve)=>JsonSerializer.SerializeToElement(new {
        device_keys=new {user_id=user,device_id=device,algorithms=new[]{"m.olm.v1.curve25519-aes-sha2"},
            keys=new Dictionary<string,string>{["curve25519:"+device]=curve,["ed25519:"+device]=curve},
            signatures=new Dictionary<string,Dictionary<string,string>>{[user]=new(){["ed25519:"+device]=new string('A',86)}}}});
}
