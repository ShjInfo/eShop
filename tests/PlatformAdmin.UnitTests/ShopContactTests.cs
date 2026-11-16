using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Dapper;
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
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class ShopContactTests
{
    private static readonly Guid OwnerId = Guid.NewGuid();

    [TestMethod]
    public async Task ApprovalAndVisibilityGuardContactDataAndClicks()
    {
        var source = Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if (string.IsNullOrWhiteSpace(source)) Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION to isolated PostgreSQL.");
        await using var master = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(source) { Database = "postgres", Pooling = false }.ConnectionString);
        await master.OpenAsync();
        var name = "b6c_contact_" + Guid.NewGuid().ToString("N");
        await master.ExecuteAsync($"""CREATE DATABASE "{name}" """);
        try
        {
            var cs = new NpgsqlConnectionStringBuilder(source) { Database = name, Pooling = false }.ConnectionString;
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:platformdb"] = cs,
                ["Identity:Url"] = "https://identity.test"
            });
            builder.Services.AddSingleton<PlatformAdminRepository>();
            builder.Services.AddOwnedResourceAuthorization();
            builder.Services.AddHttpClient("PlatformMessageAccess").ConfigurePrimaryHttpMessageHandler(() => new ActiveAccount());
            builder.Services.AddAuthentication("contact-test").AddScheme<AuthenticationSchemeOptions, TestAuth>("contact-test", _ => { });
            builder.Services.AddAuthorizationBuilder().AddPolicy("ShopApplicant", policy => policy.RequireAuthenticatedUser()
                .RequireClaim("scope", "shops").RequireAssertion(actor =>
                    actor.User.IsInRole("Registered") && !actor.User.IsInRole("Guests")))
                .AddPolicy("PlatformAdmin", SystemAdministrator.ConfigurePolicy);
            await PlatformDatabase.InitializeAsync(builder.Configuration, CancellationToken.None);
            await PlatformDatabase.InitializeAsync(builder.Configuration, CancellationToken.None);
            await using var db = new NpgsqlConnection(cs);
            await db.OpenAsync();
            var shopId = await db.ExecuteScalarAsync<int>("""
                WITH owner AS (
                    INSERT INTO dbo.person(personguid,passwordformatid,istaxexempt,active,deleted,star,issystemaccount,createdonutc,lastactivitydateutc)
                    VALUES(@OwnerId,0,false,true,false,0,false,now(),now()) RETURNING id
                )
                INSERT INTO dbo.shop(name,state,ownerid,shopcategoryid,storageid,url,sslenabled,addressid,shopinstancekey,databaseprovisioningstatus)
                SELECT 'B6c contact fixture',0,id,1,1,'b6c-contact.example',false,1,@key,2 FROM owner RETURNING id
                """, new { OwnerId, key = Guid.NewGuid() });
            await db.ExecuteAsync("""
                INSERT INTO dbo.shopapplication(id, applicantsubject,name,contactname,phone,description,status,shopid,latitude,longitude)
                VALUES(@id,'owner','B6c contact fixture','','','',2,@shopId,31.2,121.4)
                """, new { id = Guid.NewGuid(), shopId });

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapShopContacts();
            app.MapNearbyShops();
            await app.StartAsync();
            using var anonymous = app.GetTestClient();
            using var guest = Client("guest");
            using var owner = Client("owner");
            using var reader = Client("reader");
            using var admin = Client("admin");
            var path = $"/api/shops/{shopId}/contact";
            var review = $"/api/platform/shops/{shopId}/contact";
            const string nearby = "/api/shops/nearby?lat=31.2&lng=121.4";
            const string phone = "13800000000";
            var qr = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jL1QAAAAASUVORK5CYII=");

            await Verify(anonymous.GetAsync(path), HttpStatusCode.Unauthorized);
            await Verify(anonymous.GetAsync(nearby), HttpStatusCode.Unauthorized);
            await Verify(guest.GetAsync(path + "/qr"), HttpStatusCode.Forbidden);
            await Verify(reader.PutAsJsonAsync(path + "/settings", new ShopContactSettings(phone, "fixture_wechat", qr, true, true)), HttpStatusCode.Forbidden);
            await Verify(owner.PutAsJsonAsync(path + "/settings", new ShopContactSettings("invalid", null, null, true, false)), HttpStatusCode.BadRequest);
            await Verify(owner.PutAsJsonAsync(path + "/settings", new ShopContactSettings(phone, "fixture_wechat", qr, true, true)), HttpStatusCode.OK);
            Assert.IsNull((await reader.GetFromJsonAsync<PublicShopContact>(path))!.Phone);
            Assert.IsNull((await reader.GetFromJsonAsync<NearbyShopPage>(nearby))!.Items.Single().WeChatId);
            await Verify(reader.GetAsync(path + "/qr"), HttpStatusCode.NotFound);
            await Verify(reader.GetAsync(review), HttpStatusCode.Forbidden);
            var draft = (await admin.GetFromJsonAsync<ShopContactSettings>(review))!;
            await Verify(admin.PostAsJsonAsync(review + "/review", new ShopContactReview(Guid.NewGuid(), true)), HttpStatusCode.Conflict);
            await Verify(admin.PostAsJsonAsync(review + "/review", new ShopContactReview(draft.Revision!.Value, true)), HttpStatusCode.NoContent);
            var published = (await reader.GetFromJsonAsync<NearbyShopPage>(nearby))!.Items.Single();
            Assert.AreEqual(phone, published.Phone);
            Assert.AreEqual("fixture_wechat", published.WeChatId);
            CollectionAssert.AreEqual(qr, await reader.GetByteArrayAsync(path + "/qr"));

            var requests = await Task.WhenAll(Enumerable.Range(0, 10).Select(index =>
                reader.PostAsync(path + "/actions/" + ((index % 3) switch { 0 => "phone", 1 => "wechat", _ => "nav" }), null)));
            try
            {
                Assert.AreEqual(3, requests.Count(r => r.StatusCode == HttpStatusCode.NoContent));
                Assert.AreEqual(7, requests.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
                Assert.AreEqual(3L, await db.ExecuteScalarAsync<long>(
                    "SELECT count(*) FROM dbo.shop_contact_audit WHERE shop_id=@shopId AND actor='reader'", new { shopId }));
            }
            finally { foreach (var response in requests) response.Dispose(); }
            await Verify(owner.PostAsync(path + "/actions/nav", null), HttpStatusCode.NoContent);
            await Verify(owner.PutAsJsonAsync(path + "/settings", new ShopContactSettings(phone, "fixture_wechat", qr, false, false)), HttpStatusCode.OK);
            Assert.IsNull((await reader.GetFromJsonAsync<PublicShopContact>(path))!.Phone);
            await Verify(reader.GetAsync(path + "/qr"), HttpStatusCode.NotFound);
            await Verify(owner.PostAsync(path + "/actions/phone", null), HttpStatusCode.NotFound);
            Console.WriteLine("Concurrent clicks: 10 requests, 3 approved and audited, 7 rejected. Owner limit independent. Visibility disabled immediately.");

            HttpClient Client(string actor)
            {
                var client = app.GetTestClient();
                client.DefaultRequestHeaders.Authorization = new("Bearer", actor);
                return client;
            }
        }
        finally { await master.ExecuteAsync($"""DROP DATABASE "{name}" WITH (FORCE)"""); }
    }

    private static async Task Verify(Task<HttpResponseMessage> request, HttpStatusCode expected)
    {
        using var response = await request;
        Assert.AreEqual(expected, response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private sealed class ActiveAccount : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    }

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var actor = Request.Headers.Authorization.ToString().Split(' ').Last();
            if (actor is not ("owner" or "reader" or "admin" or "guest"))
                return Task.FromResult(AuthenticateResult.NoResult());
            List<Claim> claims = [new("sub", actor), new("scope", "shops"),
                new(ClaimTypes.Role, actor == "guest" ? "Guests" : "Registered")];
            if (actor == "owner")
                claims.AddRange([new("global_person_id", OwnerId.ToString()), new(ClaimTypes.Role, "ShopAdministrator")]);
            if (actor == "admin")
                claims.AddRange([new("global_person_id", Guid.NewGuid().ToString()), new(ClaimTypes.Role, SystemAdministrator.Role),
                    new("scope", "platform-admin")]);
            return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
