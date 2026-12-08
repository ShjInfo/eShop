using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Duende.IdentityServer.Models;
using eShop.Identity.API.Configuration;
using eShop.PlatformGateway;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace eShop.PlatformGateway.UnitTests;

[TestClass]
public sealed class GatewayTests
{
    private const string Origin = "https://public.eshop.test";

    [TestMethod]
    public async Task IdentityDiscoveryAndIssuedTokensUseSamePublicIssuerWhileInternalValidationWorks()
    {
        var ib = WebApplication.CreateBuilder();
        ib.Logging.ClearProviders();
        ib.WebHost.UseUrls("http://127.0.0.1:0");
        ib.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Identity:PublicUrl"] = Origin + "/identity" });
        ib.Services.AddIdentityServer(o => { o.IssuerUri = PublicIdentityEndpoint.GetIssuer(ib.Configuration); o.KeyManagement.Enabled = false; })
            .AddInMemoryClients([new Client { ClientId = "gateway-test", ClientSecrets = [new Secret("test-secret".Sha256())], AllowedGrantTypes = GrantTypes.ClientCredentials, AllowedScopes = ["shops"] }])
            .AddInMemoryApiScopes([new ApiScope("shops")])
            .AddInMemoryApiResources([new ApiResource("shops") { Scopes = ["shops"] }])
            .AddDeveloperSigningCredential(persistKey: false);
        await using var identity = ib.Build();
        identity.UsePublicIdentityEndpoint(ib.Configuration);
        identity.UseIdentityServer();
        await identity.StartAsync();
        var upstream = Address(identity);
        await using var gateway = await GatewayAsync(upstream, upstream);
        using var client = gateway.GetTestClient();
        using var discovery = JsonDocument.Parse(await client.GetStringAsync("/identity/.well-known/openid-configuration"));
        foreach (var name in new[] { "issuer", "authorization_endpoint", "token_endpoint", "jwks_uri", "end_session_endpoint" })
            StringAssert.StartsWith(discovery.RootElement.GetProperty(name).GetString()!, Origin + "/identity");
        using var keys = await client.GetAsync("/identity/.well-known/openid-configuration/jwks");
        Assert.AreEqual(HttpStatusCode.OK, keys.StatusCode);
        async Task<string> TokenAsync()
        {
            using var response = await client.PostAsync("/identity/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["client_id"] = "gateway-test", ["client_secret"] = "test-secret", ["grant_type"] = "client_credentials", ["scope"] = "shops" }));
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            using var token = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return token.RootElement.GetProperty("access_token").GetString()!;
        }
        var first = await TokenAsync();
        var second = await TokenAsync();
        foreach (var token in new[] { first, second })
            Assert.AreEqual(Origin + "/identity", new JwtSecurityTokenHandler().ReadJwtToken(token).Issuer);

        // Existing platform services use loopback metadata, not a round trip through the public tunnel.
        var vb = WebApplication.CreateBuilder();
        vb.WebHost.UseTestServer();
        vb.Logging.ClearProviders();
        vb.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Identity:Url"] = upstream, ["Identity:Audience"] = "shops", ["DevelopmentAuthentication:Enabled"] = "false" });
        // This gateway test checks discovery/signing interoperability; database-backed account authorization is covered by UnifiedAuthenticationTests.
        vb.Services.AddAuthentication().AddJwtBearer(options=>{options.Authority=upstream;options.RequireHttpsMetadata=false;options.Audience="shops";});
        vb.Services.AddAuthorization();
        await using var validator = vb.Build();
        validator.UseAuthentication();
        validator.UseAuthorization();
        validator.MapGet("/check", () => "valid").RequireAuthorization();
        await validator.StartAsync();
        using var validationClient = validator.GetTestClient();
        validationClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", second);
        Assert.AreEqual("valid", await validationClient.GetStringAsync("/check"));
    }

    [TestMethod]
    public async Task PlatformRequestsKeepBodiesCredentialsRangesAndPrivateCacheHeaders()
    {
        var pb = WebApplication.CreateBuilder();
        pb.WebHost.UseUrls("http://127.0.0.1:0");
        pb.Logging.ClearProviders();
        await using var platform = pb.Build();
        platform.MapPost("/api/probe", async (Microsoft.AspNetCore.Http.HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return new { authorization = context.Request.Headers.Authorization.ToString(), agentKey = context.Request.Headers["X-Shop-Agent-Key"].ToString(), body = await new StreamReader(context.Request.Body).ReadToEndAsync() };
        });
        platform.MapGet("/api/package", () => Microsoft.AspNetCore.Http.Results.Bytes([1, 2, 3, 4], "application/zip", enableRangeProcessing: true));
        await platform.StartAsync();
        await using var gateway = await GatewayAsync(Address(platform), Address(platform));
        using var client = gateway.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/platform-admin-api/api/probe");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "sample");
        request.Headers.Add("X-Shop-Agent-Key", "agent-sample");
        request.Content = new StringContent("configuration-body");
        using var response = await client.SendAsync(request);
        Assert.IsTrue(response.Headers.CacheControl!.NoStore);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("Bearer sample", body.RootElement.GetProperty("authorization").GetString());
        Assert.AreEqual("agent-sample", body.RootElement.GetProperty("agentKey").GetString());
        Assert.AreEqual("configuration-body", body.RootElement.GetProperty("body").GetString());
        using var range = new HttpRequestMessage(HttpMethod.Get, "/api/package");
        range.Headers.Range = new RangeHeaderValue(1, 2);
        using var partial = await client.SendAsync(range);
        Assert.AreEqual(HttpStatusCode.PartialContent, partial.StatusCode);
        CollectionAssert.AreEqual(new byte[] { 2, 3 }, await partial.Content.ReadAsByteArrayAsync());
    }

    [TestMethod]
    public async Task PublicHttpRedirectsAndTrustedTunnelHttpsAvoidsRedirectLoops()
    {
        await using var gateway = await GatewayAsync("http://127.0.0.1:1", "http://127.0.0.1:1");
        using var client = gateway.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/gateway/health?q=1");
        request.Headers.Host = "public.eshop.test";
        using var response = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.PermanentRedirect, response.StatusCode);
        Assert.AreEqual(Origin + "/gateway/health?q=1", response.Headers.Location!.AbsoluteUri);
        using var tunnel = new HttpRequestMessage(HttpMethod.Get, "/gateway/health");
        tunnel.Headers.Host = "public.eshop.test";
        tunnel.Headers.Add("X-Forwarded-Proto", "https");
        using var forwarded = await client.SendAsync(tunnel);
        Assert.AreEqual(HttpStatusCode.OK, forwarded.StatusCode);
    }

    // 配置分层（WK-20261208-11）：仓库 appsettings 不再写生产域名；对外地址缺失或非法时
    // 网关必须启动即失败（快速失败），不得静默使用错误地址。
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("http://public.eshop.test")]
    [DataRow("https://public.eshop.test/some-path")]
    public void MissingOrInvalidPublicUrlFailsFast(string? publicUrl)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gateway:PublicUrl"] = publicUrl,
            ["Gateway:IdentityUpstream"] = "http://127.0.0.1:1",
            ["Gateway:PlatformUpstream"] = "http://127.0.0.1:1"
        });
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.Services.AddPlatformGateway(builder.Configuration));
    }

    private static string Address(WebApplication app) => app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    private static async Task<WebApplication> GatewayAsync(string identity, string platform)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["AllowedHosts"] = "localhost;127.0.0.1;public.eshop.test", ["Gateway:PublicUrl"] = Origin, ["Gateway:IdentityUpstream"] = identity, ["Gateway:PlatformUpstream"] = platform });
        builder.Services.AddPlatformGateway(builder.Configuration);
        var app = builder.Build();
        app.UsePlatformGateway();
        await app.StartAsync();
        return app;
    }
}
