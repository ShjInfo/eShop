using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using eShop.Identity.API.Configuration;
using eShop.Identity.API.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Duende.IdentityServer.Stores;
using Microsoft.IdentityModel.Tokens;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

[TestClass]
public sealed class SessionTokenTests
{
    [TestMethod]
    public async Task RenewalIssuesFreshJwtWithAudienceExpiryAndCurrentRoles()
    {
        var profile = new CurrentProfile { Roles = new[] { "Registered" } };
        await using var app = await CreateAppAsync(profile);
        using var client = app.GetTestClient();
        var first = await RenewAsync(client);
        var second = await RenewAsync(client);
        Assert.AreNotEqual(first.AccessToken, second.AccessToken);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(second.AccessToken);
        var credentials = await app.Services.GetRequiredService<IKeyMaterialService>().GetSigningCredentialsAsync();
        new JwtSecurityTokenHandler().ValidateToken(second.AccessToken, new TokenValidationParameters
        {
            ValidIssuer = "https://identity.test", ValidAudience = "shops", IssuerSigningKey = credentials.Key,
            ValidateIssuerSigningKey = true, ValidateLifetime = true, ClockSkew = TimeSpan.Zero
        }, out _);
        Assert.IsTrue(jwt.Audiences.Contains("shops"));
        Assert.IsTrue(jwt.Claims.Any(x => x.Type == "scope" && x.Value == "shops"));
        Assert.IsTrue(jwt.Claims.Any(x => x.Type == "role" && x.Value == "Registered"));
        Assert.IsFalse(jwt.Claims.Any(x => x.Type == "role" && x.Value == "Guests"));
        Assert.IsFalse(jwt.Claims.Any(x => x.Type == "guest"));
        Assert.IsFalse(jwt.Claims.Any(x => x.Type == "scope" && x.Value == "platform-admin"));
        Assert.AreEqual(second.ExpiresAt.ToUnixTimeSeconds(), new DateTimeOffset(jwt.ValidTo).ToUnixTimeSeconds());
        Assert.IsTrue(second.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(119));
        Assert.IsTrue(second.ExpiresIn > 7100 && second.ExpiresIn <= 7200);
    }

    [TestMethod]
    public async Task RoleChangesAreProjectedWithoutReplayingOldRoleClaims()
    {
        var profile = new CurrentProfile { Roles = new[] { "Registered", "PlatformAdministrators" } };
        await using var app = await CreateAppAsync(profile);
        using var client = app.GetTestClient();
        var admin = new JwtSecurityTokenHandler().ReadJwtToken((await RenewAsync(client)).AccessToken);
        Assert.IsTrue(admin.Audiences.Contains("platform-admin"));
        profile.Roles = new[] { "Guests" };
        var guest = new JwtSecurityTokenHandler().ReadJwtToken((await RenewAsync(client)).AccessToken);
        Assert.IsFalse(guest.Audiences.Contains("platform-admin"));
        Assert.IsFalse(guest.Audiences.Contains("shops"));
        Assert.IsTrue(guest.Claims.Any(x => x.Type == "role" && x.Value == "Guests"));
    }

    [TestMethod]
    public async Task InactiveAccountsAndForeignClientTokensCannotBeRenewed()
    {
        var profile = new CurrentProfile { Active = false };
        await using var app = await CreateAppAsync(profile);
        using var client = app.GetTestClient();
        using var inactive = await client.PostAsync("/renew", null, CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Unauthorized, inactive.StatusCode);
        profile.Active = true;
        using var foreign = await client.PostAsync("/renew?clientId=other-client", null, CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Unauthorized, foreign.StatusCode);
    }

