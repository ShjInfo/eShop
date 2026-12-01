using System.Net;
using System;
using System.Threading.Tasks;
using System.Net.Http;
using System.Collections.Generic;
using System.Linq;
using Npgsql;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

[TestClass]
[DoNotParallelize]
public sealed class IdentityApiIntegrationTests
{
    private HttpClient Client = null!;
    private string _connectionString = string.Empty;

    [TestInitialize]
    public async Task ResetUsersAsync()
    {
        var address = Environment.GetEnvironmentVariable("ESHOP_TEST_IDENTITY_API_BASE");
        var connection = Environment.GetEnvironmentVariable("ESHOP_TEST_IDENTITY_API_CONNECTION");
        if (string.IsNullOrWhiteSpace(address) || string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("Live legacy tests require an explicitly isolated ESHOP_TEST_IDENTITY_API_BASE and ESHOP_TEST_IDENTITY_API_CONNECTION; never use the running business Identity host.");
        Assert.IsTrue(Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Scheme is "http" or "https", "Use a dedicated loopback Identity test host.");
        var configured = new NpgsqlConnectionStringBuilder(connection);
        Assert.IsTrue(configured.Database?.StartsWith("eshop_identity_api_tests_", StringComparison.Ordinal) == true, "The dedicated API database must have the eshop_identity_api_tests_ prefix.");
        _connectionString = configured.ConnectionString;
        Client = new(new HttpClientHandler
        {
            // Only an explicitly configured loopback test host can use its local development certificate.
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        }) { BaseAddress = uri };
        using var response = await Client.PostAsync("api/identity/test/reset-users", new StringContent(string.Empty));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, "测试用户重置失败");
    }

    [TestCleanup]
    public void DisposeClient() => Client?.Dispose();

    [TestMethod]
    public async Task DevelopmentIdentityApiFullUsernameAndGuestLoop()
    {
        var reset = await Client.PostAsync("api/identity/test/reset-users", new StringContent(string.Empty));
        Assert.AreEqual(HttpStatusCode.OK, reset.StatusCode, "测试用户重置失败");

        var alice = await GetTokenAsync("alice");
        var bob = await GetTokenAsync("bob");
        Assert.IsFalse(string.IsNullOrWhiteSpace(alice));
        Assert.IsFalse(string.IsNullOrWhiteSpace(bob));

        var unique = "integration-" + Guid.NewGuid().ToString("N")[..8];
        Assert.AreEqual(HttpStatusCode.OK, await UpdateUsernameAsync(alice, unique));
        Assert.AreEqual(HttpStatusCode.Conflict, await UpdateUsernameAsync(bob, unique));
        Assert.AreEqual(HttpStatusCode.Conflict, await UpdateUsernameAsync(alice, unique + "-again"));

        var guestToken = await GetGuestTokenAsync();
        using var registrationRequest = new HttpRequestMessage(HttpMethod.Post, "api/identity/account/register");
        registrationRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", guestToken);
        registrationRequest.Content = JsonContent.Create(new { userName = "integration-upgrade-" + Guid.NewGuid().ToString("N")[..8], password = "Pass123$", confirmPassword = "Pass123$" });
        var registration = await Client.SendAsync(registrationRequest);
        Assert.AreEqual(HttpStatusCode.OK, registration.StatusCode);

        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync();
        await using var history = new NpgsqlCommand("SELECT COUNT(*) FROM \"UsernameHistories\" WHERE \"UserName\" = @name", db);
        history.Parameters.AddWithValue("name", unique);
        Assert.AreEqual(1L, (long)(await history.ExecuteScalarAsync())!);

        using var infoRequest = new HttpRequestMessage(HttpMethod.Get, "connect/userinfo");
        infoRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", guestToken);
        var info = await Client.SendAsync(infoRequest);
        // Registration upgrades the identity and invalidates the previous guest security stamp.
        Assert.AreEqual(HttpStatusCode.Unauthorized, info.StatusCode);
    }

    [TestMethod]
    public async Task LogoutReturnsSuccessAndClearsIdentityCookie()
    {
        var guestToken = await GetGuestTokenAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/identity/account/logout");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", guestToken);
        request.Headers.Add("Cookie", ".AspNetCore.idsrv=existing-session");
        request.Content = JsonContent.Create(new { machineId = "integration-test" });

        using var response = await Client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<LogoutResponse>();
        Assert.IsNotNull(body);
        Assert.IsTrue(body.Succeeded);
        Assert.IsNotNull(body.Guest);
        Assert.IsFalse(string.IsNullOrWhiteSpace(body.Guest.Token));
        Assert.IsFalse(string.IsNullOrWhiteSpace(body.Guest.Id));

        var setCookie = response.Headers.GetValues("Set-Cookie").Single();
        StringAssert.Contains(setCookie, "idsrv=;");
        StringAssert.Contains(setCookie, "expires=Thu, 01 Jan 1970");
    }

    [TestMethod]
    public async Task FormalUserCanBindMachineAfterLogin()
    {
        var token = await GetTokenAsync("alice");
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/identity/account/machine-binding");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        // The password token is bound to the client machine; a different machine must be rejected.
        request.Content = JsonContent.Create(new { machineId = "integration-test" });

        using var response = await Client.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task SessionSynchronizationLetsBackendChooseGuestIdentity()
    {
        using var response = await Client.PostAsJsonAsync(
            "api/identity/account/session",
            new { machineId = "integration-session-machine" });

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.IsTrue(json.RootElement.GetProperty("is_guest").GetBoolean());
        Assert.IsFalse(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("access_token").GetString()));
    }

    private async Task<string> GetTokenAsync(string userName)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "identity-integration", ["client_secret"] = "integration-secret",
            ["grant_type"] = "password", ["username"] = userName, ["password"] = "Pass123$",
            ["scope"] = "openid profile roles", ["machine_id"] = "integration-test"
        });
        var response = await Client.PostAsync("connect/token", content);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("access_token").GetString()!;
    }

    private async Task<string> GetGuestTokenAsync()
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "maui", ["client_secret"] = "secret", ["grant_type"] = "guest",
            ["scope"] = "openid profile roles", ["machine_id"] = "integration-test"
        });
        var response = await Client.PostAsync("connect/token", content);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("access_token").GetString()!;
    }

    private async Task<HttpStatusCode> UpdateUsernameAsync(string token, string userName)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/identity/account/username");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new { userName });
        return (await Client.SendAsync(request)).StatusCode;
    }

    private sealed class LogoutResponse
    {
        public bool Succeeded { get; init; }
        public GuestResponse? Guest { get; init; }
    }

    private sealed class GuestResponse
    {
        public string Id { get; init; } = string.Empty;
        public string Token { get; init; } = string.Empty;
    }

}
