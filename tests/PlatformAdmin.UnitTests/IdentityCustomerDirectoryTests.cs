using System.Net;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class IdentityCustomerDirectoryTests
{
    [TestMethod]
    [DataRow(HttpStatusCode.OK)]
    [DataRow(HttpStatusCode.Forbidden)]
    public async Task CustomerRoleEndpointForwardsIdentityResult(HttpStatusCode status)
    {
        var context=new DefaultHttpContext();context.Request.Headers.Authorization="Bearer postgres-account-token";
        using var handler=new DirectoryHandler(status,"/api/identity/admin/customers/roles");using var client=new HttpClient(handler);
        var configuration=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            {["Identity:Url"]="https://identity.test"}).Build();
        using var services=new ServiceCollection().AddSingleton(new CommunityCaptainService(configuration,new ClientFactory(client))).BuildServiceProvider();
        context.RequestServices=services;
        var result=await IdentityCustomerDirectory.GetCustomerRolesAsync(context,new ClientFactory(client),configuration,CancellationToken.None);
        // A successful identity response still needs a bound local administrator for the merged role catalog.
        // This forwarding fixture deliberately has no authenticated platform person.
        Assert.AreEqual(status==HttpStatusCode.OK?403:(int)status,((IStatusCodeHttpResult)result).StatusCode);
        Assert.AreEqual("no-store",context.Response.Headers.CacheControl.ToString());
    }
    [TestMethod]
    [DataRow(HttpStatusCode.OK)]
    [DataRow(HttpStatusCode.BadRequest)]
    [DataRow(HttpStatusCode.TooManyRequests)]
    public async Task PasswordResetForwardsReauthenticationBodyAndNeverCachesTheResult(HttpStatusCode status)
    {
        var context=new DefaultHttpContext();context.Request.Headers.Authorization="Bearer postgres-account-token";
        using var handler=new ResetHandler(status);using var client=new HttpClient(handler);
        var configuration=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Identity:Url"]="https://identity.test"}).Build();
        var result=await IdentityCustomerDirectory.ResetPasswordAsync("customer-id",new("admin-password","核实客户身份"),context,new ClientFactory(client),configuration,CancellationToken.None);
        Assert.AreEqual((int)status,((IStatusCodeHttpResult)result).StatusCode);
        Assert.AreEqual("no-store",context.Response.Headers.CacheControl.ToString());
    }
    private sealed class ResetHandler(HttpStatusCode status):HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.AreEqual(HttpMethod.Post,request.Method);
            Assert.AreEqual("/api/identity/admin/users/customer-id/reset-password",request.RequestUri!.AbsolutePath);
            Assert.AreEqual("postgres-account-token",request.Headers.Authorization?.Parameter);
            var body=await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<CustomerPasswordResetAuthorization>(request.Content!,ct);
            Assert.AreEqual("admin-password",body!.AdminPassword);Assert.AreEqual("核实客户身份",body.Reason);
            return new(status){Content=new StringContent("{}",System.Text.Encoding.UTF8,"application/json")};
        }
    }

    [TestMethod]
    [DataRow(HttpStatusCode.OK)]
    [DataRow(HttpStatusCode.Forbidden)]
    public async Task LogEndpointForwardsPaginationAndStatus(HttpStatusCode status)
    {
        var context=new DefaultHttpContext();context.Request.Headers.Authorization="Bearer postgres-account-token";
        using var handler=new DirectoryHandler(status,"/api/identity/admin/logs?page=2&pageSize=50");
        using var client=new HttpClient(handler);
        var configuration=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            {["Identity:Url"]="https://identity.test"}).Build();
        var result=await IdentityCustomerDirectory.GetLogsAsync(context,new ClientFactory(client),configuration,CancellationToken.None,2,50);
        Assert.AreEqual((int)status,((IStatusCodeHttpResult)result).StatusCode);
        Assert.AreEqual("no-store",context.Response.Headers.CacheControl.ToString());
    }
    [TestMethod]
    [DataRow(HttpStatusCode.OK)]
    [DataRow(HttpStatusCode.Forbidden)]
    public async Task ActivityEndpointForwardsPaginationAndStatus(HttpStatusCode status)
    {
        var context=new DefaultHttpContext();context.Request.Headers.Authorization="Bearer postgres-account-token";
        using var handler=new DirectoryHandler(status,"/api/identity/admin/activity-logs?page=2&pageSize=50");
        using var client=new HttpClient(handler);
        var configuration=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            {["Identity:Url"]="https://identity.test"}).Build();
        var result=await IdentityCustomerDirectory.GetActivitiesAsync(context,new ClientFactory(client),configuration,CancellationToken.None,2,50);
        Assert.AreEqual((int)status,((IStatusCodeHttpResult)result).StatusCode);
        Assert.AreEqual("no-store",context.Response.Headers.CacheControl.ToString());
    }
    [TestMethod]
    [DataRow(HttpStatusCode.OK)]
    [DataRow(HttpStatusCode.BadRequest)]
    [DataRow(HttpStatusCode.Conflict)]
    public async Task StatusEndpointForwardsReasonAndConcurrencyFields(HttpStatusCode status)
    {
        var context=new DefaultHttpContext();context.Request.Headers.Authorization="Bearer postgres-account-token";
        var body=new CustomerStatusChange(false,"核实后暂停",true,Guid.NewGuid());
        using var handler=new StatusHandler(status,body);using var client=new HttpClient(handler);
        var configuration=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            {["Identity:Url"]="https://identity.test"}).Build();
        var result=await IdentityCustomerDirectory.SetStatusAsync("customer-1",body,context,new ClientFactory(client),configuration,CancellationToken.None);
        Assert.AreEqual((int)status,((IStatusCodeHttpResult)result).StatusCode);
        Assert.AreEqual("no-store",context.Response.Headers.CacheControl.ToString());
    }

    private sealed class StatusHandler(HttpStatusCode status,CustomerStatusChange expected):HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.AreEqual(HttpMethod.Put,request.Method);
            Assert.AreEqual("/api/identity/admin/accounts/by-subject/customer-1/status",request.RequestUri!.AbsolutePath);
            Assert.AreEqual("postgres-account-token",request.Headers.Authorization?.Parameter);
            var body=await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<CustomerStatusChange>(request.Content!,ct);
            Assert.AreEqual(expected,body);
            return new HttpResponseMessage(status){Content=new StringContent("{}",System.Text.Encoding.UTF8,"application/json")};
        }
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task CustomerEndpointForwardsIdentityResultWithoutLegacyRepository(HttpStatusCode status)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer postgres-account-token";
        using var handler = new DirectoryHandler(status);
        using var client = new HttpClient(handler);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Identity:Url"] = "https://identity.test" }).Build();
        var result = await IdentityCustomerDirectory.GetAsync(context, new ClientFactory(client), configuration, CancellationToken.None);
        Assert.AreEqual((int)status, ((IStatusCodeHttpResult)result).StatusCode);
        Assert.AreEqual("no-store", context.Response.Headers.CacheControl.ToString());
    }

    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory
    { public HttpClient CreateClient(string name) => client; }

    private sealed class DirectoryHandler(HttpStatusCode status,string path="/api/identity/admin/customers?page=1&pageSize=50") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.AreEqual(path, request.RequestUri!.PathAndQuery);
            Assert.AreEqual("postgres-account-token", request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json") });
        }
    }
}
