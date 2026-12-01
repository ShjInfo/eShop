using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using eShop.Weather;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task WeatherConfigurationEncryptsKeyRetainsItAcrossRestartAndRejectsStaleSave()
    {
        await using var db=new NpgsqlConnection(ConnectionString);await db.ExecuteAsync("DELETE FROM dbo.weatherconfigurationaudit;DELETE FROM dbo.weatherconfiguration;");
        var keyDirectory=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"eshop-weather-test-"+Guid.NewGuid().ToString("N")));
        var protection=DataProtectionProvider.Create(keyDirectory);var store=new WeatherConfigurationStore(Configuration,protection);var actor=Guid.NewGuid();var pem=WeatherPem();
        var input=new WeatherConfigurationInput(0,true,"test.qweatherapi.com","developer","project","credential",pem);
        var saved=await store.Save(input,actor,CancellationToken.None);Assert.AreEqual(1,saved.Revision);Assert.IsTrue(saved.HasPrivateKey);Assert.IsTrue(saved.KeyReadable);
        var ciphertext=await db.ExecuteScalarAsync<string>("SELECT protectedkey FROM dbo.weatherconfiguration WHERE id=true");Assert.DoesNotContain("PRIVATE KEY",ciphertext);Assert.DoesNotContain(pem,ciphertext);
        var view=JsonSerializer.Serialize(saved);Assert.DoesNotContain("PRIVATE KEY",view);Assert.DoesNotContain("PrivateKeyPem",view);Assert.DoesNotContain("PrivateKeyPath",view);
        var audit=await db.ExecuteScalarAsync<string>("SELECT payload::text FROM dbo.weatherconfigurationaudit WHERE revision=1");Assert.DoesNotContain("PRIVATE KEY",audit);Assert.DoesNotContain(pem,audit);
        var restarted=new WeatherConfigurationStore(Configuration,DataProtectionProvider.Create(keyDirectory));Assert.AreEqual(pem.Trim(),(await restarted.Active(CancellationToken.None)).PrivateKeyPem);
        var disabled=await restarted.Save(input with{ExpectedRevision=1,Enabled=false,PrivateKeyPem=null},actor,CancellationToken.None);Assert.IsFalse(disabled.Enabled);Assert.AreEqual(saved.KeyFingerprint,disabled.KeyFingerprint);
        var stale=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>store.Save(input with{ExpectedRevision=1},actor,CancellationToken.None));Assert.AreEqual(409,stale.StatusCode);
        await Assert.ThrowsExactlyAsync<ArgumentException>(()=>store.Resolve(input with{ExpectedRevision=2,ApiHost="test.qweatherapi.com@evil.test"},true,CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ArgumentException>(()=>store.Resolve(input with{ExpectedRevision=2,PrivateKeyPem="-----BEGIN PUBLIC KEY-----\nwrong\n-----END PUBLIC KEY-----"},true,CancellationToken.None));
        var lostKeys=new WeatherConfigurationStore(Configuration,new EphemeralDataProtectionProvider());Assert.IsFalse((await lostKeys.Read(CancellationToken.None)).KeyReadable);
        var replaced=await lostKeys.Save(input with{ExpectedRevision=2},actor,CancellationToken.None);Assert.IsTrue(replaced.KeyReadable);
        using var cache=new MemoryCache(new MemoryCacheOptions());var provider=new WeatherTestHttp();var service=new QWeatherService(Configuration,provider,cache,lostKeys);
        var community=new NearestPlatformCommunity(Guid.NewGuid(),"缓存测试小区",36.85,121.74,0);Assert.IsTrue((await service.Read(community,CancellationToken.None)).Available);Assert.AreEqual(1,provider.Calls);
        await lostKeys.Save(input with{ExpectedRevision=3,CredentialId="new-credential",PrivateKeyPem=null},actor,CancellationToken.None);
        Assert.IsTrue((await service.Read(community,CancellationToken.None)).Available);Assert.AreEqual(2,provider.Calls);
        await lostKeys.Save(input with{ExpectedRevision=4,Enabled=false,PrivateKeyPem=null},actor,CancellationToken.None);
        Assert.IsFalse((await service.Read(community,CancellationToken.None)).Available);Assert.AreEqual(2,provider.Calls);
        await db.ExecuteAsync("DELETE FROM dbo.weatherconfigurationaudit;DELETE FROM dbo.weatherconfiguration;");
        var resolved=Path.GetFullPath(keyDirectory.FullName);var tempRoot=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(resolved.StartsWith(tempRoot,StringComparison.OrdinalIgnoreCase)&&keyDirectory.Name.StartsWith("eshop-weather-test-",StringComparison.Ordinal))Directory.Delete(resolved,true);
    }
    [TestMethod]
    public async Task WeatherEndpointsRequireLiveAdminAndTestDraftWithoutSavingOrReturningSecrets()
    {
        await using var db=new NpgsqlConnection(ConnectionString);await db.ExecuteAsync("DELETE FROM dbo.weatherconfigurationaudit;DELETE FROM dbo.weatherconfiguration;");
        var admin=await OwnerAsync();var owner=await OwnerAsync();await db.ExecuteAsync("INSERT INTO dbo.personroles(person_id,customerrole_id) SELECT p.id,r.id FROM dbo.person p CROSS JOIN dbo.customerrole r WHERE p.personguid=@admin AND r.systemname='PlatformAdministrators' ON CONFLICT DO NOTHING",new{admin});
        var district=new eShop.Community.CommunityDistrict{Name="天气连接测试小区",Center=new(36.85,121.74)};
        await db.ExecuteAsync("INSERT INTO community.district(id,document,version) VALUES(@id,CAST(@json AS jsonb),0)",new{id=district.Id,json=JsonSerializer.Serialize(district,new JsonSerializerOptions(JsonSerializerDefaults.Web))});
        var builder=WebApplication.CreateBuilder();builder.WebHost.UseTestServer();builder.Logging.ClearProviders();
        builder.Services.AddAuthentication("weather-test").AddScheme<AuthenticationSchemeOptions,WeatherAuthentication>("weather-test",_=>{});builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(options=>options.AddFixedWindowLimiter("weather-configuration-test",limiter=>{limiter.PermitLimit=20;limiter.Window=TimeSpan.FromMinutes(1);}));
        var store=new WeatherConfigurationStore(Configuration,new EphemeralDataProtectionProvider());var provider=new WeatherTestHttp();using var cache=new MemoryCache(new MemoryCacheOptions());
        builder.Services.AddSingleton(Repository);builder.Services.AddSingleton(store);builder.Services.AddSingleton(new QWeatherService(Configuration,provider,cache,store));
        await using var app=builder.Build();app.UseAuthentication();app.UseAuthorization();app.UseRateLimiter();app.MapWeatherConfiguration();await app.StartAsync();using var client=app.GetTestClient();
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync("/api/platform/weather")).StatusCode);
        client.DefaultRequestHeaders.Authorization=new("Bearer",owner.ToString());
        var pem=WeatherPem();var input=new WeatherConfigurationInput(0,false,"test.qweatherapi.com","developer","project","credential",pem);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync("/api/platform/weather")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PutAsJsonAsync("/api/platform/weather",input)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync("/api/platform/weather/test",new WeatherTestInput(input,district.Id))).StatusCode);
        client.DefaultRequestHeaders.Authorization=new("Bearer",admin.ToString());
        using var test=await client.PostAsJsonAsync("/api/platform/weather/test",new WeatherTestInput(input,district.Id));Assert.AreEqual(HttpStatusCode.OK,test.StatusCode,await test.Content.ReadAsStringAsync());
        Assert.IsTrue((await test.Content.ReadFromJsonAsync<WeatherConnectionResult>())!.Success);Assert.AreEqual(1,provider.Calls);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.weatherconfiguration"));Assert.DoesNotContain("PRIVATE KEY",await test.Content.ReadAsStringAsync());
        using var bad=await client.PostAsJsonAsync("/api/platform/weather/test",new WeatherTestInput(input,Guid.NewGuid()));Assert.AreEqual(HttpStatusCode.BadRequest,bad.StatusCode);Assert.AreEqual(1,provider.Calls);
        using var saved=await client.PutAsJsonAsync("/api/platform/weather",input);Assert.AreEqual(HttpStatusCode.OK,saved.StatusCode);Assert.DoesNotContain("PRIVATE KEY",await saved.Content.ReadAsStringAsync());
        Assert.AreEqual(409,(int)(await client.PutAsJsonAsync("/api/platform/weather",input)).StatusCode);
        await db.ExecuteAsync("DELETE FROM community.district WHERE id=@id;DELETE FROM dbo.weatherconfigurationaudit;DELETE FROM dbo.weatherconfiguration;",new{id=district.Id});
    }
    private static string WeatherPem(){var key=new Ed25519PrivateKeyParameters(new SecureRandom());return "-----BEGIN PRIVATE KEY-----\n"+Convert.ToBase64String(PrivateKeyInfoFactory.CreatePrivateKeyInfo(key).GetEncoded())+"\n-----END PRIVATE KEY-----";}
    private sealed class WeatherTestHttp:IHttpClientFactory
    {
        internal int Calls;
        public HttpClient CreateClient(string name)=>new(new Handler(this));
        private sealed class Handler(WeatherTestHttp parent):HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            {
                parent.Calls++;Assert.AreEqual("Bearer",request.Headers.Authorization!.Scheme);Assert.AreEqual("/weather/v1/current/36.85/121.74",request.RequestUri!.AbsolutePath);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(new{validTime=DateTimeOffset.UtcNow.ToString("O"),condition=new{text="少云",code="102"},temperature=new{value=9.2m,unit="°C"},feelsLike=new{value=8.1m,unit="°C"},humidity=.69m,wind=new{direction=new{compass="nw"},scale=3},metadata=new{attributions=new[]{"隔离测试来源"}}})});
            }
        }
    }
    private sealed class WeatherAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()=>Task.FromResult(Guid.TryParse(Request.Headers.Authorization.ToString().Replace("Bearer ",""),out var actor)?AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("global_person_id",actor.ToString()),new Claim(ClaimTypes.Role,"PlatformAdministrators")],Scheme.Name)),Scheme.Name)):AuthenticateResult.NoResult());
    }
}
