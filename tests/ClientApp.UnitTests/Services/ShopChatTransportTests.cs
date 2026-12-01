using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClientApp.UnitTests.Mocks;
using eShop.Chat;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class ShopChatTransportTests
{
    [TestMethod]
    public async Task NativeChatUsesAuthorizedCommonApiAndGeneratedAttachmentAndAddressContracts()
    {
        var chat=Guid.NewGuid();var message=Guid.NewGuid();var seen=new List<string>();
        using var handler=new Handler(async request=>{
            Assert.AreEqual("Bearer",request.Headers.Authorization?.Scheme);seen.Add(request.RequestUri!.AbsolutePath);
            if(request.RequestUri.AbsolutePath.EndsWith("/shops/12"))return new(HttpStatusCode.OK){Content=JsonContent.Create(chat)};
            if(request.RequestUri.AbsolutePath.EndsWith("/messages")){
                var input=await request.Content!.ReadFromJsonAsync<ChatSend>();Assert.AreEqual(message,input!.Id);Assert.AreEqual("地址.png",input.Files![0].FileName);CollectionAssert.AreEqual(new byte[]{1,2,3},input.Files[0].Content);
                return new(HttpStatusCode.OK){Content=JsonContent.Create(true)};
            }
            if(request.RequestUri.AbsolutePath.EndsWith("/addresses/recognize"))return new(HttpStatusCode.OK){Content=JsonContent.Create(new ChatAddressCandidate(Guid.NewGuid(),chat,message,null,new("张三","13800138000","山东省威海市乳山市测试路17号楼"),1,"Proposed","请核对"))};
            return new(HttpStatusCode.NotFound);
        });
        using var http=new HttpClient(handler);var identity=new IdentityMockService();await identity.SignInAsync();
        var service=new ShopRegistrationService(http,new MockSettingsService{GatewayCatalogEndpointBase="https://gateway.test"},identity);
        Assert.AreEqual(chat,await service.OpenChatAsync(12,CancellationToken.None));
        Assert.IsTrue(await service.SendChatAsync(chat,new(message,"地址咨询",[new("地址.png",[1,2,3])]),CancellationToken.None));
        var candidate=await service.RecognizeChatAddressAsync(chat,new(message,Confirmed:true),CancellationToken.None);Assert.AreEqual("张三",candidate.Fields.Recipient);
        Assert.IsTrue(seen.All(path=>path.StartsWith("/platform-admin-api/api/messages/chats/",StringComparison.Ordinal)));
    }
    private sealed class Handler(Func<HttpRequestMessage,Task<HttpResponseMessage>> send):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>send(request);}
}
