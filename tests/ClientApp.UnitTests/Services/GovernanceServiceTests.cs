using System.Net;
using System.Text;
using System.Text.Json;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class GovernanceServiceTests
{
    [TestMethod]
    public async Task ProposalIncludesSelectedShopAndReadsServerOrigin()
    {
        var identity=new IdentityMockService();await identity.SignInAsync();
        using var handler=new Handler(async request=>
        {
            Assert.AreEqual("Bearer",request.Headers.Authorization?.Scheme);
            if(request.Method==HttpMethod.Post)
            {
                using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.AreEqual(23,body.RootElement.GetProperty("shopId").GetInt32());
                return Json("{\"id\":7}");
            }
            return Json("""[{"id":7,"title":"提案","category":"rule","state":"draft","authorShopId":23,"authorShopName":"本店快照"}]""");
        });
        using var http=new HttpClient(handler);
        var service=new GovernanceService(http,new MockSettingsService{GatewayCatalogEndpointBase="https://local.test"},identity);
        Assert.AreEqual(7L,await service.CreateProposalAsync(new("标题","正文","rule",null,23),CancellationToken.None));
        var proposal=(await service.ListProposalsAsync(CancellationToken.None)).Proposals.Single();
        Assert.AreEqual(23,proposal.AuthorShopId);Assert.AreEqual("本店快照",proposal.AuthorShopName);
    }
    [TestMethod]
    public async Task GroupBuyingLedgerUsesAuthenticatedRequestAndExplainsDeniedAccess()
    {
        var identity=new IdentityMockService();await identity.SignInAsync();
        using var handler=new Handler(request=>
        {
            Assert.AreEqual("/platform-admin-api/api/group-buying/public/ledger",request.RequestUri!.AbsolutePath);
            Assert.AreEqual("Bearer",request.Headers.Authorization?.Scheme);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        });
        using var http=new HttpClient(handler);
        var service=new GovernanceService(http,new MockSettingsService{GatewayCatalogEndpointBase="https://local.test"},identity);
        var error=await Assert.ThrowsExactlyAsync<HttpRequestException>(()=>service.GetGroupBuyingLedgerAsync(3,"2026-11",CancellationToken.None));
        Assert.AreEqual(HttpStatusCode.Forbidden,error.StatusCode);Assert.Contains("授权",error.Message);
    }
    private static HttpResponseMessage Json(string value)=>new(HttpStatusCode.OK){Content=new StringContent(value,Encoding.UTF8,"application/json")};
    private sealed class Handler(Func<HttpRequestMessage,Task<HttpResponseMessage>> handle):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>handle(request);
    }
}
