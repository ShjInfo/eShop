using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Dapper;
using eShop.CurrencyDisplay;
using eShop.PlatformAdmin.API;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass,DoNotParallelize]
public sealed class CurrencyDisplayTests
{
    [TestMethod]
    public async Task CurrencyConfigurationPersistsInheritsPlatformAndEnforcesOwnership()
    {
        var configured=Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if(string.IsNullOrWhiteSpace(configured))Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION for isolated PostgreSQL tests.");
        var database="eshop_currency_test_"+Guid.NewGuid().ToString("N");
        await using var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configured){Database="postgres",Pooling=false}.ConnectionString);
        await master.OpenAsync();await master.ExecuteAsync($"CREATE DATABASE \"{database}\"");
        try
        {
            var connection=new NpgsqlConnectionStringBuilder(configured){Database=database}.ConnectionString;
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"ConnectionStrings:platformdb",connection},{"Identity:Url","https://identity.test"}}).Build();
            await PlatformDatabase.InitializeAsync(config,CancellationToken.None);await PlatformDatabase.InitializeAsync(config,CancellationToken.None);
            await using var db=new NpgsqlConnection(connection);await db.OpenAsync();
            var owner=Guid.NewGuid();var admin=Guid.NewGuid();
            async Task<int> Person(Guid id)=>await db.ExecuteScalarAsync<int>("""
                INSERT INTO dbo.Person(PersonGuid,PasswordFormatId,IsTaxExempt,Active,Deleted,Star,IsSystemAccount,CreatedOnUtc,LastActivityDateUtc)
                VALUES(@id,0,false,true,false,0,false,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP) RETURNING Id
                """,new{id});
            var ownerId=await Person(owner);var adminId=await Person(admin);
            await db.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT @adminId,Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators'",new{adminId});
            async Task<int> Shop(int shopOwner)=>await db.ExecuteScalarAsync<int>("""
                INSERT INTO dbo.Shop(Name,State,OwnerId,ShopCategoryId,StorageId,Url,SslEnabled,AddressId,ShopInstanceKey)
                VALUES('币种店铺',0,@ownerId,1,1,@url,false,1,@key) RETURNING Id
                """,new{ownerId=shopOwner,url=Guid.NewGuid().ToString("N"),key=Guid.NewGuid()});
            var shop=await Shop(ownerId);var otherShop=await Shop(await Person(Guid.NewGuid()));var repository=new PlatformAdminRepository(config);var ct=CancellationToken.None;
            var initial=await repository.GetCurrencyDisplayAsync(ct);Assert.AreEqual("CNY",initial.PlatformCurrency);Assert.HasCount(11,initial.Currencies);
            foreach(var preset in CommonDisplayCurrencies.Presets)
            {var row=initial.Currencies.Single(x=>x.Code==preset.Code);Assert.AreEqual(0m,row.Rate);Assert.IsFalse(row.Enabled);Assert.AreEqual(preset.Name,row.Name);}
            Assert.IsTrue(initial.Currencies.Single(x=>x.Code=="CNY").Enabled);
            Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SetShopCurrencyDisplayAsync(shop,"HKD",ct))).StatusCode);
            await Assert.ThrowsExactlyAsync<PostgresException>(()=>db.ExecuteAsync("UPDATE dbo.DisplayCurrencyDefinition SET Enabled=true WHERE Code='HKD'"));
            // Fixed test rates; these are not market exchange rates.
            List<DisplayCurrency> currencies=[new("CNY","人民币","¥",1,2,true),new("USD","美元","$",0.2m,2,true),new("EUR","欧元","€",0.25m,2,true)];
            var saved=await repository.SaveCurrencyDisplayAsync(new(initial.Revision,"USD",currencies),ct);
            // An upgrade fills missing presets without overwriting an administrator's configured rate.
            await db.ExecuteAsync("UPDATE dbo.CurrencyDisplaySettings SET CommonCurrenciesSeeded=false WHERE Id=1");
            await PlatformDatabase.InitializeAsync(config,ct);var upgraded=await repository.GetCurrencyDisplayAsync(ct);
            Assert.AreEqual(0.2m,upgraded.Currencies.Single(x=>x.Code=="USD").Rate);Assert.IsTrue(upgraded.Currencies.Single(x=>x.Code=="USD").Enabled);Assert.AreEqual("USD",upgraded.PlatformCurrency);
            saved=await repository.SaveCurrencyDisplayAsync(new(upgraded.Revision,"USD",currencies),ct);
            await PlatformDatabase.InitializeAsync(config,ct);var restarted=await repository.GetCurrencyDisplayAsync(ct);
            Assert.AreEqual(saved.Revision,restarted.Revision);Assert.HasCount(3,restarted.Currencies);
            var inherited=await repository.GetShopCurrencyDisplayAsync(shop,ct);Assert.AreEqual("USD",inherited.CurrencyCode);Assert.IsTrue(inherited.UsesPlatformDefault);
            Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM dbo.ShopDisplayCurrency"));
            saved=await repository.SaveCurrencyDisplayAsync(new(saved.Revision,"EUR",currencies),ct);
            Assert.AreEqual("EUR",(await repository.GetShopCurrencyDisplayAsync(shop,ct)).CurrencyCode);
            var own=await repository.SetShopCurrencyDisplayAsync(shop,"USD",ct);Assert.IsFalse(own.UsesPlatformDefault);
            saved=await repository.SaveCurrencyDisplayAsync(new(saved.Revision,"CNY",currencies),ct);
            Assert.AreEqual("USD",(await repository.GetShopCurrencyDisplayAsync(shop,ct)).CurrencyCode);
            Assert.AreEqual("CNY",(await repository.GetShopCurrencyDisplayAsync(otherShop,ct)).CurrencyCode);
            var blocked=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SaveCurrencyDisplayAsync(new(saved.Revision,"CNY",currencies.Select(x=>x.Code=="USD"?x with{Enabled=false}:x).ToList()),ct));Assert.AreEqual(409,blocked.StatusCode);
            Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SaveCurrencyDisplayAsync(new(0,"CNY",currencies),ct))).StatusCode);
            Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SaveCurrencyDisplayAsync(new(saved.Revision,"CNY",currencies.Select(x=>x.Code=="USD"?x with{Rate=0}:x).ToList()),ct))).StatusCode);
            await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SaveCurrencyDisplayAsync(new(saved.Revision,"CNY",currencies.Select(x=>x.Code=="CNY"?x with{Rate=2}:x).ToList()),ct));
            await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SaveCurrencyDisplayAsync(new(saved.Revision,"XXX",currencies),ct));
            Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SetShopCurrencyDisplayAsync(shop,"XXX",ct))).StatusCode);
            currencies=currencies.Select(x=>x.Code=="USD"?x with{Rate=0.3m}:x).ToList();
            saved=await repository.SaveCurrencyDisplayAsync(new(saved.Revision,"EUR",currencies),ct);
            Assert.AreEqual(3m,CurrencyDisplayMath.Convert(10,"CNY","USD",(await repository.GetShopCurrencyDisplayAsync(shop,ct)).Configuration));
            var reset=await repository.ResetShopCurrencyDisplayAsync(shop,ct);Assert.AreEqual("EUR",reset.CurrencyCode);Assert.IsTrue(reset.UsesPlatformDefault);
            var reload=new PlatformAdminRepository(config);var reloaded=await reload.GetCurrencyDisplayAsync(ct);
            Assert.AreEqual(saved.Revision,reloaded.Revision);Assert.AreEqual(saved.PlatformCurrency,reloaded.PlatformCurrency);CollectionAssert.AreEqual(saved.Currencies,reloaded.Currencies);

            var builder=WebApplication.CreateBuilder();builder.WebHost.UseTestServer();builder.Configuration.AddConfiguration(config);
            builder.Services.AddSingleton(repository);builder.Services.AddOwnedResourceAuthorization();
            builder.Services.AddSingleton(EcbCurrencyRateProviderTests.CreateForTests());
            builder.Services.AddHttpClient("PlatformMessageAccess").ConfigurePrimaryHttpMessageHandler(()=>new AccessHandler());
            builder.Services.AddSingleton(new Actors(owner,admin));
            builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions,Authentication>("Test",_=>{});
            builder.Services.AddAuthorizationBuilder().AddPolicy("PlatformAdmin",p=>p.RequireAuthenticatedUser().RequireRole("PlatformAdministrators").RequireClaim("scope","platform-admin"))
                .AddPolicy("ShopApplicant",p=>p.RequireAuthenticatedUser().RequireRole("Registered").RequireClaim("scope","shops"));
            await using var app=builder.Build();app.UseAuthentication();app.UseAuthorization();app.MapCurrencyDisplay();await app.StartAsync();using var client=app.GetTestClient();
            Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync("/api/currency-display")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync($"/api/shops/{shop}/currency-display")).StatusCode);
            client.DefaultRequestHeaders.Authorization=new("Bearer","test");client.DefaultRequestHeaders.Add("X-Actor","other");
            Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PutAsJsonAsync($"/api/shops/{shop}/currency-display",new SelectShopCurrency("USD"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PutAsJsonAsync("/api/platform/currency-display",new SaveCurrencyDisplay(saved.Revision,"CNY",currencies))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync("/api/platform/currency-display/latest-rates",new FetchCurrencyRates(["USD"]))).StatusCode);
            client.DefaultRequestHeaders.Remove("X-Actor");client.DefaultRequestHeaders.Add("X-Actor","owner");
            Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync($"/api/shops/{shop}/currency-display")).StatusCode);
            var response=await client.PutAsJsonAsync($"/api/shops/{shop}/currency-display",new SelectShopCurrency("USD"));Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
            Assert.AreEqual("USD",(await response.Content.ReadFromJsonAsync<ShopCurrencyDisplay>())!.CurrencyCode);
            Assert.AreEqual(HttpStatusCode.OK,(await client.DeleteAsync($"/api/shops/{shop}/currency-display")).StatusCode);
            client.DefaultRequestHeaders.Remove("X-Actor");client.DefaultRequestHeaders.Add("X-Actor","admin");
            Assert.AreEqual(HttpStatusCode.OK,(await client.PutAsJsonAsync("/api/platform/currency-display",new SaveCurrencyDisplay(saved.Revision,"CNY",currencies))).StatusCode);
            var beforeFetch=await repository.GetCurrencyDisplayAsync(ct);
            var latest=await client.PostAsJsonAsync("/api/platform/currency-display/latest-rates",new FetchCurrencyRates(["USD","EUR","HKD","JPY"]));
            Assert.AreEqual(HttpStatusCode.OK,latest.StatusCode);var fetched=await latest.Content.ReadFromJsonAsync<LatestCurrencyRates>();Assert.AreEqual(0.15m,fetched!.Rates.Single(x=>x.Code=="USD").Rate);
            var afterFetch=await repository.GetCurrencyDisplayAsync(ct);Assert.AreEqual(beforeFetch.Revision,afterFetch.Revision);CollectionAssert.AreEqual(beforeFetch.Currencies,afterFetch.Currencies);
            await db.ExecuteAsync("UPDATE dbo.Shop SET IsDisabled=true WHERE Id=@shop",new{shop});client.DefaultRequestHeaders.Remove("X-Actor");client.DefaultRequestHeaders.Add("X-Actor","owner");
            Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync($"/api/shops/{shop}/currency-display")).StatusCode);
        }
        finally{NpgsqlConnection.ClearAllPools();await master.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");}
    }
    private sealed record Actors(Guid Owner,Guid Admin);
    private sealed class AccessHandler:HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));}
    private sealed class Authentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder,Actors actors):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var actor=Request.Headers["X-Actor"].ToString();if(actor=="")return Task.FromResult(AuthenticateResult.NoResult());
            List<Claim> claims=[new("sub",actor),new("scope","shops"),new(ClaimTypes.Role,"Registered"),new(ClaimTypes.Role,"ShopAdministrator"),new("global_person_id",(actor=="owner"?actors.Owner:actor=="admin"?actors.Admin:Guid.NewGuid()).ToString())];
            if(actor=="admin"){claims.Add(new("scope","platform-admin"));claims.Add(new(ClaimTypes.Role,"PlatformAdministrators"));}
            return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(new ClaimsIdentity(claims,"Test")),"Test")));
        }
    }
}
