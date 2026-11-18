using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Net;
using System.Net.Http.Json;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    private sealed class ContactIdentityHandler:HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.AreEqual("customer-token",request.Headers.Authorization?.Parameter);
            return Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/contacts")
                ?new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(new PlatformMessageAccess.Contacts(false,[],["support-user"]))}
                :new HttpResponseMessage(HttpStatusCode.NoContent));
        }
    }
    [TestMethod]
    public async Task RegisteredCustomerCanQuerySupportDirectoryWithoutPlatformScope()
    {
        await using var app=await TestAppAsync(messageAccessHandler:new ContactIdentityHandler());using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","customer");client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var result=await client.GetFromJsonAsync<PlatformMessageAccess.Contacts>("/api/messages/contacts");
        Assert.IsNotNull(result);Assert.IsFalse(result.CanSeePlatformUsers);Assert.HasCount(0,result.PlatformUsers);CollectionAssert.AreEqual(new[]{"support-user"},result.SupportUsers);
    }
    [TestMethod]
    public async Task UnicodeEmojiSurviveDeliveryAndReply()
    {
        var sender="emoji-sender-"+Guid.NewGuid();var recipient="emoji-recipient-"+Guid.NewGuid();
        var text="你好😀❤️👍🏽👨‍👩‍👧‍👦";var request=new SendPlatformMessage(Guid.NewGuid(),"recipient","表情😊",text);
        await Repository.SendMessageAsync(request,sender,recipient,"sender",CancellationToken.None);
        var received=(await Repository.GetMessagesAsync(recipient,null,CancellationToken.None)).Single();Assert.AreEqual(text,received.Text);Assert.AreEqual("表情😊",received.Subject);
        await Repository.ReplyMessageAsync(received.Id,new(Guid.NewGuid(),text),recipient,null,"recipient",CancellationToken.None);
        Assert.AreEqual(text,(await Repository.GetMessagesAsync(sender,null,CancellationToken.None)).Single().Text);
    }
}
