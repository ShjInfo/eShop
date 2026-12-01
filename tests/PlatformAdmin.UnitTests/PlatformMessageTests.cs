using System.Net;
using System.Net.Http.Json;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    private sealed class MessageAccessHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if(request.Method==HttpMethod.Post)
                return Task.FromResult(status==HttpStatusCode.NoContent?new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(new PlatformMessageAccess.Recipient("recipient-account","recipient"))}:new HttpResponseMessage(status));
            Assert.AreEqual("/api/identity/account/messaging-access", request.RequestUri!.AbsolutePath);
            Assert.AreEqual("customer-token", request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    [TestMethod]
    public async Task ComposeByUsernameDeliversOnceAndSupportsUnreadReadAndReply()
    {
        await using var app=await TestAppAsync();using var client=app.GetTestClient();
        var sender="sender-"+Guid.NewGuid();
        client.DefaultRequestHeaders.Add("X-Test-User","customer");client.DefaultRequestHeaders.Add("X-Test-Subject",sender);
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var request=new SendPlatformMessage(Guid.NewGuid(),"recipient","普通私信标题","普通私信内容");
        using var sent=await client.PostAsJsonAsync("/api/messages",request);Assert.AreEqual(HttpStatusCode.OK,sent.StatusCode);
        using var retry=await client.PostAsJsonAsync("/api/messages",request);Assert.AreEqual(HttpStatusCode.OK,retry.StatusCode);
        using var conflict=await client.PostAsJsonAsync("/api/messages",request with{Text="其他内容"});Assert.AreEqual(HttpStatusCode.Conflict,conflict.StatusCode);
        var inbox=await Repository.GetMessagesAsync("recipient-account",null,CancellationToken.None);
        var notice=inbox.Single(x=>x.Id==request.Id);Assert.AreEqual(request.Subject,notice.Subject);Assert.IsFalse(notice.IsRead);
        client.DefaultRequestHeaders.Remove("X-Test-Subject");client.DefaultRequestHeaders.Add("X-Test-Subject","recipient-account");
        var before=(await client.GetFromJsonAsync<UnreadMessageCount>("/api/messages/unread-count"))!.Count;
        using var read=await client.PutAsync($"/api/messages/threads/{notice.ThreadId}/read",null);Assert.AreEqual(HttpStatusCode.OK,read.StatusCode);
        Assert.AreEqual(before-1,(await client.GetFromJsonAsync<UnreadMessageCount>("/api/messages/unread-count"))!.Count);
        using var reply=await client.PostAsJsonAsync($"/api/messages/{notice.Id}/replies",new ReplyPlatformMessage(Guid.NewGuid(),"收到"));
        Assert.AreEqual(HttpStatusCode.OK,reply.StatusCode);
        Assert.AreEqual(1,(await Repository.GetUnreadMessagesAsync(sender,null,CancellationToken.None)).Count);
    }

    [TestMethod]
    public async Task ProcurementReminderAppearsInInboxAndOpeningThreadClearsUnreadCount()
    {
        var subject = "procurement-shop-" + Guid.NewGuid();
        var id = Guid.NewGuid();
        await using (var connection = new Npgsql.NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync();
            await using var insert = new Npgsql.NpgsqlCommand("""
                INSERT INTO dbo.PlatformPrivateMessage(Id,ThreadId,FromSubject,FromName,ToSubject,Subject,Text)
                VALUES(@id,@id,'group-buying','平台集采',@subject,'截单提醒','距离截单还剩 24 小时。')
                """, connection);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("subject", subject);
            await insert.ExecuteNonQueryAsync();
        }

        await using var app = await TestAppAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "customer");
        client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
        client.DefaultRequestHeaders.Authorization = new("Bearer", "customer-token");

        Assert.AreEqual(1, (await client.GetFromJsonAsync<UnreadMessageCount>("/api/messages/unread-count"))!.Count);
        var inbox = (await client.GetFromJsonAsync<PlatformMessage[]>("/api/messages"))!.Single();
        Assert.AreEqual(id, inbox.ThreadId);
        Assert.AreEqual("截单提醒", inbox.Subject);
        Assert.AreEqual("平台集采", inbox.FromName);
        Assert.IsTrue(inbox.IsGroupBuying);
        Assert.IsFalse(inbox.IsRead);
        var thread = (await client.GetFromJsonAsync<PlatformMessage[]>($"/api/messages/threads/{id}"))!.Single();
        Assert.AreEqual("距离截单还剩 24 小时。", thread.Text);
        using var read = await client.PutAsync($"/api/messages/threads/{id}/read", null);
        Assert.AreEqual(HttpStatusCode.OK, read.StatusCode);
        Assert.AreEqual(0, (await client.GetFromJsonAsync<UnreadMessageCount>("/api/messages/unread-count"))!.Count);
        Assert.IsTrue((await client.GetFromJsonAsync<PlatformMessage[]>("/api/messages"))!.Single().IsRead);
    }

    [TestMethod]
    public async Task MissingOrDisabledRecipientDoesNotCreateMessage()
    {
        await using var app=await TestAppAsync(messageAccessHandler:new MissingRecipientHandler());using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","customer");
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        using var response=await client.PostAsJsonAsync("/api/messages",new SendPlatformMessage(Guid.NewGuid(),"missing","标题","内容"));
        Assert.AreEqual(HttpStatusCode.BadRequest,response.StatusCode);
    }
    private sealed class MissingRecipientHandler:HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            =>Task.FromResult(new HttpResponseMessage(request.Method==HttpMethod.Get?HttpStatusCode.NoContent:HttpStatusCode.NotFound));
    }

    [TestMethod]
    public async Task RegisteredCustomerWithNoOtherRolesCanReadAndReply()
    {
        var subject="customer-"+Guid.NewGuid();
        var application=await Repository.SubmitApplicationAsync(subject,Submit(),CancellationToken.None);
        var approved=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(await OwnerAsync()),"通过"),true,CancellationToken.None);
        await Repository.SetShopStatusAsync(approved.ShopId!.Value,new(true,"停用说明",0),Guid.NewGuid(),CancellationToken.None,"platform-sender");
        var notice=(await Repository.GetMessagesAsync(subject,null,CancellationToken.None)).Single();
        await using var app=await TestAppAsync();
        using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","customer");
        client.DefaultRequestHeaders.Add("X-Test-Subject",subject);
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        Assert.AreEqual(1,(await client.GetFromJsonAsync<UnreadMessageCount>("/api/messages/unread-count"))!.Count);
        Assert.HasCount(1,(await client.GetFromJsonAsync<List<PlatformMessage>>("/api/messages"))!);
        using var thread=await client.GetAsync($"/api/messages/threads/{notice.ThreadId}");
        Assert.AreEqual(HttpStatusCode.OK,thread.StatusCode);
        using var read=await client.PutAsync($"/api/messages/threads/{notice.ThreadId}/read",null);
        Assert.AreEqual(HttpStatusCode.OK,read.StatusCode);
        using var reply=await client.PostAsJsonAsync($"/api/messages/{notice.Id}/replies",new ReplyPlatformMessage(Guid.NewGuid(),"普通客户回复"));
        Assert.AreEqual(HttpStatusCode.OK,reply.StatusCode);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable)]
    public async Task LiveAccountDenialAppliesToAllMessageOperations(HttpStatusCode identityStatus,HttpStatusCode expected)
    {
        await using var app=await TestAppAsync(messageAccessHandler:new MessageAccessHandler(identityStatus));
        using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","customer");
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var id=Guid.NewGuid();
        using var inbox=await client.GetAsync("/api/messages");
        using var count=await client.GetAsync("/api/messages/unread-count");
        using var thread=await client.GetAsync($"/api/messages/threads/{id}");
        using var read=await client.PutAsync($"/api/messages/threads/{id}/read",null);
        using var reply=await client.PostAsJsonAsync($"/api/messages/{id}/replies",new ReplyPlatformMessage(Guid.NewGuid(),"blocked"));
        foreach(var response in new[]{inbox,count,thread,read,reply})Assert.AreEqual(expected,response.StatusCode);
    }

    [TestMethod]
    public async Task RegisteredShopOwnerWithoutPlatformRoleCanReadAndReplyToOwnNotification()
    {
        var repository=Repository;
        var subject="owner-"+Guid.NewGuid();
        var application=await repository.SubmitApplicationAsync(subject,Submit(),CancellationToken.None);
        var approved=await repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(await OwnerAsync()),"通过"),true,CancellationToken.None);
        await repository.SetShopStatusAsync(approved.ShopId!.Value,new(true,"停用说明",0),Guid.NewGuid(),CancellationToken.None,"admin-account");
        await using var app=await TestAppAsync();
        using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","shop-owner");
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        client.DefaultRequestHeaders.Add("X-Test-Subject",subject);
        var count=await client.GetFromJsonAsync<UnreadMessageCount>("/api/messages/unread-count",CancellationToken.None);
        Assert.AreEqual(1,count!.Count);
        var rows=await client.GetFromJsonAsync<List<PlatformMessage>>("/api/messages",CancellationToken.None);
        var notice=rows!.Single();
        using var read=await client.PutAsync($"/api/messages/threads/{notice.ThreadId}/read",null,CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.OK,read.StatusCode);
        using var reply=await client.PostAsJsonAsync($"/api/messages/{notice.Id}/replies",new ReplyPlatformMessage(Guid.NewGuid(),"请问整改要求是什么？"),CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.OK,reply.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-Subject");client.DefaultRequestHeaders.Add("X-Test-Subject","different-owner");
        using var forbidden=await client.GetAsync($"/api/messages/threads/{notice.ThreadId}",CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.NotFound,forbidden.StatusCode);
    }
    [TestMethod]
    public async Task LegacyOwnerUsesExplicitLoginAccountRatherThanReassignedPersonClaim()
    {
        var repository=Repository;
        var owner=await OwnerAsync();
        await using var connection=new Npgsql.NpgsqlConnection(ConnectionString);
        await Dapper.SqlMapper.ExecuteAsync(connection,"INSERT INTO dbo.PersonRoles(Person_Id,CustomerRole_Id) SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='ShopAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@owner;",new{owner});
        var shop=await repository.RegisterShopAsync(Shop(owner),CancellationToken.None);
        var missing=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SetShopStatusAsync(shop.Id,new(true,"停用原因",0),Guid.NewGuid(),CancellationToken.None,"administrator"));
        Assert.AreEqual(409,missing.StatusCode);
        Assert.IsFalse((await repository.GetManagedShopsAsync(shop.Id,CancellationToken.None)).Single().IsDisabled);
        await Dapper.SqlMapper.ExecuteAsync(connection,"UPDATE dbo.Shop SET OwnerSubject=@subject WHERE Id=@id;",new{subject="legacy-owner-account",id=shop.Id});
        await repository.SetShopStatusAsync(shop.Id,new(true,"停用原因",0),Guid.NewGuid(),CancellationToken.None,"administrator");
        Assert.AreEqual(1,(await repository.GetUnreadMessagesAsync("legacy-owner-account",null,CancellationToken.None)).Count);
        Assert.AreEqual(0,(await repository.GetUnreadMessagesAsync("administrator",owner,CancellationToken.None)).Count);
    }
    [TestMethod]
    public async Task StateChangeCreatesOnePrivateMessageForApplicantAndRepliesStayInSameConversation()
    {
        var repository=Repository;
        var subject=Guid.NewGuid().ToString();
        var adminSubject="admin-"+Guid.NewGuid();
        var actor=Guid.NewGuid();
        var applicantPerson=await OwnerAsync();
        var application=await repository.SubmitApplicationAsync(subject,Submit(),CancellationToken.None);
        var approved=await repository.ReviewApplicationAsync(application.Id,actor,new(Shop(applicantPerson),"通过"),true,CancellationToken.None);
        var id=approved.ShopId!.Value;
        await repository.SetShopStatusAsync(id,new(true,"资料需整改",0),actor,CancellationToken.None,adminSubject);
        Assert.AreEqual(1,(await repository.GetUnreadMessagesAsync(subject,null,CancellationToken.None)).Count);
        // Simulate a saved status from before the notification feature was installed.
        await using(var connection=new Npgsql.NpgsqlConnection(ConnectionString))
            await Dapper.SqlMapper.ExecuteAsync(connection,"DELETE FROM dbo.PlatformPrivateMessage WHERE ShopId=@id;",new{id});
        await repository.SetShopStatusAsync(id,new(true,"资料需整改",0),actor,CancellationToken.None,adminSubject);
        await repository.SetShopStatusAsync(id,new(true,"资料需整改",0),actor,CancellationToken.None,adminSubject);
        Assert.AreEqual(1,(await repository.GetUnreadMessagesAsync(subject,null,CancellationToken.None)).Count);
        Assert.AreEqual(0,(await repository.GetUnreadMessagesAsync("another-account",applicantPerson,CancellationToken.None)).Count);
        var notice=(await repository.GetMessagesAsync(subject,null,CancellationToken.None)).Single();
        Assert.Contains("停用",notice.Text);Assert.Contains("资料需整改",notice.Text);
        await repository.SetShopStatusAsync(id,new(true,"资料需整改",0),actor,CancellationToken.None,adminSubject);
        Assert.AreEqual(1,(await repository.GetUnreadMessagesAsync(subject,null,CancellationToken.None)).Count);
        var error=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.GetMessageThreadAsync(notice.ThreadId,"other",null,CancellationToken.None));
        Assert.AreEqual(404,error.StatusCode);
        await repository.ReadMessageThreadAsync(notice.ThreadId,subject,null,CancellationToken.None);
        await repository.ReadMessageThreadAsync(notice.ThreadId,subject,null,CancellationToken.None);
        Assert.AreEqual(0,(await repository.GetUnreadMessagesAsync(subject,null,CancellationToken.None)).Count);
        var replyId=Guid.NewGuid();
        await repository.ReplyMessageAsync(notice.Id,new(replyId,"已提交整改资料"),subject,null,"店主",CancellationToken.None);
        await repository.ReplyMessageAsync(notice.Id,new(replyId,"已提交整改资料"),subject,null,"店主",CancellationToken.None);
        Assert.AreEqual(1,(await repository.GetUnreadMessagesAsync(adminSubject,actor,CancellationToken.None)).Count);
        var reply=(await repository.GetMessagesAsync(adminSubject,actor,CancellationToken.None)).Single();
        Assert.AreEqual(notice.ThreadId,reply.ThreadId);Assert.AreEqual(notice.Id,reply.ReplyToMessageId);
        await repository.ReplyMessageAsync(reply.Id,new(Guid.NewGuid(),"已收到，等待核验"),adminSubject,actor,"平台",CancellationToken.None);
        Assert.AreEqual(1,(await repository.GetUnreadMessagesAsync(subject,null,CancellationToken.None)).Count);
        Assert.HasCount(3,await repository.GetMessageThreadAsync(notice.ThreadId,subject,null,CancellationToken.None));
        await repository.SetShopStatusAsync(id,new(false,null,1),actor,CancellationToken.None,adminSubject);
        var restored=(await repository.GetMessagesAsync(subject,null,CancellationToken.None)).Single(message=>message.Text.Contains("恢复启用"));
        Assert.Contains("原停用原因：资料需整改",restored.Text);
    }
}
