using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.Chat;
using eShop.PlatformAdmin.API;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task ChatMessagesAreOrderedIdempotentPrivateAndReadOnlyAfterOwnerChanges()=>WithCommerceAsync(async(commerce,db,shop,config)=>
    {
        var ct=CancellationToken.None;var owner="chat-owner-"+Guid.NewGuid();var buyer="chat-buyer-"+Guid.NewGuid();var person=await OwnerAsync();
        await using var platform=new NpgsqlConnection(ConnectionString);await platform.ExecuteAsync("UPDATE dbo.Shop SET OwnerSubject=@owner WHERE Id=@shop",new{owner,shop});
        var id=await Repository.OpenChatAsync(shop,buyer,person,"聊天客户",ct);
        Assert.AreEqual(id,await Repository.OpenChatAsync(shop,buyer,person,"聊天客户",ct));
        var request=new ChatSend(Guid.NewGuid(),"收货人：张三\n手机：13800138000\n地址：山东省威海市乳山市测试路17号楼",[new("收货信息.png",await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory,"Fixtures","chat-address.png")))]);
        await Repository.SaveChatDraftAsync(id,new(0,request.Text,request.Id),buyer,ct);
        await Task.WhenAll(Repository.SendChatAsync(id,request,buyer,"客户",ct),Repository.SendChatAsync(id,request,buyer,"客户",ct));
        var snapshot=await Repository.ChatAsync(id,owner,null,ct);Assert.HasCount(1,snapshot.Messages);Assert.AreEqual(1,snapshot.Conversation.Unread);Assert.IsTrue(snapshot.Messages[0].IsIncoming);
        Assert.HasCount(1,snapshot.Messages[0].Attachments);
        Assert.AreEqual("",(await new PlatformAdminRepository(Configuration).ChatDraftAsync(id,buyer,ct)).Text,"Lost acknowledgement must not restore a delivered message as a new draft.");
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SendChatAsync(id,request with{Text="篡改重试"},buyer,"客户",ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ChatAsync(id,"another-customer",null,ct));
        await Repository.ReadChatAsync(id,snapshot.Messages[0].Sequence,owner,ct);
        Assert.IsTrue((await Repository.ChatAsync(id,buyer,null,ct)).Messages[0].IsRead);
        var reply=new ChatSend(Guid.NewGuid(),"收到，稍后处理");await Repository.SendChatAsync(id,reply,owner,"店主",ct);
        var full=await Repository.ChatAsync(id,buyer,null,ct);Assert.HasCount(2,full.Messages);Assert.IsTrue(full.Messages[0].Sequence<full.Messages[1].Sequence);
        var earlier=await Repository.ChatAsync(id,buyer,full.Messages[1].Sequence,ct);Assert.HasCount(1,earlier.Messages);
        var draft=await Repository.ChatDraftAsync(id,buyer,ct);draft=await Repository.SaveChatDraftAsync(id,draft with{Text="保存后重启仍存在"},buyer,ct);
        Assert.AreEqual(draft,await new PlatformAdminRepository(Configuration).ChatDraftAsync(id,buyer,ct));Assert.AreEqual("",(await Repository.ChatDraftAsync(id,owner,ct)).Text);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SaveChatDraftAsync(id,draft with{Revision=0},buyer,ct));
        var images=new ChatImageReader(config);var candidate=await Repository.RecognizeChatAddressAsync(id,new(request.Id,Confirmed:true),owner,images,ct);
        Assert.AreEqual("张三",candidate.Fields.Recipient);Assert.AreEqual("13800138000",candidate.Fields.Phone);StringAssert.Contains(candidate.Fields.Address,"17号楼");
        Assert.AreEqual(candidate.Id,(await Repository.RecognizeChatAddressAsync(id,new(request.Id,Confirmed:true),buyer,images,ct)).Id);
        var picture=await Repository.RecognizeChatAddressAsync(id,new(request.Id,snapshot.Messages[0].Attachments.Single().Id,true),buyer,images,ct);Assert.AreEqual("张三",picture.Fields.Recipient);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.RecognizeChatAddressAsync(id,new(request.Id),buyer,images,ct));
        await platform.ExecuteAsync("UPDATE dbo.Shop SET OwnerSubject='replacement-owner' WHERE Id=@shop",new{shop});
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SendChatAsync(id,new(Guid.NewGuid(),"旧店主发送"),owner,"旧店主",ct));
        Assert.HasCount(2,(await Repository.ChatAsync(id,owner,null,ct)).Messages);
        var replacement=await Repository.OpenChatAsync(shop,buyer,person,"客户",ct);Assert.AreNotEqual(id,replacement);Assert.IsEmpty((await Repository.ChatAsync(replacement,"replacement-owner",null,ct)).Messages);
    });

    [TestMethod]
    public Task ChatSseNotifiesAfterCommittedMessagesAndReconcilesAfterReconnect()=>WithCommerceAsync(async(commerce,db,shop,config)=>
    {
        var ct=CancellationToken.None;var buyer="live-buyer-"+Guid.NewGuid();var owner="live-owner-"+Guid.NewGuid();var person=await OwnerAsync();
        await using var platformDb=new NpgsqlConnection(ConnectionString);await platformDb.ExecuteAsync("UPDATE dbo.Shop SET OwnerSubject=@owner WHERE Id=@shop",new{owner,shop});
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable(),network:true);
        using var ownerClient=new HttpClient(new SocketsHttpHandler{UseProxy=false}){BaseAddress=new Uri(app.Urls.Single())};
        ownerClient.DefaultRequestHeaders.Add("X-Test-User","shop-owner");ownerClient.DefaultRequestHeaders.Add("X-Test-Subject",owner);ownerClient.DefaultRequestHeaders.Add("X-Test-Person",person.ToString());ownerClient.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var id=await Repository.OpenChatAsync(shop,buyer,person,"客户",ct);
        using(var streamLifetime=new CancellationTokenSource(TimeSpan.FromSeconds(20))){
            using var response=await ownerClient.GetAsync("/api/messages/chats/live",HttpCompletionOption.ResponseHeadersRead,streamLifetime.Token);response.EnsureSuccessStatusCode();
            using var reader=new StreamReader(await response.Content.ReadAsStreamAsync(streamLifetime.Token));
            Assert.AreEqual("event: ready",await reader.ReadLineAsync(streamLifetime.Token));await reader.ReadLineAsync(streamLifetime.Token);await reader.ReadLineAsync(streamLifetime.Token);
            await Repository.SendChatAsync(id,new(Guid.NewGuid(),"真实提交后推送"),buyer,"客户",ct);
            Assert.AreEqual("event: changed",await reader.ReadLineAsync(streamLifetime.Token));streamLifetime.Cancel();
        }
        await Repository.SendChatAsync(id,new(Guid.NewGuid(),"断线期间落库"),buyer,"客户",ct);
        var restored=await ownerClient.GetFromJsonAsync<ChatSnapshot>($"/api/messages/chats/{id}",ct);Assert.HasCount(2,restored!.Messages);
        ownerClient.DefaultRequestHeaders.Remove("X-Test-Subject");ownerClient.DefaultRequestHeaders.Add("X-Test-Subject","intruder");
        using var denied=await ownerClient.GetAsync($"/api/messages/chats/{id}",ct);Assert.AreEqual(HttpStatusCode.NotFound,denied.StatusCode);
        ownerClient.DefaultRequestHeaders.Remove("X-Test-User");ownerClient.DefaultRequestHeaders.Add("X-Test-User","guest");
        using var guest=await ownerClient.GetAsync("/api/messages/chats",ct);Assert.AreEqual(HttpStatusCode.Forbidden,guest.StatusCode);
    });

    [TestMethod]
    public Task ChatAddressRequiresCustomerOrderVersionAndUnshippedStateAndReplaysOnce()=>WithCommerceAsync(async(service,db,shop,config)=>
    {
        var ct=CancellationToken.None;var buyer="address-buyer-"+Guid.NewGuid();var owner="address-owner-"+Guid.NewGuid();var person=await OwnerAsync();
        await using var platform=new NpgsqlConnection(ConnectionString);await platform.ExecuteAsync("UPDATE dbo.Shop SET OwnerSubject=@owner WHERE Id=@shop",new{owner,shop});
        var product=await db.ExecuteScalarAsync<int>("SELECT Id::int FROM dbo.Product WHERE Name='本店商品'");
        var cart=await service.ChangeAsync(buyer,new(product,1,0),ct);var checkout=Guid.NewGuid();
        await service.CheckoutAsync(buyer,person,new(checkout,cart.Revision,cart.Total,new("旧收件人","13800138000","山东省威海市旧地址1号")),ct);
        var chat=await Repository.OpenChatAsync(shop,buyer,person,"客户",ct);var message=new ChatSend(Guid.NewGuid(),"收货人：李四\n手机：13900139000\n地址：山东省威海市乳山市新地址2号");await Repository.SendChatAsync(chat,message,buyer,"客户",ct);
        var candidate=await Repository.RecognizeChatAddressAsync(chat,new(message.Id,Confirmed:true),owner,new(config),ct);
        var runtime=new HostedShopRuntime(config,Repository,new ChatTestEnvironment());
        var orders=await Repository.ChatOrdersAsync(chat,buyer,runtime,ct);Assert.HasCount(1,orders);var order=orders.Single();
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ChatOrdersAsync(chat,owner,runtime,ct));
        var apply=new ChatAddressApply(candidate.Revision,candidate.Fields,order.Id,order.Revision,true);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ApplyChatAddressAsync(chat,candidate.Id,apply,owner,runtime,ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ApplyChatAddressAsync(chat,candidate.Id,apply with{Confirmed=false},buyer,runtime,ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ApplyChatAddressAsync(chat,candidate.Id,apply with{OrderId=Guid.NewGuid()},buyer,runtime,ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ApplyChatAddressAsync(chat,candidate.Id,apply with{OrderRevision=order.Revision+1},buyer,runtime,ct));
        await db.ExecuteAsync("UPDATE dbo.ShopOrder SET DeliveryStatus=1");
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ApplyChatAddressAsync(chat,candidate.Id,apply,buyer,runtime,ct));
        await db.ExecuteAsync("UPDATE dbo.ShopOrder SET DeliveryStatus=0");
        order=(await Repository.ChatOrdersAsync(chat,buyer,runtime,ct)).Single();apply=apply with{OrderRevision=order.Revision};
        var result=await Repository.ApplyChatAddressAsync(chat,candidate.Id,apply,buyer,runtime,ct);
        Assert.AreEqual(result,await Repository.ApplyChatAddressAsync(chat,candidate.Id,apply,buyer,runtime,ct));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.HostedChatAddressReceipt"));
        Assert.AreEqual(order.Revision+1,await db.ExecuteScalarAsync<long>("SELECT RowVersion FROM dbo.ShopOrder"));
        using(var shipping=System.Text.Json.JsonDocument.Parse(await db.ExecuteScalarAsync<string>("SELECT ShippingAddressJson FROM dbo.ShopOrder")))StringAssert.Contains(shipping.RootElement.GetProperty("Address").GetString(),"新地址2号");
        Assert.AreEqual("Applied",(await Repository.ChatAsync(chat,buyer,null,ct)).Addresses.Single().State);
    });
    private sealed class ChatTestEnvironment:IWebHostEnvironment
    {
        public string ApplicationName{get;set;}="ChatTests";public string EnvironmentName{get;set;}=Environments.Development;
        public string ContentRootPath{get;set;}=AppContext.BaseDirectory;public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();
        public string WebRootPath{get;set;}=AppContext.BaseDirectory;public IFileProvider WebRootFileProvider{get;set;}=new NullFileProvider();
    }
}

