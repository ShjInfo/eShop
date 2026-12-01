using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class MessagingTrafficTests
{
    private static DefaultHttpContext Request(string actor,string path,Guid? id=null,string method="POST")
    {
        var c=new DefaultHttpContext();c.User=new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub",actor)],"test"));
        c.Request.Path=path;c.Request.Method=method;if(id.HasValue)c.Request.RouteValues["id"]=id.Value.ToString();return c;
    }

    [TestMethod]
    public async Task RateLimitsPartitionAccountsAndConversationsAndPreserveReceiveAndAcknowledgements()
    {
        await using var services=new ServiceCollection().AddLogging().AddMessagingTrafficProtection().BuildServiceProvider();
        var limiter=services.GetRequiredService<IOptions<RateLimiterOptions>>().Value.GlobalLimiter!;
        var id=Guid.NewGuid();var path=$"/api/messages/chats/contacts/{id}/olm/";
        var a=Request("alice",path+"excerpt-start",id);
        for(var i=0;i<6;i++){using var lease=limiter.AttemptAcquire(a);Assert.IsTrue(lease.IsAcquired);}
        using(var denied=limiter.AttemptAcquire(a))Assert.IsFalse(denied.IsAcquired);
        using(var other=limiter.AttemptAcquire(Request("bob",path+"excerpt-start",id)))Assert.IsTrue(other.IsAcquired);
        using(var next=limiter.AttemptAcquire(Request("alice",path+"excerpt-start",Guid.NewGuid())))Assert.IsTrue(next.IsAcquired);
        foreach(var action in new[]{"receive","state","mail-ack","mail-fetch","mail-list","mail-status","excerpt-receipt"})
            for(var i=0;i<15;i++){using var lease=limiter.AttemptAcquire(Request("alice",path+action,id));Assert.IsTrue(lease.IsAcquired,action);}
        // Ciphertext is a separate budget, large enough for a normal 6 MB encrypted media bundle.
        for(var i=0;i<1100;i++){using var lease=limiter.AttemptAcquire(Request("alice",path+"send",id));Assert.IsTrue(lease.IsAcquired);}
        for(var i=0;i<30;i++){using var lease=limiter.AttemptAcquire(Request("alice","/api/messages/"+id+"/replies",id));Assert.IsTrue(lease.IsAcquired);}
        using(var denied=limiter.AttemptAcquire(Request("alice","/api/messages/"+id+"/replies",id)))Assert.IsFalse(denied.IsAcquired);
    }

    [TestMethod]
    public async Task ContactRequestsCannotBypassAccountBudgetAndHttp429IncludesRetryGuidance()
    {
        var logs=new RateLogCollector();
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders().AddProvider(logs);builder.WebHost.UseTestServer();builder.Services.AddMessagingTrafficProtection();
        await using var app=builder.Build();
        app.Use(async(c,next)=>{c.User=new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub",c.Request.Headers["X-Actor"].ToString())],"test"));await next(c);});
        app.UseRateLimiter();app.MapPost("/api/messages/chats/contacts/request",()=>Results.Ok(true));await app.StartAsync();
        using var client=app.GetTestClient();client.DefaultRequestHeaders.Add("X-Actor","a");
        for(var i=0;i<12;i++){using var success=await client.PostAsync("/api/messages/chats/contacts/request",null);Assert.AreEqual(HttpStatusCode.OK,success.StatusCode);}
        using var rejected=await client.PostAsync("/api/messages/chats/contacts/request",null);
        Assert.AreEqual(HttpStatusCode.TooManyRequests,rejected.StatusCode);Assert.IsNotNull(rejected.Headers.RetryAfter);
        StringAssert.Contains(await rejected.Content.ReadAsStringAsync(),"草稿");
        await Task.WhenAll(Enumerable.Range(0,20).Select(async _=>{using var result=await client.PostAsync("/api/messages/chats/contacts/request",null);Assert.AreEqual(HttpStatusCode.TooManyRequests,result.StatusCode);}));
        Assert.HasCount(1,logs.Warnings,"Repeated refusals must not amplify into one log write per request.");
        Assert.IsFalse(logs.Warnings.Single().Contains("X-Actor",StringComparison.Ordinal));
        client.DefaultRequestHeaders.Remove("X-Actor");client.DefaultRequestHeaders.Add("X-Actor","b");
        using var other=await client.PostAsync("/api/messages/chats/contacts/request",null);Assert.AreEqual(HttpStatusCode.OK,other.StatusCode);
    }

    private sealed class RateLogCollector : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Warnings{get;}=new();
        public ILogger CreateLogger(string categoryName)=>new Capture(this,categoryName);
        public void Dispose(){}
        private sealed class Capture(RateLogCollector owner,string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
            public bool IsEnabled(LogLevel level)=>true;
            public void Log<TState>(LogLevel level,EventId id,TState state,Exception? error,Func<TState,Exception?,string> formatter)
            {if(category=="MessagingTraffic"&&level==LogLevel.Warning)owner.Warnings.Enqueue(formatter(state,error));}
        }
    }
}

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task ExcerptRepositoryRejectsOutsidersAndPersistsOnlyAfterMatchingPeerConfirmation()
    {
        var f=await MailboxFixtureAsync();var ct=CancellationToken.None;var r=Repository;var id=Guid.NewGuid();
        eShop.Chat.ChatExcerptLine[] lines=[new(Guid.NewGuid(),true,"仅确认本段"),new(Guid.NewGuid(),false,"核对一致")];
        var start=new eShop.Chat.ChatExcerptStart(id,eShop.Chat.ChatExcerptWitness.Digest(f.Id,id,lines),lines.Length);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.StartChatExcerptAsync(f.Id,"intruder",start,ct));
        await r.StartChatExcerptAsync(f.Id,f.AActor,start,ct);
        await using var db=new NpgsqlConnection(ConnectionString);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT Excerpt IS NULL FROM dbo.PlatformChatExcerptWitness WHERE Id=@id",new{id}));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.ChatExcerptCasesAsync(f.Id,"intruder",ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.DecideChatExcerptAsync(f.Id,"intruder","confirm",new(id,lines),ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.DecideChatExcerptAsync(f.Id,f.AActor,"confirm",new(id,lines),ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.DecideChatExcerptAsync(f.Id,f.BActor,"confirm",new(id,[lines[0]]),ct));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT Excerpt IS NULL FROM dbo.PlatformChatExcerptWitness WHERE Id=@id",new{id}));
        await r.DecideChatExcerptAsync(f.Id,f.BActor,"confirm",new(id,lines),ct);
        CollectionAssert.AreEqual(lines,(await r.ChatExcerptReceiptAsync(f.Id,f.AActor,id,ct)).Lines);
        CollectionAssert.AreEqual(lines,(await r.ChatExcerptReceiptAsync(f.Id,f.BActor,id,ct)).Lines);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.ChatExcerptReceiptAsync(f.Id,"intruder",id,ct));
        await db.ExecuteAsync("UPDATE dbo.PlatformContactRequest SET State='Declined' WHERE Id=@id",new{id=f.Id});
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.ChatExcerptReceiptAsync(f.Id,f.AActor,id,ct));
    }

    [TestMethod]
    public Task HistoricalChatBatchKeepsVisibilityLegacyThreadsUnreadAndLatestPreview()=>WithCommerceAsync(async(commerce,db,shop,config)=>
    {
        var actor="batch-owner-"+Guid.NewGuid();var buyer="batch-buyer-"+Guid.NewGuid();var person=await OwnerAsync();var ct=CancellationToken.None;
        await using var platform=new NpgsqlConnection(ConnectionString);await platform.ExecuteAsync("UPDATE dbo.Shop SET OwnerSubject=@actor WHERE Id=@shop",new{actor,shop});
        var id=await Repository.OpenChatAsync(shop,buyer,person,"批量列表客户",ct);
        var first=new eShop.Chat.ChatSend(Guid.NewGuid(),"第一条");var second=new eShop.Chat.ChatSend(Guid.NewGuid(),"最后一条");
        await Repository.SendChatAsync(id,first,buyer,"客户",ct);await Repository.SendChatAsync(id,second,buyer,"客户",ct);
        var expected=(await Repository.ChatAsync(id,actor,null,ct)).Conversation;
        Assert.AreEqual(expected,(await Repository.ChatsAsync(actor,ct)).Single(x=>x.Id==id));
        Assert.IsFalse((await Repository.ChatsAsync("intruder",ct)).Any(x=>x.Id==id));
        await platform.ExecuteAsync("UPDATE dbo.PlatformPrivateMessage SET IsDeletedByRecipient=true WHERE Id=@Id",second);
        var row=(await Repository.ChatsAsync(actor,ct)).Single(x=>x.Id==id);Assert.AreEqual(1,row.Unread);Assert.AreEqual("第一条",row.Preview);
        Assert.AreEqual("最后一条",(await Repository.ChatsAsync(buyer,ct)).Single(x=>x.Id==id).Preview);
        var legacy=Guid.NewGuid();await platform.ExecuteAsync("UPDATE dbo.PlatformPrivateMessage SET ThreadId=@legacy WHERE Id=@message; INSERT INTO dbo.PlatformChatLegacyThread(ThreadId,ConversationId) VALUES(@legacy,@conversation)",new{legacy,message=first.Id,conversation=id});
        Assert.AreEqual("第一条",(await Repository.ChatsAsync(actor,ct)).Single(x=>x.Id==id).Preview);
    });

    [TestMethod]
    public async Task MessageQueryIndexesAreInstalledIdempotentlyAndThreadAttachmentsStayPrivate()
    {
        await PlatformDatabase.InitializeAsync(Configuration,CancellationToken.None);
        await using var db=new NpgsqlConnection(ConnectionString);
        var indexes=(await db.QueryAsync<string>("SELECT indexname FROM pg_indexes WHERE schemaname='dbo' AND indexname IN ('ix_messagerecipientinbox','ix_messagepersoninbox','ix_messagesenderhistory','ix_chatlegacyconversation')")).ToArray();
        Assert.HasCount(4,indexes);
        var f=await MailboxFixtureAsync();
        var request=new SendPlatformMessage(Guid.NewGuid(),"ignored","附件批量读取","可见性不能变化",[new("a.txt",[1,2]),new("b.txt",[3,4])],ExpectedSenderSubject:f.AActor,ContactId:f.Id);
        await Repository.SendMessagesAsync(request,f.AActor,[f.BActor],"A",CancellationToken.None,f.APerson);
        var thread=(await Repository.GetMessagesAsync(f.BActor,f.BPerson,CancellationToken.None)).Single().ThreadId;
        var rows=await Repository.GetMessageThreadAsync(thread,f.BActor,f.BPerson,CancellationToken.None);Assert.HasCount(2,rows.Single().Attachments);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.GetMessageThreadAsync(thread,"intruder",Guid.NewGuid(),CancellationToken.None));
    }
}
