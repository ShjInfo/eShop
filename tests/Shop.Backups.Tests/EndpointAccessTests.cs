using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using eShop.Shop.Backups;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Shop.Backups.Tests;

[TestClass]
public sealed class EndpointAccessTests
{
    [TestMethod]
    public async Task OtherCustomersCannotReadStatusOrKeysAndOwnerCannotApprove()
    {
        var root=Path.Combine(Path.GetTempPath(),"eshop-endpoint-test-"+Guid.NewGuid().ToString("N"));
        var target=new BackupTarget(910002,Guid.NewGuid(),Guid.NewGuid(),"接口验收店","Host=invalid;Database=not_opened",Path.Combine(root,"storage"));
        var builder=WebApplication.CreateBuilder();builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("fixture").AddScheme<AuthenticationSchemeOptions,FixtureAuthentication>("fixture",_=>{});
        builder.Services.AddAuthorization();builder.Services.AddSingleton(new ShopBackupOptions{Root=root});
        builder.Services.AddSingleton<BackupStore>();builder.Services.AddSingleton<BackupTools>();builder.Services.AddSingleton<ShopBackupEngine>();
        builder.Services.AddSingleton<IBackupTargetProvider>(new Targets(target));builder.Services.AddSingleton<BackupCoordinator>();
        await using var app=builder.Build();app.UseAuthentication();app.UseAuthorization();
        app.MapShopRecovery("/recovery",(_,_)=>Task.FromResult(target),(c,_)=>Task.FromResult(c.User.IsInRole("PlatformAdministrators")));
        try
        {
            await app.StartAsync();using var client=app.GetTestClient();
            Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync("/recovery")).StatusCode);
            client.DefaultRequestHeaders.Add("X-Fixture-Person",Guid.NewGuid().ToString());
            Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync("/recovery")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync("/recovery/key")).StatusCode);
            client.DefaultRequestHeaders.Remove("X-Fixture-Person");client.DefaultRequestHeaders.Add("X-Fixture-Person",target.OwnerId.ToString());
            var status=await client.GetAsync("/recovery");Assert.AreEqual(HttpStatusCode.OK,status.StatusCode);
            Assert.IsTrue(status.Headers.CacheControl!.NoStore);Assert.IsFalse((await status.Content.ReadAsStringAsync()).Contains("ConnectionString"));
            var id=Guid.NewGuid();var request=await client.PostAsJsonAsync("/recovery/cases",new RecoverySubmission(id,"Adjustment",null,"隔离验收"));
            Assert.AreEqual(HttpStatusCode.OK,request.StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync($"/recovery/cases/{id}/decision",new RecoveryDecision(1,"approve","店主不能自审"))).StatusCode);
            client.DefaultRequestHeaders.Remove("X-Fixture-Person");client.DefaultRequestHeaders.Add("X-Fixture-Person",Guid.NewGuid().ToString());client.DefaultRequestHeaders.Add("X-Fixture-Admin","yes");
            Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync("/recovery/key")).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK,(await client.PostAsJsonAsync($"/recovery/cases/{id}/decision",new RecoveryDecision(1,"approve","平台核对方案"))).StatusCode);
        }
        finally
        {
            await app.StopAsync();Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()),Path.GetFullPath(root));
            Assert.StartsWith("eshop-endpoint-test-",Path.GetFileName(root));if(Directory.Exists(root))Directory.Delete(root,true);
        }
    }
    private sealed class Targets(BackupTarget target):IBackupTargetProvider
    {public Task<IReadOnlyList<BackupTarget>> ListAsync(CancellationToken ct)=>Task.FromResult<IReadOnlyList<BackupTarget>>([target]);}
    // This authentication scheme is registered only inside TestServer; never in a production service.
    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder)
        :AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if(!Request.Headers.TryGetValue("X-Fixture-Person",out var actor))return Task.FromResult(AuthenticateResult.NoResult());
            var claims=new List<Claim>{new("global_person_id",actor.ToString()),new(ClaimTypes.Role,"Registered"),new("scope","shops")};
            if(Request.Headers.ContainsKey("X-Fixture-Admin"))claims.Add(new(ClaimTypes.Role,"PlatformAdministrators"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims,"fixture")),"fixture")));
        }
    }
}
