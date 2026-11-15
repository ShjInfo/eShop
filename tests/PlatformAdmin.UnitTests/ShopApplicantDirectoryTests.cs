using System.Net;
using System.Net.Http.Json;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

[TestClass]
public class ShopApplicantDirectoryTests
{
    [TestMethod]
    public async Task ShopOwnerUsesVerifiedApplicantAccountForPendingAndRegisteredShops()
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Headers.Authorization = "Bearer administrator-token";
        using var handler = new DirectoryHandler();
        using var client = new HttpClient(handler);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Identity:Url"] = "https://identity.test" }).Build();
        var rows = await ShopApplicantDirectory.ResolveShopsAsync([
            new() { ApplicantSubject = "subject-a", OwnerName = "联系人" },
            new() { Id = 12, ApplicantSubject = "subject-a", OwnerName = "旧平台人员名" },
            new() { Id = 13, OwnerName = "历史店主" }
        ], context, new ClientFactory(client), config, CancellationToken.None);
        Assert.AreEqual("applicant-account", rows[0].OwnerName);
        Assert.AreEqual("applicant-account", rows[1].OwnerName);
        Assert.AreEqual("历史店主", rows[2].OwnerName);
        Assert.AreEqual(1, handler.Calls);
    }

    [TestMethod]
    public async Task MissingDirectoryConfigurationNeverSubstitutesContactForApplicant()
    {
        var row = new ManagedShop { ApplicantSubject = "subject-a", OwnerName = "联系人" };
        using var client = new HttpClient();
        var result = await ShopApplicantDirectory.ResolveShopsAsync([row], new DefaultHttpContext(), new ClientFactory(client),
            new ConfigurationBuilder().Build(), CancellationToken.None);
        Assert.Contains("subject-a", result[0].OwnerName);
        Assert.DoesNotContain("联系人", result[0].OwnerName);
    }

    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory
    { public HttpClient CreateClient(string name) => client; }
    private sealed class DirectoryHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.AreEqual("administrator-token", request.Headers.Authorization?.Parameter);
            Assert.AreEqual("/api/identity/admin/applicant-names", request.RequestUri!.AbsolutePath);
            var ids = await request.Content!.ReadFromJsonAsync<string[]>(ct);
            Assert.HasCount(1, ids!);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new Dictionary<string, string> { ["subject-a"] = "applicant-account" }) };
        }
    }
}
