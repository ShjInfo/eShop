using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using eShop.Identity.API.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

[TestClass]
public sealed class ContactCodeDeliveryTests
{
    [TestMethod]
    public async Task SmsGatewayUsesConfiguredHttpsEndpointAndBearerCredential()
    {
        using var handler=new GatewayHandler(HttpStatusCode.Accepted);
        var delivery=new ContactCodeDelivery(Configuration("https://sms.test/messages"),new ClientFactory(handler));
        Assert.IsTrue(delivery.IsConfigured("sms"));Assert.IsFalse(delivery.IsConfigured("email"));
        await delivery.SendAsync("sms","+8613800138000","recovery","12345678",CancellationToken.None);
        Assert.AreEqual(1,handler.Calls);
    }

    [TestMethod]
    public async Task GatewayErrorsDoNotEchoCodesOrRecipients()
    {
        using var handler=new GatewayHandler(HttpStatusCode.BadRequest);
        var delivery=new ContactCodeDelivery(Configuration("https://sms.test/messages"),new ClientFactory(handler));
        var error=await Assert.ThrowsExactlyAsync<HttpRequestException>(()=>delivery.SendAsync("sms","+8613800138000","recovery","12345678",CancellationToken.None));
        Assert.IsFalse(error.Message.Contains("12345678",StringComparison.Ordinal));
        Assert.IsFalse(error.Message.Contains("13800138000",StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("http://sms.test/messages")]
    [DataRow("https://user:password@sms.test/messages")]
    public void UnconfiguredOrInsecureGatewaysAreNotAvailable(string endpoint)
    {
        using var handler=new GatewayHandler(HttpStatusCode.Accepted);
        Assert.IsFalse(new ContactCodeDelivery(Configuration(endpoint),new ClientFactory(handler)).IsConfigured("sms"));
    }

    private static IConfiguration Configuration(string endpoint)=>new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string>
    { ["RecoveryDelivery:Sms:Endpoint"]=endpoint,["RecoveryDelivery:Sms:ApiKey"]="test-api-key" }).Build();
    private sealed class ClientFactory(HttpMessageHandler handler):IHttpClientFactory
    { public HttpClient CreateClient(string name)=>new(handler,disposeHandler:false); }
    private sealed class GatewayHandler(HttpStatusCode status):HttpMessageHandler
    {
        public int Calls{get;private set;}
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;Assert.AreEqual("https://sms.test/messages",request.RequestUri!.ToString());
            Assert.AreEqual("Bearer",request.Headers.Authorization?.Scheme);Assert.AreEqual("test-api-key",request.Headers.Authorization?.Parameter);
            using var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.AreEqual("+8613800138000",json.RootElement.GetProperty("to").GetString());
            Assert.AreEqual("12345678",json.RootElement.GetProperty("code").GetString());
            return new(status){Content=new StringContent("provider response 12345678 +8613800138000")};
        }
    }
}
