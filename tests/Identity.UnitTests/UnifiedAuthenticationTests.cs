using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Duende.IdentityServer;
using Duende.IdentityModel;
using eShop.Identity.API.Configuration;
using eShop.Identity.API.Controllers;
using eShop.Identity.API.Data;
using eShop.Identity.API.Models;
using eShop.Identity.API.Services;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Identity.UnitTests;

[TestClass,DoNotParallelize]
public sealed partial class UnifiedAuthenticationTests
{
    private static readonly string Database="eshop_unified_auth_tests_"+Guid.NewGuid().ToString("N");
    private static readonly RSA Key=RSA.Create(2048);
    private static string _connection="",_master="";
    private static WebApplication _app=null!;
    private static HttpClient _client=null!;
    private const string Password="Original123$";

    [ClassInitialize]
    public static async Task Initialize(TestContext context)
    {
        var configured=Environment.GetEnvironmentVariable("ESHOP_TEST_IDENTITY_CONNECTION");
        if(string.IsNullOrWhiteSpace(configured))Assert.Inconclusive("Set ESHOP_TEST_IDENTITY_CONNECTION for isolated authentication tests.");
        _master=new NpgsqlConnectionStringBuilder(configured){Database="postgres",Pooling=false}.ConnectionString;
        _connection=new NpgsqlConnectionStringBuilder(configured){Database=Database}.ConnectionString;
        await using(var c=new NpgsqlConnection(_master))
        {await c.OpenAsync(context.CancellationToken);await using var create=new NpgsqlCommand($"CREATE DATABASE \"{Database}\"",c);await create.ExecuteNonQueryAsync(context.CancellationToken);}
        _app=await CreateApp();_client=_app.GetTestClient();
        await using var scope=_app.Services.CreateAsyncScope();
        var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.GetService<IMigrator>().MigrateAsync("20261102102435_CustomerAddressBook",context.CancellationToken);
        var users=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var legacy=User("legacy-account");
        // Seed the historical schema without asking the current EF model to write new columns.
        legacy.SecurityStamp=Guid.NewGuid().ToString("D");
        legacy.PasswordHash=new PasswordHasher<ApplicationUser>().HashPassword(legacy,Password);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "AspNetUsers" ("Id","UserName","NormalizedUserName","Email","NormalizedEmail","EmailConfirmed",
                "PasswordHash","SecurityStamp","ConcurrencyStamp","PhoneNumberConfirmed","TwoFactorEnabled","LockoutEnabled",
                "AccessFailedCount","LastActivityAt","CardHolderName","CardNumber","SecurityNumber","Expiration","Name","LastName","CardType","AccTimeSpan")
            VALUES({legacy.Id},{legacy.UserName},{legacy.UserName.ToUpperInvariant()},{legacy.Email},{legacy.Email.ToUpperInvariant()},false,
                {legacy.PasswordHash},{legacy.SecurityStamp},{legacy.ConcurrencyStamp},false,false,true,0,{legacy.LastActivityAt},
                {legacy.CardHolderName},{legacy.CardNumber},{legacy.SecurityNumber},{legacy.Expiration},{legacy.Name},{legacy.LastName},0,{TimeSpan.Zero})
            """,context.CancellationToken);
        var legacyGuid=Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO \"AspNetUserClaims\" (\"UserId\",\"ClaimType\",\"ClaimValue\") VALUES({legacy.Id},{"global_person_id"},{legacyGuid.ToString("N")})",context.CancellationToken);
        var beforeId=legacy.Id;var beforeHash=legacy.PasswordHash;
        var roles=scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        Assert.IsTrue((await roles.CreateAsync(new IdentityRole("Registered"))).Succeeded);
        await db.Database.MigrateAsync(context.CancellationToken);
        await scope.ServiceProvider.GetRequiredService<OperationalDbContext>().Database.MigrateAsync(context.CancellationToken);
        db.ApiValidationCredentials.Add(new(){Name="account-validation",SecretHash=Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("integration-service-secret"))),Active=true});
        await db.SaveChangesAsync(context.CancellationToken);
        var preserved=await db.AccountPersonBindings.SingleAsync(x=>x.UserId==beforeId,context.CancellationToken);
        Assert.AreEqual(legacyGuid,preserved.PersonGuid);
        var preservedUser=await db.Users.AsNoTracking().SingleAsync(x=>x.Id==beforeId,context.CancellationToken);
        Assert.AreEqual(beforeHash,preservedUser.PasswordHash);
        Assert.AreEqual(4,await db.AccountRolePermissions.CountAsync(context.CancellationToken));
        foreach(var role in new[]{"Guests","ShopAdministrator","PlatformAdministrators"})
        {
            var created=new IdentityRole(role);Assert.IsTrue((await roles.CreateAsync(created)).Succeeded);
            await scope.ServiceProvider.GetRequiredService<DatabaseAccountPermissions>().InitializeNewRoleAsync(created);
        }
        legacy=(await users.FindByIdAsync(beforeId))!;
        Assert.IsTrue((await users.AddToRoleAsync(legacy,"Registered")).Succeeded);
    }

    [ClassCleanup]
    public static async Task Cleanup()
    {
        _client?.Dispose();if(_app is not null)await _app.DisposeAsync();
        if(string.IsNullOrWhiteSpace(_master))return;
        if(!System.Text.RegularExpressions.Regex.IsMatch(Database,"^eshop_unified_auth_tests_[a-f0-9]{32}$"))throw new InvalidOperationException();
        NpgsqlConnection.ClearAllPools();await using var c=new NpgsqlConnection(_master);await c.OpenAsync();
        await using var drop=new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{Database}\" WITH(FORCE)",c);await drop.ExecuteNonQueryAsync();Key.Dispose();
    }

    [TestMethod]
    public async Task LoginKeepsAccountPasswordAndCanonicalPersonAndHashesRefreshCredential()
    {
        var (id,name,person,hash)=await CreateUser("ShopAdministrator");
        var token=await Login(name);
        using var jwt=JsonDocument.Parse(Base64UrlEncoder.Decode(token.AccessToken.Split('.')[1]));
        Assert.AreEqual(id,jwt.RootElement.GetProperty("sub").GetString());
        Assert.AreEqual(person.ToString("D"),jwt.RootElement.GetProperty("global_person_id").GetString());
        Assert.AreEqual(token.SessionId.ToString("D"),jwt.RootElement.GetProperty(AccountPermissions.SessionClaim).GetString());
        Assert.IsFalse((await Context(token.AccessToken)).Roles.Contains("PlatformAdministrators"));
        Assert.IsFalse((await Context(token.AccessToken)).Scopes.Contains("platform-admin"));
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(hash,(await db.Users.AsNoTracking().SingleAsync(x=>x.Id==id)).PasswordHash);
        var saved=await db.AccountRefreshCredentials.SingleAsync(x=>x.SessionId==token.SessionId);
        Assert.AreEqual(64,saved.Hash.Length);Assert.AreNotEqual(token.RefreshToken,saved.Hash);
        Assert.IsTrue(token.ExpiresIn>0&&token.ExpiresIn<=900);
    }

    [TestMethod]
    public async Task RefreshSurvivesServiceRecreationAndReplayRevokesSessionFamily()
    {
        var (_,name,_,_)=await CreateUser();var first=await Login(name);
        await using var restarted=await CreateApp();using var client=restarted.GetTestClient();
        var rotated=await Refresh(client,first.RefreshToken);
        Assert.AreEqual(first.SessionId,rotated.SessionId);Assert.AreNotEqual(first.RefreshToken,rotated.RefreshToken);
        using var replay=await client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(first.RefreshToken,"machine"));
        Assert.AreEqual(HttpStatusCode.BadRequest,replay.StatusCode);
        using var blocked=await client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(rotated.RefreshToken,"machine"));
        Assert.AreEqual(HttpStatusCode.BadRequest,blocked.StatusCode);
        using var context=new HttpRequestMessage(HttpMethod.Get,"/api/identity/auth/context");context.Headers.Authorization=new("Bearer",rotated.AccessToken);
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.SendAsync(context)).StatusCode);
    }

    [TestMethod]
    public async Task LivePermissionRemovalAndLogoutInvalidatePreviouslyIssuedAccess()
    {
        var (id,name,_,_)=await CreateUser("PlatformAdministrators");var token=await Login(name);
        using var admin=new HttpRequestMessage(HttpMethod.Get,"/platform-check");admin.Headers.Authorization=new("Bearer",token.AccessToken);
        Assert.AreEqual(HttpStatusCode.OK,(await _client.SendAsync(admin)).StatusCode);
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var users=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.IsTrue((await users.RemoveFromRoleAsync((await users.FindByIdAsync(id))!,"PlatformAdministrators")).Succeeded);
        }
        Assert.IsFalse((await Context(token.AccessToken)).Roles.Contains("PlatformAdministrators"));
        using var denied=new HttpRequestMessage(HttpMethod.Get,"/platform-check");denied.Headers.Authorization=new("Bearer",token.AccessToken);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await _client.SendAsync(denied)).StatusCode);
        using var logout=new HttpRequestMessage(HttpMethod.Post,"/api/identity/account/logout"){Content=JsonContent.Create(new LogoutRequest("machine"))};
        logout.Headers.Authorization=new("Bearer",token.AccessToken);
        Assert.AreEqual(HttpStatusCode.OK,(await _client.SendAsync(logout)).StatusCode);
        using var revoked=new HttpRequestMessage(HttpMethod.Get,"/api/identity/auth/context");revoked.Headers.Authorization=new("Bearer",token.AccessToken);
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await _client.SendAsync(revoked)).StatusCode);
        using var refresh=await _client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(token.RefreshToken,"machine"));
        Assert.AreEqual(HttpStatusCode.BadRequest,refresh.StatusCode);
    }

    [TestMethod]
    public async Task PasswordResetAndExpiryInvalidatePersistedSessions()
    {
        var (id,name,_,_)=await CreateUser();var token=await Login(name);
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var users=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByIdAsync(id))!);
        }
        using var blocked=await _client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(token.RefreshToken,"machine"));
        Assert.AreEqual(HttpStatusCode.BadRequest,blocked.StatusCode);
        var (_,secondName,_,_)=await CreateUser();var second=await Login(secondName);
        await using(var scope=_app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AccountSessions.Where(x=>x.Id==second.SessionId)
                .ExecuteUpdateAsync(update=>update.SetProperty(x=>x.ExpiresOnUtc,DateTime.UtcNow.AddSeconds(-1)));
        using var expired=await _client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(second.RefreshToken,"machine"));
        Assert.AreEqual(HttpStatusCode.BadRequest,expired.StatusCode);
    }

    [TestMethod]
    public async Task GuestUpgradeKeepsSubjectAndPersonAndMachineIdCannotUpgradeAnotherGuest()
    {
        using var guestResponse=await _client.PostAsJsonAsync("/api/identity/account/session",new SessionSyncRequest("machine",Guid.NewGuid().ToString()));
        Assert.AreEqual(HttpStatusCode.OK,guestResponse.StatusCode);
        using var guest=JsonDocument.Parse(await guestResponse.Content.ReadAsStringAsync());
        var bearer=guest.RootElement.GetProperty("access_token").GetString()!;var subject=guest.RootElement.GetProperty("subject").GetString()!;
        var before=await Context(bearer);var name="upgraded-"+Guid.NewGuid().ToString("N");
        using var request=new HttpRequestMessage(HttpMethod.Post,"/api/identity/account/register"){Content=JsonContent.Create(new RegisterRequest(name,Password,Password))};
        request.Headers.Authorization=new("Bearer",bearer);request.Headers.Add("X-Machine-Id","machine");
        using var registered=await _client.SendAsync(request);Assert.AreEqual(HttpStatusCode.OK,registered.StatusCode,await registered.Content.ReadAsStringAsync());
        var upgraded=await Login(name);var after=await Context(upgraded.AccessToken);
        Assert.AreEqual(subject,after.Subject);Assert.AreEqual(before.PersonGuid,after.PersonGuid);
        using var forged=new HttpRequestMessage(HttpMethod.Post,"/api/identity/account/register"){Content=JsonContent.Create(new RegisterRequest("separate-"+Guid.NewGuid().ToString("N"),Password,Password))};
        forged.Headers.Add("X-Machine-Id","machine");
        using var separate=await _client.SendAsync(forged);Assert.AreEqual(HttpStatusCode.OK,separate.StatusCode);
        using var created=JsonDocument.Parse(await separate.Content.ReadAsStringAsync());Assert.AreNotEqual(subject,created.RootElement.GetProperty("userId").GetString());
    }

    [TestMethod]
    public async Task ServiceDefaultAuthorizationChecksLiveRolesAndSessionRevocation()
    {
        var (id,name,_,_)=await CreateUser("PlatformAdministrators");var token=await Login(name);
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});builder.WebHost.UseTestServer();builder.Logging.ClearProviders();
        builder.Configuration["Identity:Url"]="https://identity.unified.test";
        builder.Configuration["Identity:Audience"]="platform-admin";
        builder.Configuration["Identity:IntrospectionSecret"]="integration-service-secret";
        builder.Configuration["Identity:RequireLiveAccount"]="true";
        builder.Configuration["DevelopmentAuthentication:Enabled"]="true";
        builder.AddDefaultAuthentication();
        builder.Services.Configure<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme,
            options=>options.Backchannel=_app.GetTestClient());
        builder.Services.AddHttpClient("IdentityAccountValidation").ConfigurePrimaryHttpMessageHandler(()=>_app.GetTestServer().CreateHandler());
        builder.Services.AddAuthorization(options=>options.AddPolicy("PlatformAdmin",SystemAdministrator.ConfigurePolicy));
        await using var api=builder.Build();api.UseAuthentication();api.UseAuthorization();api.MapGet("/platform",()=>"allowed").RequireAuthorization("PlatformAdmin");
        await api.StartAsync();using var client=api.GetTestClient();
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync("/platform")).StatusCode);
        client.DefaultRequestHeaders.Authorization=new("Bearer",token.AccessToken);
        Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync("/platform")).StatusCode);
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var users=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.RemoveFromRoleAsync((await users.FindByIdAsync(id))!,"PlatformAdministrators");
        }
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync("/platform")).StatusCode);
        await using(var scope=_app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AccountSessionService>().RevokeAsync(new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("sub",id),new Claim(AccountPermissions.SessionClaim,token.SessionId.ToString())})),CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync("/platform")).StatusCode);
    }

    [TestMethod]
    public async Task AuthorizationChangesAreRecordedAtomicallyAndAuditIsAdministratorOnly()
    {
        var (adminId,adminName,_,_)=await CreateUser("PlatformAdministrators");
        var (memberId,memberName,_,_)=await CreateUser();
        var admin=await Login(adminName);var member=await Login(memberName);
        using var update=new HttpRequestMessage(HttpMethod.Put,$"/api/identity/admin/users/{memberId}/roles")
            {Content=JsonContent.Create(new SetRolesRequest(new[]{"Registered","ShopAdministrator"}))};
        update.Headers.Authorization=new("Bearer",admin.AccessToken);
        using var updated=await _client.SendAsync(update);Assert.AreEqual(HttpStatusCode.OK,updated.StatusCode,await updated.Content.ReadAsStringAsync());
        using var audit=new HttpRequestMessage(HttpMethod.Get,$"/api/identity/admin/security-events?userId={memberId}");
        audit.Headers.Authorization=new("Bearer",admin.AccessToken);
        using var response=await _client.SendAsync(audit);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        var text=await response.Content.ReadAsStringAsync();Assert.IsFalse(text.Contains(member.RefreshToken,StringComparison.Ordinal));
        using var rows=JsonDocument.Parse(text);
        Assert.IsTrue(rows.RootElement.EnumerateArray().Any(row=>row.GetProperty("kind").GetString()=="roles_changed"&&row.GetProperty("actorUserId").GetString()==adminId));
        using var forbidden=new HttpRequestMessage(HttpMethod.Get,"/api/identity/admin/security-events");forbidden.Headers.Authorization=new("Bearer",member.AccessToken);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await _client.SendAsync(forbidden)).StatusCode);
        Assert.IsTrue((await Context(member.AccessToken)).Roles.Contains("ShopAdministrator"));
    }

    [TestMethod]
    public async Task DatabaseAccountDisableRevokesSessionsAndPreservesPasswordAndOwnershipIdentity()
    {
        var (_,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,person,hash)=await CreateUser("ShopAdministrator");var member=await Login(name);
        async Task SetStatus(bool active)
        {
            using var request=new HttpRequestMessage(HttpMethod.Put,$"/api/identity/admin/accounts/{person:D}/status")
                {Content=JsonContent.Create(new AccountStatusRequest(active,"账号状态集成测试"))};
            request.Headers.Authorization=new("Bearer",admin.AccessToken);
            using var response=await _client.SendAsync(request);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
        }
        await SetStatus(false);
        using var failed=await _client.PostAsJsonAsync("/api/identity/auth/login",new AccountLoginRequest(name,Password,"any-host"));
        Assert.AreEqual(HttpStatusCode.Unauthorized,failed.StatusCode);
        using var refresh=await _client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(member.RefreshToken,"any-host"));
        Assert.AreEqual(HttpStatusCode.BadRequest,refresh.StatusCode);
        await SetStatus(true);var restored=await Login(name);var current=await Context(restored.AccessToken);
        Assert.AreEqual(id,current.Subject);Assert.AreEqual(person,current.PersonGuid);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(hash,(await db.Users.AsNoTracking().SingleAsync(x=>x.Id==id)).PasswordHash);
        Assert.IsTrue(await db.AccountSecurityEvents.AnyAsync(x=>x.UserId==id&&x.Kind=="account_disabled"));
    }

    [TestMethod]
    public async Task DatabasePermissionRevocationSurvivesServiceRecreationAndIsAudited()
    {
        var (_,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (_,name,_,_)=await CreateUser();var member=await Login(name);
        string roleId;
        await using(var scope=_app.Services.CreateAsyncScope())
            roleId=(await scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>().FindByNameAsync("Registered"))!.Id;
        async Task Set(string[] scopes)
        {
            using var request=new HttpRequestMessage(HttpMethod.Put,$"/api/identity/admin/role-permissions/{roleId}")
                {Content=JsonContent.Create(new SetRolePermissionsRequest(scopes))};
            request.Headers.Authorization=new("Bearer",admin.AccessToken);
            using var response=await _client.SendAsync(request);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
        }
        try
        {
            await Set(new[]{"orders","basket","webhooks"});
            Assert.IsFalse((await Context(member.AccessToken)).Scopes.Contains("shops"));
            await using var restarted=await CreateApp();using var client=restarted.GetTestClient();
            var rotated=await Refresh(client,member.RefreshToken);
            Assert.IsFalse((await Context(rotated.AccessToken)).Scopes.Contains("shops"));
            await using var scope=_app.Services.CreateAsyncScope();
            Assert.IsTrue(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AccountSecurityEvents.AnyAsync(x=>x.Kind=="role_permissions_changed"));
        }
        finally { await Set(new[]{"orders","basket","shops","webhooks"}); }
    }

    [TestMethod]
    public async Task AdministratorCanListAndRevokeSessionsButCustomerCannot()
    {
        var (_,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,_,_)=await CreateUser();var member=await Login(name);
        using var get=new HttpRequestMessage(HttpMethod.Get,$"/api/identity/admin/sessions?subjectId={id}");
        get.Headers.Authorization=new("Bearer",admin.AccessToken);
        using var listing=await _client.SendAsync(get);Assert.AreEqual(HttpStatusCode.OK,listing.StatusCode);
        var text=await listing.Content.ReadAsStringAsync();Assert.IsFalse(text.Contains(member.RefreshToken,StringComparison.Ordinal));
        using var parsed=JsonDocument.Parse(text);
        Assert.IsTrue(parsed.RootElement.EnumerateArray().Any(s=>s.GetProperty("sessionId").GetString()==member.SessionId.ToString("D")));
        using var forbidden=new HttpRequestMessage(HttpMethod.Get,$"/api/identity/admin/sessions?subjectId={id}");forbidden.Headers.Authorization=new("Bearer",member.AccessToken);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await _client.SendAsync(forbidden)).StatusCode);
        using var revoke=new HttpRequestMessage(HttpMethod.Post,"/api/identity/admin/sessions/revoke")
            {Content=JsonContent.Create(new RevokeAccountSessionsRequest(id,member.SessionId.ToString("D")))};
        revoke.Headers.Authorization=new("Bearer",admin.AccessToken);
        Assert.AreEqual(HttpStatusCode.OK,(await _client.SendAsync(revoke)).StatusCode);
        using var refresh=await _client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(member.RefreshToken,"same"));
        Assert.AreEqual(HttpStatusCode.BadRequest,refresh.StatusCode);
    }

    [TestMethod]
    public async Task StandardIntrospectionAuthenticatesCallerAndUsesDatabaseSessions()
    {
        var (id,name,_,_)=await CreateUser();var token=await Login(name);
        async Task<JsonDocument> Inspect(string secret,string access)
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,"/connect/introspect")
                {Content=new FormUrlEncodedContent(new[]{new System.Collections.Generic.KeyValuePair<string,string>("token",access)})};
            request.Headers.Authorization=new("Basic",Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("account-validation:"+secret)));
            using var response=await _client.SendAsync(request);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }
        using(var valid=await Inspect("integration-service-secret",token.AccessToken))
        {
            Assert.IsTrue(valid.RootElement.GetProperty("active").GetBoolean());
            Assert.AreEqual(id,valid.RootElement.GetProperty("sub").GetString());
            Assert.AreEqual(JsonValueKind.String,valid.RootElement.GetProperty("scope").ValueKind);
            // Downstream services rebuild the principal from these two claims. If either is
            // filtered out of the introspection answer, every protected request fails closed.
            Assert.IsTrue(valid.RootElement.TryGetProperty("global_person_id",out var person), "响应必须包含 global_person_id");
            Assert.IsTrue(Guid.TryParse(person.GetString(),out _));
            Assert.IsTrue(valid.RootElement.TryGetProperty("role",out _), "响应必须包含 role");
        }
        using(var invalid=await Inspect("integration-service-secret","invalid"))Assert.IsFalse(invalid.RootElement.GetProperty("active").GetBoolean());
        using(var request=new HttpRequestMessage(HttpMethod.Post,"/connect/introspect")
            {Content=new FormUrlEncodedContent(new[]{new System.Collections.Generic.KeyValuePair<string,string>("token",token.AccessToken)})})
        {
            request.Headers.Authorization=new("Basic",Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("account-validation:wrong")));
            Assert.AreEqual(HttpStatusCode.Unauthorized,(await _client.SendAsync(request)).StatusCode);
        }
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var operational=scope.ServiceProvider.GetRequiredService<OperationalDbContext>();
            Assert.IsTrue(await operational.ServerSideSessions.AnyAsync(s=>s.SubjectId==id&&s.SessionId==token.SessionId.ToString("D")));
            await scope.ServiceProvider.GetRequiredService<Duende.IdentityServer.Services.ISessionManagementService>()
                .RemoveSessionsAsync(new Duende.IdentityServer.Services.RemoveSessionsContext{SubjectId=id,SessionId=token.SessionId.ToString("D")},CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<PersistentAccountSessions>().MigrateAsync(CancellationToken.None);
        }
        using(var revoked=await Inspect("integration-service-secret",token.AccessToken))Assert.IsFalse(revoked.RootElement.GetProperty("active").GetBoolean());
        using var refresh=await _client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(token.RefreshToken,"different-host"));
        Assert.AreEqual(HttpStatusCode.BadRequest,refresh.StatusCode);
    }

    [TestMethod]
    public async Task ContextRejectsUnverifiedTokensWithoutTouchingTheAuditTable()
    {
        // This endpoint is anonymous and reachable through the gateway. Auditing before the
        // token was verified let any caller grow AccountSecurityEvents at will.
        var marker=$"audit-probe-{Guid.NewGuid():N}";
        using var request=new HttpRequestMessage(HttpMethod.Get,"/api/identity/auth/context");
        request.Headers.Authorization=new("Bearer","definitely-not-a-token");
        request.Headers.TryAddWithoutValidation("X-Authorization-Resource",marker);
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await _client.SendAsync(request)).StatusCode);

        await using var scope=_app.Services.CreateAsyncScope();
        var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0,await db.AccountSecurityEvents.CountAsync(x=>x.Details!=null&&x.Details.Contains(marker)));
    }

    [TestMethod]
    public async Task ExistingSessionsMigrateWithoutChangingIdentityOrExpiry()
    {
        var (id,_,_,_)=await CreateUser();var sessionId=Guid.NewGuid();var expires=DateTime.UtcNow.AddDays(3);
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();var user=await db.Users.SingleAsync(x=>x.Id==id);
            db.AccountSessions.Add(new(){Id=sessionId,UserId=id,SecurityStamp=user.SecurityStamp,MachineId="old-label",CreatedOnUtc=DateTime.UtcNow,ExpiresOnUtc=expires});
            await db.SaveChangesAsync();await scope.ServiceProvider.GetRequiredService<PersistentAccountSessions>().MigrateAsync(CancellationToken.None);
        }
        await using var restarted=await CreateApp();await using var fresh=restarted.Services.CreateAsyncScope();
        var saved=await fresh.ServiceProvider.GetRequiredService<ApplicationDbContext>().AccountSessions.SingleAsync(x=>x.Id==sessionId);
        Assert.AreEqual(id,saved.UserId);Assert.IsNotNull(saved.ServerSessionKey);
        Assert.IsTrue(Math.Abs((saved.ExpiresOnUtc-expires).TotalMilliseconds)<1);
        Assert.IsTrue(await fresh.ServiceProvider.GetRequiredService<PersistentAccountSessions>().IsActiveAsync(saved,CancellationToken.None));
    }

    [TestMethod]
    public async Task WrongPasswordIsRejectedAndHostChangesDoNotChangeDatabaseIdentity()
    {
        var (id,name,person,_)=await CreateUser();
        using var wrong=await _client.PostAsJsonAsync("/api/identity/auth/login",new AccountLoginRequest(name,"Wrong123$","machine"));
        Assert.AreEqual(HttpStatusCode.Unauthorized,wrong.StatusCode);
        var token=await Login(name);
        using var device=await _client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(token.RefreshToken,"other-machine"));
        Assert.AreEqual(HttpStatusCode.OK,device.StatusCode);
        var observed=(await device.Content.ReadFromJsonAsync<AccountTokenResponse>())!;
        Assert.AreEqual(token.SessionId,observed.SessionId);
        var current=await Context(observed.AccessToken);
        Assert.AreEqual(id,current.Subject);Assert.AreEqual(person,current.PersonGuid);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.IsTrue(await db.AccountSecurityEvents.AnyAsync(x=>x.SessionId==token.SessionId&&x.Kind=="refresh_rotated"&&x.ObservedDevice=="other-machine"));
    }

    [TestMethod]
    public async Task CustomerStatusRequiresReasonAuditsOnceAndRejectsStaleOrUnauthorizedChanges()
    {
        var (adminId,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,_,hash)=await CreateUser();var member=await Login(name);
        await using(var scope=_app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AccountPersonBindings.Where(x=>x.UserId==id).ExecuteDeleteAsync();
        var operation=Guid.NewGuid();
        async Task<HttpResponseMessage> Send(AccountStatusRequest body,string? token=null)
        {
            using var request=new HttpRequestMessage(HttpMethod.Put,$"/api/identity/admin/accounts/by-subject/{id}/status")
                {Content=JsonContent.Create(body)};
            request.Headers.Authorization=new("Bearer",token??admin.AccessToken);return await _client.SendAsync(request);
        }
        using(var blank=await Send(new(false,"  ",true,operation)))Assert.AreEqual(HttpStatusCode.BadRequest,blank.StatusCode);
        using(var denied=await Send(new(false,"无权限操作",true,operation),member.AccessToken))Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        // Authenticating the member repairs its binding; remove it again to test the subject-only route.
        await using(var scope=_app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AccountPersonBindings.Where(x=>x.UserId==id).ExecuteDeleteAsync();
        var body=new AccountStatusRequest(false,"  风控核实，暂停账号  ",true,operation);
        using(var saved=await Send(body))Assert.AreEqual(HttpStatusCode.OK,saved.StatusCode,await saved.Content.ReadAsStringAsync());
        using(var retry=await Send(body))Assert.AreEqual(HttpStatusCode.OK,retry.StatusCode);
        using(var reused=await Send(body with{Reason="另一项理由"}))Assert.AreEqual(HttpStatusCode.Conflict,reused.StatusCode);
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var logs=await db.ActivityLogs.AsNoTracking().Where(log=>log.UserId==id).ToListAsync();Assert.AreEqual(1,logs.Count);
            var log=logs.Single();Assert.AreEqual(adminId,log.PersonId);Assert.AreEqual(adminName,log.ActorName);
            Assert.AreEqual(name,log.UserName);Assert.IsTrue(log.OldActive);Assert.IsFalse(log.NewActive);
            Assert.AreEqual("风控核实，暂停账号",log.Reason);Assert.Contains(log.Reason,log.Comment);Assert.IsNull(log.PersonGuid);
            Assert.AreEqual(ActivityLogType.CustomerStatusKeyword,(await db.ActivityLogTypes.FindAsync(log.ActivityLogTypeId))!.SystemKeyword);
            Assert.AreEqual(hash,(await db.Users.AsNoTracking().SingleAsync(user=>user.Id==id)).PasswordHash);
            Assert.IsTrue(await db.AccountSessions.Where(session=>session.UserId==id).AllAsync(session=>session.RevokedOnUtc!=null));
        }
        using(var stale=await Send(new(true,"已核实，恢复使用",true,Guid.NewGuid())))Assert.AreEqual(HttpStatusCode.Conflict,stale.StatusCode);
        using(var enabled=await Send(new(true,"已核实，恢复使用",false,Guid.NewGuid())))Assert.AreEqual(HttpStatusCode.OK,enabled.StatusCode);
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.AreEqual(2,await db.ActivityLogs.CountAsync(log=>log.UserId==id));
            Assert.IsNull((await db.Users.AsNoTracking().SingleAsync(user=>user.Id==id)).LockoutEnd);
        }
    }

    [TestMethod]
    public async Task CustomerRolesRequireAdministratorAndReturnCurrentDatabaseMembershipCounts()
    {
        var (_,name,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(name);
        var (_,memberName,_,_)=await CreateUser();var member=await Login(memberName);
        using(var anonymous=await _client.GetAsync("/api/identity/admin/customers/roles"))Assert.AreEqual(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        async Task<HttpResponseMessage> Read(string token)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,"/api/identity/admin/customers/roles");
            request.Headers.Authorization=new("Bearer",token);return await _client.SendAsync(request);
        }
        using(var denied=await Read(member.AccessToken))Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        using var response=await Read(admin.AccessToken);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        Assert.IsTrue(response.Headers.CacheControl!.NoStore);
        var roles=(await response.Content.ReadFromJsonAsync<List<IdentityCustomerRoleSummary>>())!;
        Assert.IsTrue(roles.Any(x=>x.Name=="PlatformAdministrators"));
        var registered=roles.Single(x=>x.Name=="Registered");Assert.AreEqual("REGISTERED",registered.NormalizedName);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(await db.UserRoles.CountAsync(x=>x.RoleId==registered.Id),registered.MemberCount);
        Assert.IsGreaterThanOrEqualTo(2,registered.MemberCount);
    }

    [TestMethod]
    public async Task RuntimeErrorsPersistOutsideBusinessTransactionsWithRequestContextAndRedactedSecrets()
    {
        var (id,_,_,_)=await CreateUser();
        var http=new DefaultHttpContext();http.User=new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub",id)],"test"));
        http.Connection.RemoteIpAddress=System.Net.IPAddress.Loopback;http.Request.Method="GET";http.Request.Path="/test/runtime-error";
        http.Request.QueryString=new QueryString("?access_token=query-secret");http.Request.Headers.Referer="https://example.test/page?password=ref-secret";
        var contexts=new HttpContextAccessor{HttpContext=http};var queue=new RuntimeLogQueue();
        using var provider=new PostgresErrorLoggerProvider(queue,contexts,"test-service");var logger=provider.CreateLogger("RuntimeTest");
        var ex=new InvalidOperationException("password=db-secret Authorization: Bearer bearer-secret {\"access_token\":\"json-secret\"}");
        logger.LogInformation("not an error");logger.LogWarning("not an exception");
        logger.LogError(ex,"runtime integration failure");logger.LogError(ex,"duplicate framework report");
        contexts.HttpContext=null;
        using var writer=new RuntimeLogWriter(_connection,queue);await writer.StartAsync(CancellationToken.None);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));await writer.StopAsync(timeout.Token);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var rows=await db.SystemLogs.Where(x=>x.ShortMessage.Contains("test-service")).ToListAsync();Assert.HasCount(1,rows);
        var log=rows.Single();Assert.AreEqual(40,log.LogLevelId);Assert.AreEqual(id,log.PersonId);Assert.AreEqual("127.0.0.1",log.IpAddress);
        Assert.AreEqual("GET /test/runtime-error",log.PageUrl);Assert.AreEqual("https://example.test/page",log.ReferrerUrl);
        Assert.Contains("InvalidOperationException",log.FullMessage);Assert.Contains("[REDACTED]",log.FullMessage);
        foreach(var secret in new[]{"db-secret","bearer-secret","json-secret","query-secret","ref-secret"})
            Assert.DoesNotContain(secret,log.FullMessage+log.ShortMessage+log.ReferrerUrl+log.PageUrl);
    }

    [TestMethod]
    public async Task ClientHeartbeatErrorReportWritesLogAndCanBeQueriedByAdministrator()
    {
        var (_,name,_,_)=await CreateUser("PlatformAdministrators");var login=await Login(name);
        using var request=new HttpRequestMessage(HttpMethod.Post,"/api/identity/account/heartbeat")
            {Content=JsonContent.Create(new HeartbeatRequest("ClientApp test failure password=client-secret"))};
        request.Headers.Authorization=new("Bearer",login.AccessToken);
        using var response=await _client.SendAsync(request);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        using var read=new HttpRequestMessage(HttpMethod.Get,"/api/identity/admin/logs");read.Headers.Authorization=new("Bearer",login.AccessToken);
        using var result=await _client.SendAsync(read);var page=(await result.Content.ReadFromJsonAsync<PlatformLogPage>())!;
        var row=page.Items.Single(x=>x.FullMessage.Contains("ClientApp test failure"));
        Assert.AreEqual("Client heartbeat error report",row.ShortMessage);Assert.AreEqual(40,row.LogLevelId);
        Assert.DoesNotContain("client-secret",row.FullMessage);Assert.Contains("[REDACTED]",row.FullMessage);Assert.AreEqual("ClientApp",row.PageUrl);
        using var batch=new HttpRequestMessage(HttpMethod.Post,"/api/identity/account/heartbeat")
            {Content=JsonContent.Create(new HeartbeatRequest(JsonSerializer.Serialize(new[]{
                new ClientErrorReport(DateTimeOffset.UtcNow,"Page.Test","batch-one","stack-one"),
                new ClientErrorReport(DateTimeOffset.UtcNow,"HTTP.Test","batch-two","stack-two")})))};
        batch.Headers.Authorization=new("Bearer",login.AccessToken);
        using var uploaded=await _client.SendAsync(batch);Assert.AreEqual(HttpStatusCode.OK,uploaded.StatusCode);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(2,await db.SystemLogs.CountAsync(x=>x.ShortMessage.Contains("batch-one")||x.ShortMessage.Contains("batch-two")));
    }

    [TestMethod]
    public async Task RuntimeLogDatabaseFailureKeepsQueuedErrorAndRetriesAfterRecovery()
    {
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var queue=new RuntimeLogQueue();var marker="retry-log-"+Guid.NewGuid();
        var signal=new DeferredLogSignal();var previous=Console.Error;
        using var writer=new RuntimeLogWriter(_connection,queue);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Log\" RENAME TO \"LogRuntimeHold\"");
        try
        {
            Console.SetError(signal);
            queue.TryWrite(new RuntimeLogEntry(40,marker,"retry preserved", "missing-account",null,null,null,DateTime.UtcNow));
            await writer.StartAsync(CancellationToken.None);
            await signal.Failed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            Console.SetError(previous);
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"LogRuntimeHold\" RENAME TO \"Log\"");
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));await writer.StopAsync(timeout.Token);
        }
        var log=await db.SystemLogs.SingleAsync(x=>x.ShortMessage==marker);Assert.IsNull(log.PersonId);
        Assert.AreEqual("retry preserved",log.FullMessage);
    }
    private sealed class DeferredLogSignal:System.IO.StringWriter
    {
        public TaskCompletionSource Failed{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void WriteLine(string? value){if(value?.Contains("write deferred")==true)Failed.TrySetResult();}
    }

    [TestMethod]
    public async Task PlatformLogReadsLogTableWithAnonymousRowsAndAdministratorOnlyPagination()
    {
        var (id,name,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(name);
        var (_,memberName,_,_)=await CreateUser();var member=await Login(memberName);
        var first=0;var second=0;
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            SystemLog Row(string? person)=>new(){LogLevelId=40,ShortMessage="测试简要信息",FullMessage="测试完整异常\n第二行",
                PersonId=person,IpAddress="127.0.0.1",PageUrl="/test",ReferrerUrl="/from",
                CreatedOnUtc=new DateTime(2041,1,1,0,0,0,DateTimeKind.Utc)};
            var one=Row(id);db.SystemLogs.Add(one);await db.SaveChangesAsync();first=one.Id;
            var two=Row(null);db.SystemLogs.Add(two);await db.SaveChangesAsync();second=two.Id;
        }
        async Task<HttpResponseMessage> Read(string query,string? token)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,"/api/identity/admin/logs"+query);
            if(token is not null)request.Headers.Authorization=new("Bearer",token);
            return await _client.SendAsync(request);
        }
        using(var response=await Read("",null))Assert.AreEqual(HttpStatusCode.Unauthorized,response.StatusCode);
        using(var response=await Read("",member.AccessToken))Assert.AreEqual(HttpStatusCode.Forbidden,response.StatusCode);
        using(var response=await Read("?page=0",admin.AccessToken))Assert.AreEqual(HttpStatusCode.BadRequest,response.StatusCode);
        using(var response=await Read("?pageSize=101",admin.AccessToken))Assert.AreEqual(HttpStatusCode.BadRequest,response.StatusCode);
        using(var response=await Read("?page=1&pageSize=1",admin.AccessToken))
        {
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);Assert.IsTrue(response.Headers.CacheControl!.NoStore);
            var page=(await response.Content.ReadFromJsonAsync<PlatformLogPage>())!;
            Assert.IsGreaterThanOrEqualTo(2,page.TotalCount);Assert.HasCount(1,page.Items);
            var log=page.Items.Single();Assert.AreEqual(second,log.Id);Assert.IsNull(log.PersonId);Assert.IsNull(log.UserName);
            Assert.AreEqual(40,log.LogLevelId);Assert.AreEqual("测试简要信息",log.ShortMessage);
            Assert.AreEqual("测试完整异常\n第二行",log.FullMessage);Assert.AreEqual("127.0.0.1",log.IpAddress);
            Assert.AreEqual("/test",log.PageUrl);Assert.AreEqual("/from",log.ReferrerUrl);
        }
        using(var response=await Read("?page=2&pageSize=1",admin.AccessToken))
        {
            var page=(await response.Content.ReadFromJsonAsync<PlatformLogPage>())!;
            Assert.AreEqual(first,page.Items.Single().Id);Assert.AreEqual(name,page.Items.Single().UserName);
        }
    }

    [TestMethod]
    public async Task PlatformActivityRequiresAdministratorAndPagesAllLogFieldsNewestFirst()
    {
        var (adminId,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (memberId,memberName,_,_)=await CreateUser();var member=await Login(memberName);
        var first=0;var second=0;var operation=Guid.NewGuid();
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var type=new ActivityLogType{SystemKeyword="test.history."+operation,Name="历史平台活动",Enabled=false};
            db.ActivityLogTypes.Add(type);await db.SaveChangesAsync();
            ActivityLog Row(Guid op)=>new(){ActivityLogTypeId=type.Id,PersonId=adminId,ActorName=adminName,
                UserId=memberId,UserName=memberName,Comment="保留的历史说明",Reason="核验理由",OldActive=true,NewActive=false,
                OperationId=op,CreatedOnUtc=new DateTime(2040,1,1,0,0,0,DateTimeKind.Utc)};
            var one=Row(Guid.NewGuid());db.ActivityLogs.Add(one);await db.SaveChangesAsync();first=one.Id;
            var two=Row(operation);db.ActivityLogs.Add(two);await db.SaveChangesAsync();second=two.Id;
        }
        async Task<HttpResponseMessage> Read(string query,string? token)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,"/api/identity/admin/activity-logs"+query);
            if(token is not null)request.Headers.Authorization=new("Bearer",token);
            return await _client.SendAsync(request);
        }
        using(var anonymous=await Read("",null))Assert.AreEqual(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        using(var denied=await Read("",member.AccessToken))Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        using(var invalid=await Read("?page=0",admin.AccessToken))Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
        using(var invalid=await Read("?pageSize=101",admin.AccessToken))Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
        using(var response=await Read("?page=1&pageSize=1",admin.AccessToken))
        {
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);Assert.IsTrue(response.Headers.CacheControl!.NoStore);
            var page=(await response.Content.ReadFromJsonAsync<PlatformActivityPage>())!;
            Assert.IsGreaterThanOrEqualTo(2,page.TotalCount);Assert.HasCount(1,page.Items);
            var log=page.Items.Single();Assert.AreEqual(second,log.Id);Assert.AreEqual(adminId,log.PersonId);
            Assert.AreEqual(adminName,log.ActorName);Assert.AreEqual(memberId,log.UserId);Assert.AreEqual(memberName,log.UserName);
            Assert.AreEqual("历史平台活动",log.ActivityName);Assert.AreEqual("保留的历史说明",log.Comment);
            Assert.AreEqual("核验理由",log.Reason);Assert.AreEqual(operation,log.OperationId);Assert.IsFalse(log.NewActive);
        }
        using(var response=await Read("?page=2&pageSize=1",admin.AccessToken))
        {
            var page=(await response.Content.ReadFromJsonAsync<PlatformActivityPage>())!;
            Assert.AreEqual(first,page.Items.Single().Id);Assert.AreEqual(2,page.Page);
        }
    }

    [TestMethod]
    public async Task CustomerStatusAuditFailureRollsBackStateStampAndSessionRevocation()
    {
        var (_,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,_,_)=await CreateUser();var member=await Login(name);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stamp=await db.Users.AsNoTracking().Where(user=>user.Id==id).Select(user=>user.SecurityStamp).SingleAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION test_activity_log_failure() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'simulated ActivityLog failure'; END $$;
            CREATE TRIGGER test_activity_log_failure BEFORE INSERT ON "ActivityLog" FOR EACH ROW EXECUTE FUNCTION test_activity_log_failure();
            """);
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Put,$"/api/identity/admin/accounts/by-subject/{id}/status")
                {Content=JsonContent.Create(new AccountStatusRequest(false,"回滚核验",true,Guid.NewGuid()))};
            request.Headers.Authorization=new("Bearer",admin.AccessToken);
            await Assert.ThrowsExactlyAsync<DbUpdateException>(()=>_client.SendAsync(request));
            var current=await db.Users.AsNoTracking().SingleAsync(user=>user.Id==id);
            Assert.IsNull(current.LockoutEnd);Assert.AreEqual(stamp,current.SecurityStamp);
            Assert.AreEqual(0,await db.ActivityLogs.CountAsync(log=>log.UserId==id));
            Assert.IsTrue(await db.AccountSessions.Where(session=>session.UserId==id).AllAsync(session=>session.RevokedOnUtc==null));
            Assert.AreEqual(id,(await Context(member.AccessToken)).Subject);
        }
        finally{await db.Database.ExecuteSqlRawAsync("DROP TRIGGER test_activity_log_failure ON \"ActivityLog\"; DROP FUNCTION test_activity_log_failure();");}
    }

    [TestMethod]
    public async Task CustomerStatusCannotDisableSelfOrBuiltinAdministrator()
    {
        var (id,name,_,_)=await CreateUser("PlatformAdministrators");var actor=await Login(name);
        using(var request=new HttpRequestMessage(HttpMethod.Put,$"/api/identity/admin/accounts/by-subject/{id}/status")
            {Content=JsonContent.Create(new AccountStatusRequest(false,"测试保护",true,Guid.NewGuid()))})
        {
            request.Headers.Authorization=new("Bearer",actor.AccessToken);
            Assert.AreEqual(HttpStatusCode.BadRequest,(await _client.SendAsync(request)).StatusCode);
        }
        await using var scope=_app.Services.CreateAsyncScope();var users=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var builtin=User("admin");Assert.IsTrue((await users.CreateAsync(builtin,Password)).Succeeded);
        Assert.IsTrue((await users.AddToRoleAsync(builtin,"Registered")).Succeeded);
        using var protectedRequest=new HttpRequestMessage(HttpMethod.Put,$"/api/identity/admin/accounts/by-subject/{builtin.Id}/status")
            {Content=JsonContent.Create(new AccountStatusRequest(false,"测试保护",true,Guid.NewGuid()))};
        protectedRequest.Headers.Authorization=new("Bearer",actor.AccessToken);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await _client.SendAsync(protectedRequest)).StatusCode);
        var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0,await db.ActivityLogs.CountAsync(log=>log.UserId==id||log.UserId==builtin.Id));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnonymousGuestRequestsCannotResumeAnExistingOrRevokedIdentity(bool legacyGrant)
    {
        var requestId=Guid.NewGuid().ToString("D");
        async Task<string> CreateGuest(string id,string device)
        {
            using var response=legacyGrant
                ?await _client.PostAsync("/connect/token",new FormUrlEncodedContent(new System.Collections.Generic.Dictionary<string,string>
                { ["grant_type"]="guest",["client_id"]="maui",["client_secret"]="secret",["scope"]="orders basket",
                    ["session_request_id"]=id,["machine_id"]=device }))
                :await _client.PostAsJsonAsync("/api/identity/account/session",new SessionSyncRequest(device,id));
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
            using var body=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return body.RootElement.GetProperty("access_token").GetString()!;
        }
        var originalToken=await CreateGuest(requestId,"original-device");
        var original=await Context(originalToken);
        string publicGuestId;
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var user=await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(original.Subject);
            publicGuestId=user!.UserName!["guest-".Length..];
        }
        foreach(var id in new[]{requestId,publicGuestId})
        {
            var other=await Context(await CreateGuest(id,"other-device"));
            Assert.AreNotEqual(original.Subject,other.Subject,"请求编号和公开游客名称不能用来恢复已有身份。");
            Assert.AreNotEqual(original.PersonGuid,other.PersonGuid);
        }
        await using(var scope=_app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PersistentAccountSessions>().RevokeAsync(original.Subject,null,"test-revoke",CancellationToken.None);
        using(var check=new HttpRequestMessage(HttpMethod.Get,"/api/identity/auth/context"))
        {
            check.Headers.Authorization=new("Bearer",originalToken);
            Assert.AreEqual(HttpStatusCode.Unauthorized,(await _client.SendAsync(check)).StatusCode);
        }
        foreach(var id in new[]{requestId,publicGuestId})
            Assert.AreNotEqual(original.Subject,(await Context(await CreateGuest(id,"original-device"))).Subject);
    }

    [TestMethod]
    public async Task VerifiedGuestBearerStillResumesTheSameIdentity()
    {
        using var first=await _client.PostAsJsonAsync("/api/identity/account/session",new SessionSyncRequest("machine",Guid.NewGuid().ToString("D")));
        first.EnsureSuccessStatusCode();
        using var body=JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var token=body.RootElement.GetProperty("access_token").GetString()!;
        var original=await Context(token);
        using var resume=new HttpRequestMessage(HttpMethod.Post,"/api/identity/account/session")
            {Content=JsonContent.Create(new SessionSyncRequest("renamed-device",Guid.NewGuid().ToString("D")))};
        resume.Headers.Authorization=new("Bearer",token);
        using var response=await _client.SendAsync(resume);
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        using var renewed=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var current=await Context(renewed.RootElement.GetProperty("access_token").GetString()!);
        Assert.AreEqual(original.Subject,current.Subject);Assert.AreEqual(original.PersonGuid,current.PersonGuid);
    }

    [TestMethod]
    public async Task ManualResetCannotProceedWhenActivityLoggingIsDisabled()
    {
        var (_,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,_,hash)=await CreateUser();var before=await Login(name);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var types=db.ActivityLogTypes.Where(x=>x.SystemKeyword==ActivityLogType.CustomerPasswordResetKeyword);
        await types.ExecuteUpdateAsync(x=>x.SetProperty(t=>t.Enabled,false));
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,$"/api/identity/admin/users/{id}/reset-password")
                {Content=JsonContent.Create(new IssueCustomerPasswordReset(Password,"已核实身份"))};
            request.Headers.Authorization=new("Bearer",admin.AccessToken);
            using var response=await _client.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable,response.StatusCode);
            var user=await db.Users.AsNoTracking().SingleAsync(x=>x.Id==id);
            Assert.IsFalse(user.PasswordResetRequired);Assert.AreEqual(hash,user.PasswordHash);
            Assert.AreEqual(0,await db.ActivityLogs.CountAsync(x=>x.UserId==id));
            Assert.AreEqual(0,await db.CustomerPasswordResets.CountAsync(x=>x.UserId==id));
            Assert.AreEqual(0,await db.AccountSecurityEvents.CountAsync(x=>x.UserId==id&&x.Kind=="password_reset_issued"));
            Assert.AreEqual(id,(await Context(before.AccessToken)).Subject);
        }
        finally{await types.ExecuteUpdateAsync(x=>x.SetProperty(t=>t.Enabled,true));}
    }

    [TestMethod]
    public async Task CustomerPasswordResetRevokesSessionsRequiresNewPasswordAndPreservesIdentity()
    {
        var (adminId,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,person,hash)=await CreateUser();var before=await Login(name);
        var reset=await IssueReset(admin.AccessToken,id);
        Assert.AreEqual(id,reset.UserId);Assert.IsTrue(reset.ResetCode.Length>=32);
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.AreEqual(hash,(await db.Users.SingleAsync(u=>u.Id==id)).PasswordHash);
            Assert.AreNotEqual(reset.ResetCode,(await db.CustomerPasswordResets.SingleAsync(x=>x.UserId==id)).CodeHash);
            var details=await db.AccountSecurityEvents.Where(e=>e.UserId==id).Select(e=>e.Details).ToArrayAsync();
            Assert.IsFalse(details.Any(d=>d?.Contains(reset.ResetCode)==true||d?.Contains(Password)==true));
            var log=await db.ActivityLogs.SingleAsync(x=>x.UserId==id);
            Assert.AreEqual(adminId,log.PersonId);Assert.AreEqual(adminName,log.ActorName);
            Assert.AreEqual(name,log.UserName);Assert.AreEqual(person,log.PersonGuid);
            Assert.AreEqual("客户核实身份后申请复位",log.Reason);Assert.Contains(log.Reason,log.Comment);
            Assert.AreEqual(ActivityLogType.CustomerPasswordResetKeyword,(await db.ActivityLogTypes.FindAsync(log.ActivityLogTypeId))!.SystemKeyword);
            Assert.IsTrue(log.CreatedOnUtc>=DateTime.UtcNow.AddMinutes(-1));Assert.AreNotEqual(Guid.Empty,log.OperationId);
            Assert.IsFalse(log.Comment.Contains(reset.ResetCode)||log.Comment.Contains(Password));
        }
        using(var context=new HttpRequestMessage(HttpMethod.Get,"/api/identity/auth/context"))
        {
            context.Headers.Authorization=new("Bearer",before.AccessToken);
            Assert.AreEqual(HttpStatusCode.Unauthorized,(await _client.SendAsync(context)).StatusCode);
        }
        using(var refresh=await _client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(before.RefreshToken,"machine")))
            Assert.AreEqual(HttpStatusCode.BadRequest,refresh.StatusCode);
        using(var oldLogin=await _client.PostAsJsonAsync("/api/identity/auth/login",new AccountLoginRequest(name,Password,"machine")))
            Assert.AreEqual(HttpStatusCode.Unauthorized,oldLogin.StatusCode);
        using(var weak=await CompleteReset(name,reset.ResetCode,"short"))Assert.AreEqual(HttpStatusCode.BadRequest,weak.StatusCode);
        using(var same=await CompleteReset(name,reset.ResetCode,Password))Assert.AreEqual(HttpStatusCode.BadRequest,same.StatusCode);
        const string replacement="CustomerNew123$";
        using(var completed=await CompleteReset(name,reset.ResetCode,replacement))
        {
            Assert.AreEqual(HttpStatusCode.OK,completed.StatusCode,await completed.Content.ReadAsStringAsync());
            Assert.IsFalse((await completed.Content.ReadAsStringAsync()).Contains("access_token"));
        }
        using(var replay=await CompleteReset(name,reset.ResetCode,"AnotherNew123$"))Assert.AreEqual(HttpStatusCode.BadRequest,replay.StatusCode);
        using var login=await _client.PostAsJsonAsync("/api/identity/auth/login",new AccountLoginRequest(name,replacement,"machine"));
        Assert.AreEqual(HttpStatusCode.OK,login.StatusCode);
        var current=await Context((await login.Content.ReadFromJsonAsync<AccountTokenResponse>())!.AccessToken);
        Assert.AreEqual(id,current.Subject);Assert.AreEqual(person,current.PersonGuid);
    }

    [TestMethod]
    public async Task PasswordResetRequiresAdministratorReauthenticationAndProtectsPrivilegedAccounts()
    {
        var (adminId,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,_,hash)=await CreateUser();var member=await Login(name);
        async Task<HttpStatusCode> Issue(string subject,string token,string password,string reason)
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,$"/api/identity/admin/users/{subject}/reset-password")
                {Content=JsonContent.Create(new IssueCustomerPasswordReset(password,reason))};
            if(token!="")request.Headers.Authorization=new("Bearer",token);
            using var response=await _client.SendAsync(request);return response.StatusCode;
        }
        Assert.AreEqual(HttpStatusCode.Unauthorized,await Issue(id,"",Password,"理由"));
        Assert.AreEqual(HttpStatusCode.Forbidden,await Issue(id,member.AccessToken,Password,"理由"));
        Assert.AreEqual(HttpStatusCode.BadRequest,await Issue(id,admin.AccessToken,"Wrong123$","理由"));
        Assert.AreEqual(HttpStatusCode.BadRequest,await Issue(id,admin.AccessToken,Password,"  "));
        Assert.AreEqual(HttpStatusCode.BadRequest,await Issue(id,admin.AccessToken,Password,new string('理',2001)));
        Assert.AreEqual(HttpStatusCode.BadRequest,await Issue(adminId,admin.AccessToken,Password,"本人不能由客户入口复位"));
        var (otherAdmin,_,_,_)=await CreateUser("PlatformAdministrators");
        Assert.AreEqual(HttpStatusCode.BadRequest,await Issue(otherAdmin,admin.AccessToken,Password,"不能复位管理员"));
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.IsFalse((await db.Users.SingleAsync(u=>u.Id==id)).PasswordResetRequired);
        Assert.AreEqual(hash,(await db.Users.SingleAsync(u=>u.Id==id)).PasswordHash);
        Assert.AreEqual(0,await db.CustomerPasswordResets.CountAsync(x=>x.UserId==id));
        Assert.AreEqual(0,await db.ActivityLogs.CountAsync(x=>x.UserId==id));
        Assert.AreEqual(id,(await Context(member.AccessToken)).Subject);
    }

    [TestMethod]
    public async Task ResetCodesExpireLimitAttemptsAndInvalidateEarlierCodesWhenReissued()
    {
        var (_,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,_,_)=await CreateUser();var first=await IssueReset(admin.AccessToken,id);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.CustomerPasswordResets.Where(x=>x.UserId==id).ExecuteUpdateAsync(u=>u
            .SetProperty(x=>x.ExpiresOnUtc,DateTime.UtcNow.AddSeconds(-1)).SetProperty(x=>x.CreatedOnUtc,DateTime.UtcNow.AddMinutes(-2)));
        using(var expired=await CompleteReset(name,first.ResetCode,"NewCustomer123$"))Assert.AreEqual(HttpStatusCode.BadRequest,expired.StatusCode);
        var second=await IssueReset(admin.AccessToken,id);Assert.AreNotEqual(first.ResetCode,second.ResetCode);
        using(var old=await CompleteReset(name,first.ResetCode,"NewCustomer123$"))Assert.AreEqual(HttpStatusCode.BadRequest,old.StatusCode);
        for(var i=0;i<4;i++)using(var wrong=await CompleteReset(name,"wrong-code","NewCustomer123$"))Assert.AreEqual(HttpStatusCode.BadRequest,wrong.StatusCode);
        using(var locked=await CompleteReset(name,second.ResetCode,"NewCustomer123$"))Assert.AreEqual(HttpStatusCode.BadRequest,locked.StatusCode);
        await db.CustomerPasswordResets.Where(x=>x.UserId==id).ExecuteUpdateAsync(u=>u.SetProperty(x=>x.CreatedOnUtc,DateTime.UtcNow.AddMinutes(-2)));
        var third=await IssueReset(admin.AccessToken,id);
        using var final=await CompleteReset(name,third.ResetCode,"NewCustomer123$");Assert.AreEqual(HttpStatusCode.OK,final.StatusCode);
    }

    [TestMethod]
    public async Task ResetAuditFailureRollsBackAccountAndSessionChanges()
    {
        var (_,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,_,hash)=await CreateUser();var member=await Login(name);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION test_password_reset_audit_failure() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW."Kind"='password_reset_issued' THEN RAISE EXCEPTION 'test audit failure'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER test_password_reset_audit_failure BEFORE INSERT ON "AccountSecurityEvents"
            FOR EACH ROW EXECUTE FUNCTION test_password_reset_audit_failure();
            """);
        try
        {
            try{await IssueReset(admin.AccessToken,id);Assert.Fail("Expected audit failure.");}catch(Exception ex)when(ex is not AssertFailedException){}
            var user=await db.Users.AsNoTracking().SingleAsync(u=>u.Id==id);
            Assert.IsFalse(user.PasswordResetRequired);Assert.AreEqual(hash,user.PasswordHash);
            Assert.AreEqual(0,await db.CustomerPasswordResets.CountAsync(x=>x.UserId==id));
            Assert.AreEqual(id,(await Context(member.AccessToken)).Subject);
        }
        finally{await db.Database.ExecuteSqlRawAsync("DROP TRIGGER test_password_reset_audit_failure ON \"AccountSecurityEvents\"; DROP FUNCTION test_password_reset_audit_failure();");}
    }

    [TestMethod]
    public async Task ResetCannotBypassDisableOrPrivilegeChangesAndOnlyOneConcurrentUseSucceeds()
    {
        var (_,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,_,_)=await CreateUser();var reset=await IssueReset(admin.AccessToken,id);
        using(var retry=new HttpRequestMessage(HttpMethod.Post,$"/api/identity/admin/users/{id}/reset-password")
            {Content=JsonContent.Create(new IssueCustomerPasswordReset(Password,"重复操作"))})
        {
            retry.Headers.Authorization=new("Bearer",admin.AccessToken);
            Assert.AreEqual(HttpStatusCode.TooManyRequests,(await _client.SendAsync(retry)).StatusCode);
        }
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Users.Where(x=>x.Id==id).ExecuteUpdateAsync(u=>u.SetProperty(x=>x.LockoutEnd,DateTimeOffset.MaxValue));
        using(var disabled=await CompleteReset(name,reset.ResetCode,"CustomerNew123$"))Assert.AreEqual(HttpStatusCode.BadRequest,disabled.StatusCode);
        await db.Users.Where(x=>x.Id==id).ExecuteUpdateAsync(u=>u.SetProperty(x=>x.LockoutEnd,(DateTimeOffset?)null));
        var users=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();var user=(await users.FindByIdAsync(id))!;
        Assert.IsTrue((await users.AddToRoleAsync(user,"PlatformAdministrators")).Succeeded);
        using(var promoted=await CompleteReset(name,reset.ResetCode,"CustomerNew123$"))Assert.AreEqual(HttpStatusCode.BadRequest,promoted.StatusCode);
        Assert.IsTrue((await users.RemoveFromRoleAsync(user,"PlatformAdministrators")).Succeeded);
        var completions=await Task.WhenAll(CompleteReset(name,reset.ResetCode,"CustomerNew123$"),CompleteReset(name,reset.ResetCode,"AnotherNew123$"));
        try
        {
            Assert.AreEqual(1,completions.Count(r=>r.StatusCode==HttpStatusCode.OK));
            Assert.AreEqual(1,completions.Count(r=>r.StatusCode==HttpStatusCode.BadRequest));
        }
        finally{foreach(var response in completions)response.Dispose();}
    }

    private static async Task<CustomerPasswordResetResult> IssueReset(string token,string id)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,$"/api/identity/admin/users/{id}/reset-password")
            {Content=JsonContent.Create(new IssueCustomerPasswordReset(Password,"客户核实身份后申请复位"))};
        request.Headers.Authorization=new("Bearer",token);
        using var response=await _client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
        return(await response.Content.ReadFromJsonAsync<CustomerPasswordResetResult>())!;
    }
    private static Task<HttpResponseMessage> CompleteReset(string name,string code,string password)
        =>_client.PostAsJsonAsync("/api/identity/auth/password-reset",new CompleteCustomerPasswordReset(name,code,password,password));

    private static ApplicationUser User(string name)=>new(){UserName=name,Email=name+"@tests.invalid",Name=name,LastName="",CardHolderName=name,CardNumber="NOT_CONFIGURED",SecurityNumber="000",Expiration="12/99"};
    private static async Task<(string Id,string Name,Guid Person,string Hash)> CreateUser(string? role=null)
    {
        await using var scope=_app.Services.CreateAsyncScope();var users=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user=User("auth-test-"+Guid.NewGuid().ToString("N"));Assert.IsTrue((await users.CreateAsync(user,Password)).Succeeded);
        Assert.IsTrue((await users.AddToRoleAsync(user,"Registered")).Succeeded);if(role is not null)Assert.IsTrue((await users.AddToRoleAsync(user,role)).Succeeded);
        var person=await scope.ServiceProvider.GetRequiredService<AccountIdentityDirectory>().EnsureAsync(user);
        return(user.Id,user.UserName!,person,user.PasswordHash!);
    }
    private static async Task<AccountTokenResponse> Login(string name)
    {
        using var response=await _client.PostAsJsonAsync("/api/identity/auth/login",new AccountLoginRequest(name,Password,"machine"));
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
        return(await response.Content.ReadFromJsonAsync<AccountTokenResponse>())!;
    }
    private static async Task<AccountTokenResponse> Refresh(HttpClient client,string secret)
    {
        using var response=await client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(secret,"machine"));
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
        return(await response.Content.ReadFromJsonAsync<AccountTokenResponse>())!;
    }
    private static async Task<LiveContext> Context(string token)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,"/api/identity/auth/context");request.Headers.Authorization=new("Bearer",token);
        using var response=await _client.SendAsync(request);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
        return(await response.Content.ReadFromJsonAsync<LiveContext>())!;
    }
    private sealed record LiveContext(string Subject,Guid PersonGuid,string[] Roles,string[] Scopes);
    private static async Task<WebApplication> CreateApp(int recoveryLimit=1000,bool contactRecoveryEnabled=true,bool browserLogoutHarness=false)
    {
        var builder=WebApplication.CreateBuilder();builder.WebHost.UseTestServer();builder.Logging.ClearProviders();
        builder.Configuration["Identity:Url"]="https://identity.unified.test";
        if(browserLogoutHarness) builder.Configuration["WebAppClient"]="https://web.logout.test";
        builder.Configuration["RecoveryDelivery:Enabled"]=contactRecoveryEnabled.ToString();
        builder.Services.AddDbContext<ApplicationDbContext>(o=>o.UseNpgsql(_connection,n=>n.EnableRetryOnFailure()));
        builder.Services.AddIdentity<ApplicationUser,IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>().AddDefaultTokenProviders();
        builder.Services.AddIdentityServer(o=>{o.IssuerUri="https://identity.unified.test";o.KeyManagement.Enabled=false;
            o.Authentication.CookieAuthenticationScheme=IdentityConstants.ApplicationScheme;
            o.Events.RaiseSuccessEvents=true;o.Events.RaiseFailureEvents=true;o.Events.RaiseErrorEvents=true;})
            .AddInMemoryClients(Config.GetClients(builder.Configuration)).AddInMemoryApiResources(Config.GetApis()).AddInMemoryApiScopes(Config.GetApiScopes())
            .AddInMemoryIdentityResources(Config.GetResources()).AddAspNetIdentity<ApplicationUser>()
            .AddSigningCredential(new SigningCredentials(new RsaSecurityKey(Key){KeyId="unified-test-key"},SecurityAlgorithms.RsaSha256))
            .AddOperationalStore<OperationalDbContext>(o=>o.ConfigureDbContext=options=>options.UseNpgsql(_connection,
                pg=>pg.MigrationsHistoryTable("__OperationalMigrationsHistory"))).AddServerSideSessions();
        builder.Services.AddTransient<Duende.IdentityServer.Stores.IResourceStore,DatabaseResourceStore>();
        builder.Services.AddTransient<Duende.IdentityServer.Services.IEventSink,DatabaseIdentityEventSink>();
        builder.Services.AddTransient<Duende.IdentityServer.Validation.ICustomTokenValidator,DatabaseTokenValidator>();
        builder.Services.AddScoped<PersistentAccountSessions>();
        builder.Services.AddTransient<Duende.IdentityServer.Services.IProfileService,ProfileService>();
        builder.Services.AddScoped<AccountIdentityDirectory>();builder.Services.AddScoped<AccountSessionService>();builder.Services.AddScoped<AccountSessionAuthority>();
        builder.Services.AddScoped<DatabaseAccountPermissions>();builder.Services.AddScoped<IAccountPermissionStore>(services=>services.GetRequiredService<DatabaseAccountPermissions>());
        builder.Services.AddScoped<AccessTokenValidator>();builder.Services.AddScoped<SessionTokenIssuer>();builder.Services.AddScoped<GuestAccountService>();
        builder.Services.AddScoped<CustomerPasswordResetService>();
        builder.Services.AddContactRecovery(recoveryLimit);
        builder.Services.AddPosCustomerTrafficProtection();
        builder.Services.AddSingleton<ContactDiscoveryRuntime>();builder.Services.AddSingleton<ContactDiscoverySessions>();
        builder.Services.AddSingleton<IContactCodeDelivery>(ContactDelivery);
        builder.Services.AddTransient<Duende.IdentityServer.Validation.IExtensionGrantValidator,GuestGrantValidator>();
        builder.Services.AddAuthentication(o=>{o.DefaultAuthenticateScheme="TestBearer";o.DefaultChallengeScheme="TestBearer";}).AddScheme<AuthenticationSchemeOptions,TestBearer>("TestBearer",_=>{}).AddScheme<AuthenticationSchemeOptions,TestBearer>("Bearer",_=>{});
        builder.Services.AddAuthorization(o=>o.AddPolicy("PlatformAdmin",SystemAdministrator.ConfigurePolicy));
        builder.Services.AddControllers().AddApplicationPart(typeof(AccountAuthenticationController).Assembly);
        if(browserLogoutHarness) builder.Services.AddControllersWithViews();
        var app=builder.Build();app.UseRouting();app.UseAuthentication();app.UseRateLimiter();app.UseIdentityServer();app.UseAuthorization();app.MapControllers();
        app.MapGet("/platform-check",()=>"allowed").RequireAuthorization("PlatformAdmin");
        if(browserLogoutHarness) MapBrowserLogoutHarness(app);
        await app.StartAsync();return app;
    }
    private sealed class TestBearer(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logs,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logs,encoder)
    {
        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header=Request.Headers.Authorization.ToString();if(!header.StartsWith("Bearer "))return AuthenticateResult.NoResult();
            var principal=await Context.RequestServices.GetRequiredService<AccessTokenValidator>().ValidateAsync(header[7..],Context.RequestAborted);
            return principal is null?AuthenticateResult.Fail("invalid session"):AuthenticateResult.Success(new AuthenticationTicket(principal,Scheme.Name));
        }
    }
}