[TestClass]
public sealed class ChatRecognitionTests
{
    [TestMethod]
    public void AmbiguousInputsAreCandidatesWithoutGuessing()
    {
        var ambiguous=ChatAddressRules.Extract("收货人：张三\n地址：山东省威海市乳山市测试路17号\n电话：13800138000，13900139000");Assert.AreEqual("",ambiguous.Fields.Phone);StringAssert.Contains(ambiguous.Warning,"多组");
        var missing=ChatAddressRules.Extract("明天收货");Assert.AreEqual("",missing.Fields.Recipient);Assert.AreEqual("",missing.Fields.Address);
        var spaced=ChatAddressRules.Extract("收 货 人：张 三\n手 机：13800138000\n地 址：山东省威海市乳山市测试路17号");Assert.AreEqual("张三",spaced.Fields.Recipient);
        var surname=ChatAddressRules.Extract("收货人：张\n手机：13800138000\n地址：山东省威海市乳山市测试路17号");Assert.AreEqual("张",ChatAddressRules.Validate(surname.Fields).Recipient);
        Assert.ThrowsExactly<ShopRegistrationException>(()=>ChatAddressRules.Validate(surname.Fields with{Phone="------"}));
    }
    [TestMethod]
    public async Task LocalImageRecognitionReadsActualPixels()
    {
        var path=Path.Combine(AppContext.BaseDirectory,"Fixtures","chat-address.png");
        Assert.IsTrue(File.Exists(path),"Published OCR test fixture is required.");
        var text=await new ChatImageReader(new ConfigurationBuilder().Build()).ReadAsync(new("address.png",await File.ReadAllBytesAsync(path)),CancellationToken.None);
        Console.WriteLine("Synthetic OCR result: "+text);
        var result=ChatAddressRules.Extract(text);Assert.AreEqual("张三",result.Fields.Recipient,text);Assert.AreEqual("13800138000",result.Fields.Phone,text);StringAssert.Contains(result.Fields.Address,"17");
    }
}
