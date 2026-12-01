using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task InboxCleanupOnlyRemovesOwnSelectedMessagesAndUpdatesUnreadCount()
    {
        var request=new SendPlatformMessage(Guid.NewGuid(),"first|second","清理测试","正文",[new("资料.txt",[1,2])]);
        await Repository.SendMessagesAsync(request,"cleanup-sender",["cleanup-first","cleanup-second"],"sender",CancellationToken.None);
        var first=(await Repository.GetMessagesAsync("cleanup-first",null,CancellationToken.None)).Single(x=>x.Subject=="清理测试");
        var second=(await Repository.GetMessagesAsync("cleanup-second",null,CancellationToken.None)).Single(x=>x.Subject=="清理测试");
        var file=(await Repository.GetMessageThreadAsync(first.ThreadId,"cleanup-first",null,CancellationToken.None)).Single().Attachments.Single();
        var count=await Repository.ClearMessageInboxAsync(new([first.Id,second.Id]),"cleanup-first",null,CancellationToken.None);
        Assert.AreEqual(0,count.Count);Assert.HasCount(0,await Repository.GetMessagesAsync("cleanup-first",null,CancellationToken.None));
        Assert.AreEqual(1,(await Repository.GetUnreadMessagesAsync("cleanup-second",null,CancellationToken.None)).Count);
        Assert.IsNull(await Repository.GetMessageAttachmentAsync(file.Id,"cleanup-first",null,CancellationToken.None));
        Assert.IsNotNull(await Repository.GetMessageAttachmentAsync(file.Id,"cleanup-sender",null,CancellationToken.None));
        var denied=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.GetMessageThreadAsync(first.ThreadId,"cleanup-first",null,CancellationToken.None));Assert.AreEqual(404,denied.StatusCode);
        await Repository.ClearMessageInboxAsync(new([],true),"cleanup-second",null,CancellationToken.None);
        Assert.AreEqual(1,(await Repository.GetUnreadMessagesAsync("cleanup-second",null,CancellationToken.None)).Count);
        await Repository.ReadMessageThreadAsync(second.ThreadId,"cleanup-second",null,CancellationToken.None);
        await Repository.ClearMessageInboxAsync(new([],true),"cleanup-second",null,CancellationToken.None);
        Assert.HasCount(0,await Repository.GetMessagesAsync("cleanup-second",null,CancellationToken.None));
    }
    [TestMethod]
    public void RecipientSeparatorsTrimAndDeduplicateNames()
    {
        CollectionAssert.AreEqual(new[]{"alice","bob","carol","dave"},MessageRecipientNames.Parse(" alice，bob / carol|dave， ALICE / "));
    }

    private sealed class MultiRecipientHandler:HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.Method==HttpMethod.Get)return new(HttpStatusCode.NoContent);
            var body=await request.Content!.ReadFromJsonAsync<Dictionary<string,string>>(ct);
            var name=body!["userName"];
            return name=="missing"?new(HttpStatusCode.NotFound):new(HttpStatusCode.OK){Content=JsonContent.Create(new PlatformMessageAccess.Recipient("account-"+name,name))};
        }
    }
    [TestMethod]
    public async Task MultipleRecipientsReceiveIndependentConversationsAndPrivateAttachmentsOnce()
    {
        await using var app=await TestAppAsync(messageAccessHandler:new MultiRecipientHandler());using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","customer");client.DefaultRequestHeaders.Add("X-Test-Subject","multi-sender");
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var request=new SendPlatformMessage(Guid.NewGuid(),"alice，bob/alice|carol","群发标题","正文",[new("photo.png",[137,80,78,71]),new("资料.txt",[65,66])]);
        using var sent=await client.PostAsJsonAsync("/api/messages",request);Assert.AreEqual(HttpStatusCode.OK,sent.StatusCode);
        using var retried=await client.PostAsJsonAsync("/api/messages",request);Assert.AreEqual(HttpStatusCode.OK,retried.StatusCode);
        var threads=new HashSet<Guid>();
        foreach(var name in new[]{"alice","bob","carol"})
        {
            var subject="account-"+name;
            var incoming=(await Repository.GetMessagesAsync(subject,null,CancellationToken.None)).Single(x=>x.Subject=="群发标题");
            Assert.IsTrue(threads.Add(incoming.ThreadId));
            var conversation=await Repository.GetMessageThreadAsync(incoming.ThreadId,subject,null,CancellationToken.None);
            Assert.HasCount(2,conversation.Single().Attachments);
            var attachment=conversation.Single().Attachments[0];
            var file=await Repository.GetMessageAttachmentAsync(attachment.Id,subject,null,CancellationToken.None);
            Assert.IsNotNull(file);Assert.AreEqual(attachment.FileName,file.FileName);
            Assert.IsNotNull(await Repository.GetMessageAttachmentAsync(attachment.Id,"multi-sender",null,CancellationToken.None));
            Assert.IsNull(await Repository.GetMessageAttachmentAsync(attachment.Id,"outsider",null,CancellationToken.None));
            var other=name=="alice"?"account-bob":"account-alice";
            Assert.IsNull(await Repository.GetMessageAttachmentAsync(attachment.Id,other,null,CancellationToken.None));
            await Repository.ReplyMessageAsync(incoming.Id,new(Guid.NewGuid(),"仅回复发件人"),subject,null,name,CancellationToken.None);
        }
        using var changed=await client.PostAsJsonAsync("/api/messages",request with{Attachments=[new("不同.txt",[1])]});
        Assert.AreEqual(HttpStatusCode.Conflict,changed.StatusCode);
    }
    [TestMethod]
    public async Task OneInvalidRecipientStopsWholeSendAndAttachmentCannotBeFetchedByOtherUser()
    {
        await using var app=await TestAppAsync(messageAccessHandler:new MultiRecipientHandler());using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","customer");client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var request=new SendPlatformMessage(Guid.NewGuid(),"valid|missing","全部不发","正文");
        using var response=await client.PostAsJsonAsync("/api/messages",request);Assert.AreEqual(HttpStatusCode.BadRequest,response.StatusCode);
        Assert.IsFalse((await Repository.GetMessagesAsync("account-valid",null,CancellationToken.None)).Any(x=>x.Id==request.Id));
        using var attachment=await client.GetAsync($"/api/messages/attachments/{Guid.NewGuid()}");Assert.AreEqual(HttpStatusCode.NotFound,attachment.StatusCode);
    }
    [TestMethod]
    public async Task TotalLimitIsPersistedAndCheckedBeforeAnyDelivery()
    {
        var settings=await Repository.GetMessageSettingsAsync(CancellationToken.None);
        try
        {
            await Repository.SetMessageSettingsAsync(new(1048576),CancellationToken.None);
            Assert.AreEqual(1048576L,(await Repository.GetMessageSettingsAsync(CancellationToken.None)).MaxAttachmentBytes);
            var request=new SendPlatformMessage(Guid.NewGuid(),"limit-owner","附件上限","正文",[new("a.txt",new byte[600000]),new("b.txt",new byte[600000])]);
            var error=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SendMessagesAsync(request,"sender",["limit-owner","limit-other"],"sender",CancellationToken.None));
            Assert.AreEqual(400,error.StatusCode);Assert.AreEqual(0,(await Repository.GetUnreadMessagesAsync("limit-owner",null,CancellationToken.None)).Count);
            await Repository.SetMessageSettingsAsync(new(2097152),CancellationToken.None);
            await Repository.SendMessagesAsync(request,"sender",["limit-owner","limit-other"],"sender",CancellationToken.None);
            Assert.AreEqual(1,(await Repository.GetUnreadMessagesAsync("limit-owner",null,CancellationToken.None)).Count);
        }
        finally{await Repository.SetMessageSettingsAsync(settings,CancellationToken.None);}
    }
    [TestMethod]
    public async Task OnlyPlatformAdministratorCanChangeAttachmentSettings()
    {
        await using var app=await TestAppAsync();using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","customer");client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        using var denied=await client.PutAsJsonAsync("/api/messages/settings",new MessageSettings(1048576));Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        var actor=await OwnerAsync();await using var connection=new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING;",new{actor});
        client.DefaultRequestHeaders.Remove("X-Test-User");client.DefaultRequestHeaders.Add("X-Test-User","admin");client.DefaultRequestHeaders.Add("X-Test-Person",actor.ToString());
        var settings=await Repository.GetMessageSettingsAsync(CancellationToken.None);
        try
        {
            using var saved=await client.PutAsJsonAsync("/api/messages/settings",new MessageSettings(2097152));Assert.AreEqual(HttpStatusCode.OK,saved.StatusCode);
            using var invalid=await client.PutAsJsonAsync("/api/messages/settings",new MessageSettings(0));Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
        }
        finally{await Repository.SetMessageSettingsAsync(settings,CancellationToken.None);}
    }
}
