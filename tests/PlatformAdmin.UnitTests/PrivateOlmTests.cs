using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.Chat;
using eShop.PlatformAdmin.API;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task PrivateOlmRequiresConsentAndNeitherPersistsNorQueuesPackets()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        var personA = await OwnerAsync();
        var personB = Guid.NewGuid(); // A registered Identity customer does not need a platform staff Person row.
        var a = personA.ToString("D");
        var b = personB.ToString("D");
        var repository = Repository;
        var contact = await repository.ShareContactAsync(a,personA,"Sender",b,"Recipient",ct);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.OlmStateAsync(contact.Id,a,personA,ct));
        await repository.DecideContactAsync(new(contact.Id,true),b,personB,ct);

        await using var app = await TestAppAsync(network:true);
        using var alice = Client(a,personA);
        using var bob = Client(b,personB);
        using var stranger = Client("unrelated",Guid.NewGuid());
        var stateA = await repository.OlmStateAsync(contact.Id,a,personA,ct);
        var stateB = await repository.OlmStateAsync(contact.Id,b,personB,ct);
        var deviceA = Guid.NewGuid().ToString("N");
        var deviceB = Guid.NewGuid().ToString("N");
        var excerptId = Guid.NewGuid();
        ChatExcerptLine[] lines = [new(Guid.NewGuid(),true,"周五送达 😀"),new(Guid.NewGuid(),false,"确认，下午收货\n谢谢")];
        var digest = ChatExcerptWitness.Digest(contact.Id,excerptId,lines);
        var excerptStart = new {device=deviceA, peer=deviceB, id=excerptId, digest, count=lines.Length};
        var curveA = new string('A',43);
        var curveB = new string('B',43);
        object Packet() => new {
            device = deviceA, peer = deviceB, type = "m.room.encrypted",
            content = new Dictionary<string,object> {
                ["algorithm"] = "m.olm.v1.curve25519-aes-sha2", ["sender_key"] = curveA,
                ["org.matrix.msgid"] = Guid.NewGuid().ToString("D"),
                ["ciphertext"] = new Dictionary<string,object> {[curveB] = new {type = 0, body = new string('A',80)}}
            }
        };
        await PutKeys(alice,stateA.OwnUser,deviceA,curveA);
        await PutKeys(bob,stateB.OwnUser,deviceB,curveB);
        using var forbidden = await stranger.PostAsJsonAsync(Url("state"),new {},ct);
        Assert.AreEqual(HttpStatusCode.NotFound,forbidden.StatusCode);
        using var premature = await alice.PostAsJsonAsync(Url("send"),Packet(),ct);
        Assert.AreEqual(HttpStatusCode.Conflict,premature.StatusCode);
        using var unverified = await alice.PostAsJsonAsync(Url("excerpt-start"),excerptStart,ct);
        Assert.AreEqual(HttpStatusCode.Conflict,unverified.StatusCode);
        await repository.MarkOlmVerifiedAsync(contact.Id,a,personA,deviceA,deviceB,ct);
        await repository.MarkOlmVerifiedAsync(contact.Id,b,personB,deviceB,deviceA,ct);

        // One-time keys aren't handed out again on a request retry or repeated upload.
        var claimed = await repository.ClaimOlmKeyAsync(contact.Id,a,personA,deviceA,deviceB,ct);
        Assert.IsTrue(claimed.TryGetProperty("signed_curve25519:AAAA",out _));
        await PutKeys(bob,stateB.OwnUser,deviceB,curveB);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
            repository.ClaimOlmKeyAsync(contact.Id,a,personA,deviceA,deviceB,ct));
        using var offline = await alice.PostAsJsonAsync(Url("send"),Packet(),ct);
        Assert.IsFalse(await offline.Content.ReadFromJsonAsync<bool>(ct));
        var relay = new PrivateOlmRelay();
        var frame = new PrivateOlmEvent("m.room.encrypted",stateA.OwnUser,JsonSerializer.SerializeToElement(new {test = true}));
        Assert.IsFalse(relay.Deliver(contact.Id,true,deviceB,frame));
        var waiting = relay.ReceiveAsync(contact.Id,true,deviceB,b,ct);
        Assert.IsTrue(relay.IsListening(contact.Id,true,deviceB));
        Assert.IsFalse(relay.Deliver(contact.Id,true,deviceA,frame));
        Assert.IsTrue(relay.Deliver(contact.Id,true,deviceB,frame));
        Assert.AreEqual(frame,(await waiting).Event);
        Assert.IsFalse(relay.Deliver(contact.Id,true,deviceB,frame));
        Assert.IsEmpty(await repository.WitnessCasesAsync(contact.Id,a,personA,ct));

        using var started = await alice.PostAsJsonAsync(Url("excerpt-start"),excerptStart,ct);
        started.EnsureSuccessStatusCode();
        var pending = (await started.Content.ReadFromJsonAsync<ChatExcerptCase>(ct))!;
        Assert.AreEqual("Pending",pending.State);
        Assert.IsTrue(pending.InitiatedByMe);
        using var listed = await bob.PostAsJsonAsync(Url("excerpt-list"),new {device=deviceB,peer=deviceA},ct);
        listed.EnsureSuccessStatusCode();
        var incoming = (await listed.Content.ReadFromJsonAsync<ChatExcerptCase[]>(ct))!.Single();
        Assert.IsFalse(incoming.InitiatedByMe);
        Assert.AreEqual(pending.Id,incoming.Id);
        using var before = await bob.PostAsJsonAsync(Url("excerpt-receipt"),new {device=deviceB,peer=deviceA,id=excerptId},ct);
        Assert.AreEqual(HttpStatusCode.Conflict,before.StatusCode);
        using var self = await alice.PostAsJsonAsync(Url("excerpt-confirm"),new {device=deviceA,peer=deviceB,id=excerptId,lines},ct);
        Assert.AreEqual(HttpStatusCode.Forbidden,self.StatusCode);
        using var mismatch = await bob.PostAsJsonAsync(Url("excerpt-confirm"),new {device=deviceB,peer=deviceA,id=excerptId,
            lines=new[]{lines[0] with {Text="周六送达"},lines[1]}},ct);
        Assert.AreEqual(HttpStatusCode.Conflict,mismatch.StatusCode);
        await using var db = new NpgsqlConnection(ConnectionString);
        var savedBefore = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT count(*)::int FROM dbo.PlatformChatExcerptWitness WHERE Id=@excerptId
                AND (Excerpt IS NOT NULL OR ConfirmedBy IS NOT NULL OR ConfirmedOnUtc IS NOT NULL)
            """,new {excerptId},cancellationToken:ct));
        Assert.AreEqual(0,savedBefore);

        var confirmation = new {device=deviceB,peer=deviceA,id=excerptId,lines};
        using var confirmed = await bob.PostAsJsonAsync(Url("excerpt-confirm"),confirmation,ct);
        using var repeated = await bob.PostAsJsonAsync(Url("excerpt-confirm"),confirmation,ct);
        confirmed.EnsureSuccessStatusCode();
        repeated.EnsureSuccessStatusCode();
        Assert.AreEqual(await confirmed.Content.ReadFromJsonAsync<ChatExcerptCase>(ct),
            await repeated.Content.ReadFromJsonAsync<ChatExcerptCase>(ct));
        using var aliceReceipt = await alice.PostAsJsonAsync(Url("excerpt-receipt"),new {device=deviceA,peer=deviceB,id=excerptId},ct);
        using var bobReceipt = await bob.PostAsJsonAsync(Url("excerpt-receipt"),new {device=deviceB,peer=deviceA,id=excerptId},ct);
        using var strangerReceipt = await stranger.PostAsJsonAsync(Url("excerpt-receipt"),new {device=deviceB,peer=deviceA,id=excerptId},ct);
        Assert.AreEqual(HttpStatusCode.NotFound,strangerReceipt.StatusCode);
        var seenByAlice = (await aliceReceipt.Content.ReadFromJsonAsync<ChatExcerptReceipt>(ct))!;
        var seenByBob = (await bobReceipt.Content.ReadFromJsonAsync<ChatExcerptReceipt>(ct))!;
        CollectionAssert.AreEqual(lines,seenByAlice.Lines);
        CollectionAssert.AreEqual(lines,seenByBob.Lines);
        Assert.AreEqual("Witnessed",seenByAlice.Case.State);
        Assert.AreEqual(seenByAlice.Case.ConfirmedOnUtc,seenByBob.Case.ConfirmedOnUtc);

        HttpClient Client(string actor,Guid person)
        {
            var client = new HttpClient(new SocketsHttpHandler{UseProxy=false}) {BaseAddress = new Uri(app.Urls.Single())};
            client.DefaultRequestHeaders.Add("X-Test-User","customer");
            client.DefaultRequestHeaders.Add("X-Test-Subject",actor);
            client.DefaultRequestHeaders.Add("X-Test-Person",person.ToString());
            client.DefaultRequestHeaders.Authorization = new("Bearer","customer-token");
            return client;
        }

        string Url(string action) => $"/api/messages/chats/contacts/{contact.Id:D}/olm/{action}";

        async Task PutKeys(HttpClient client,string user,string device,string curve)
        {
            var signatures = new Dictionary<string,Dictionary<string,string>> {
                [user] = new() {["ed25519:"+device] = new string('A',86)}
            };
            var keys = new Dictionary<string,object> {
                ["device_keys"] = new {user_id = user, device_id = device, algorithms = new[]{"m.olm.v1.curve25519-aes-sha2"},
                    keys = new Dictionary<string,string> {["curve25519:"+device] = curve,["ed25519:"+device] = curve}, signatures},
                ["one_time_keys"] = new Dictionary<string,object> {["signed_curve25519:AAAA"] = new {key = curve, signatures}}
            };
            using var result = await client.PostAsJsonAsync(Url("keys"),new {device, upload = keys},ct);
            result.EnsureSuccessStatusCode();
        }
    }
}
