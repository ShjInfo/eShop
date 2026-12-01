using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class ShopBusinessHoursServiceTests
{
    [TestMethod]
    public async Task NativeClientUsesWebBackendSettingsRouteAndGeneratedDateTimeContracts()
    {
        var fixture=new ShopBusinessHoursSettings(true,"Asia/Shanghai",[new(6,[new("22:00","02:00")])],
            [new(new(2026,12,1),[])],9);
        var calls=0;
        using var handler=new Handler(async request=>
        {
            calls++;
            Assert.AreEqual("/platform-admin-api/api/shops/12/business-hours/settings",request.RequestUri!.AbsolutePath);
            Assert.AreEqual("Bearer",request.Headers.Authorization?.Scheme);
            Assert.AreEqual("test-machine-001",request.Headers.GetValues("X-Machine-Id").Single());
            if(request.Method==HttpMethod.Put)
            {
                using var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.AreEqual(9L,json.RootElement.GetProperty("revision").GetInt64());
                Assert.AreEqual("2026-12-01",json.RootElement.GetProperty("exceptions")[0].GetProperty("date").GetString());
                Assert.AreEqual("22:00",json.RootElement.GetProperty("weekly")[0].GetProperty("periods")[0].GetProperty("start").GetString());
            }
            return new(HttpStatusCode.OK){Content=JsonContent.Create(fixture)};
        });
        using var client=new HttpClient(handler);
        var identity=new IdentityMockService(); await identity.SignInAsync();
        var service=new ShopRegistrationService(client,new MockSettingsService{GatewayCatalogEndpointBase="https://gateway.test"},identity);
        var loaded=await service.GetBusinessHoursAsync(12,CancellationToken.None);
        var saved=await service.SaveBusinessHoursAsync(12,loaded,CancellationToken.None);
        Assert.AreEqual(2,calls); Assert.AreEqual(new DateOnly(2026,12,1),saved.Exceptions.Single().Date);
    }
    [TestMethod]
    public async Task VersionConflictIsTypedAndNeverAutomaticallyRetried()
    {
        var calls=0;
        using var handler=new Handler(_=>
        {
            calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict){Content=new StringContent("""{"detail":"作息已被修改"}""",Encoding.UTF8,"application/problem+json")});
        });
        using var client=new HttpClient(handler); var identity=new IdentityMockService(); await identity.SignInAsync();
        var service=new ShopRegistrationService(client,new MockSettingsService{GatewayCatalogEndpointBase="https://gateway.test"},identity);
        var error=await Assert.ThrowsExactlyAsync<ShopOperationsRequestException>(()=>service.SaveBusinessHoursAsync(12,new(false,"Asia/Shanghai",[],[],7),CancellationToken.None));
        Assert.AreEqual(HttpStatusCode.Conflict,error.Status); Assert.AreEqual(1,calls); Assert.Contains("作息已被修改",error.Message);
    }
    private sealed class Handler(Func<HttpRequestMessage,Task<HttpResponseMessage>> send):HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>send(request); }
}