    [TestMethod]
    public async Task RenewalPicksUpNewAdministratorPersonBindingWithoutAnotherLogin()
    {
        var profile = new CurrentProfile { Roles = new[] { "Registered", "PlatformAdministrators" } };
        await using var app = await CreateAppAsync(profile);
        using var client = app.GetTestClient();
        var before = new JwtSecurityTokenHandler().ReadJwtToken((await RenewAsync(client)).AccessToken);
        Assert.IsFalse(before.Claims.Any(claim => claim.Type == "global_person_id"));
        profile.PersonId = Guid.NewGuid().ToString("D");
        var after = new JwtSecurityTokenHandler().ReadJwtToken((await RenewAsync(client)).AccessToken);
        Assert.AreEqual(profile.PersonId, after.Claims.Single(claim => claim.Type == "global_person_id").Value);
        Assert.IsTrue(after.Audiences.Contains("platform-admin"));
    }

    private static async Task<IssuedSessionToken> RenewAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/renew", null, CancellationToken.None);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<IssuedSessionToken>(CancellationToken.None))!;
    }

    [TestMethod]
    public async Task SessionRefreshUsesPublicIssuerEvenWhenRequestedThroughLocalEndpoint()
    {
        await using var app = await CreateAppAsync(new CurrentProfile(), "https://public.eshop.test/identity");
        using var client = app.GetTestClient();
        var first = await RenewAsync(client);
        var refreshed = await RenewAsync(client);
        Assert.AreNotEqual(first.AccessToken, refreshed.AccessToken);
        Assert.AreEqual("https://public.eshop.test/identity", new JwtSecurityTokenHandler().ReadJwtToken(refreshed.AccessToken).Issuer);
    }

    private static async Task<WebApplication> CreateAppAsync(CurrentProfile profile, string publicUrl = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Configuration["Identity:Url"] = "https://identity.test";
        builder.Configuration["Identity:PublicUrl"] = publicUrl;
        builder.Services.AddIdentityServer(options => { options.IssuerUri = PublicIdentityEndpoint.GetIssuer(builder.Configuration); options.KeyManagement.Enabled = false; })
            .AddInMemoryClients(Config.GetClients(builder.Configuration))
            .AddInMemoryApiResources(Config.GetApis()).AddInMemoryApiScopes(Config.GetApiScopes())
            .AddInMemoryIdentityResources(Config.GetResources()).AddDeveloperSigningCredential(persistKey: false);
        builder.Services.AddSingleton<IProfileService>(profile);
        builder.Services.AddSingleton<IAccountPermissionStore>(new TestPermissions());
        builder.Services.AddTransient<SessionTokenIssuer>();
        var app = builder.Build();
        app.UseIdentityServer();
        app.MapPost("/renew", async (SessionTokenIssuer issuer, Microsoft.AspNetCore.Http.HttpContext context) =>
        {
            var subject = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("sub", "test-user"), new Claim("client_id", context.Request.Query["clientId"].FirstOrDefault() ?? "maui"),
                new Claim("guest", "true"), new Claim("role", "Guests")
            }, "verified"));
            try { return Microsoft.AspNetCore.Http.Results.Ok(await issuer.IssueAsync(subject, "test-user", profile.Roles)); }
            catch (UnauthorizedAccessException) { return Microsoft.AspNetCore.Http.Results.Unauthorized(); }
        });
        await app.StartAsync();
        return app;
    }

    private sealed class CurrentProfile : IProfileService
    {
        public string[] Roles { get; set; } = new[] { "Registered" };
        public bool Active { get; set; } = true;
        public string PersonId { get; set; }
        public Task GetProfileDataAsync(ProfileDataRequestContext context)
        {
            context.IssuedClaims = new List<Claim> { new("sub", "test-user") };
            context.IssuedClaims.AddRange(Roles.Select(role => new Claim("role", role)));
            if (PersonId is not null) context.IssuedClaims.Add(new Claim("global_person_id", PersonId));
            return Task.CompletedTask;
        }
        public Task IsActiveAsync(IsActiveContext context) { context.IsActive = Active; return Task.CompletedTask; }
    }

    private sealed class TestPermissions:IAccountPermissionStore
    {
        public Task<IReadOnlyList<string>> GetScopesAsync(IReadOnlyCollection<string> roles,CancellationToken ct=default)
            =>Task.FromResult(eShop.ServiceDefaults.AccountPermissions.Scopes(roles));
    }
}
