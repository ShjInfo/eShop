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
public sealed class QuotaTests
{
    [TestMethod]
    public async Task AppliesQuotaConcurrentlyAndClosesOveragesAtShanghaiMonthEnd()
    {
        var connection = Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION to isolated PostgreSQL.");
        var name = "eshop_quota_test_" + Guid.NewGuid().ToString("N");
        var cs = new NpgsqlConnectionStringBuilder(connection) { Database = name, Pooling = false };
        await using var master = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection) { Database = "postgres", Pooling = false }.ConnectionString);
        await master.OpenAsync();
        await master.ExecuteAsync($"""CREATE DATABASE "{name}" """);
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:platformdb"] = cs.ConnectionString,
                ["DataExports:TokenKey"] = "isolated-test",
                ["Identity:Url"] = "https://identity.test"
            });
            var clock = new FixedClock(new(2026, 11, 30, 15, 59, 59, TimeSpan.Zero));
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.AddSingleton<QuotaRepository>();
            builder.Services.AddSingleton<PlatformAdminRepository>();
            builder.Services.AddSingleton<HostedShopRuntime>();
            builder.Services.AddSingleton<ShopDataExports>();
            builder.Services.AddOwnedResourceAuthorization();
            builder.Services.AddHttpClient("PlatformMessageAccess").ConfigurePrimaryHttpMessageHandler(() => new AllowedSession());
            builder.Services.AddAuthentication("quota-test").AddScheme<AuthenticationSchemeOptions, TestAuth>("quota-test", _ => { });
            builder.Services.AddAuthorizationBuilder().AddPolicy("PlatformAdmin", SystemAdministrator.ConfigurePolicy)
                .AddPolicy("ShopApplicant", policy => policy.RequireRole("Registered"));
            await PlatformDatabase.InitializeAsync(builder.Configuration, CancellationToken.None);
            await PlatformDatabase.InitializeAsync(builder.Configuration, CancellationToken.None);
            await using var db = new NpgsqlConnection(cs.ConnectionString);
            await db.OpenAsync();
            var shop = await CreateShop("Fixture East", Actors.Owner);
            var other = await CreateShop("Fixture West", Actors.Other);
            var adminId = await InsertPerson(Actors.Admin);
            await db.ExecuteAsync("""
                INSERT INTO dbo.PersonRoles SELECT @adminId, Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators';
                UPDATE billing.quota_plan SET free_limit=20 WHERE code='free' AND metric='nearby';
                """, new { adminId });

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseMiddleware<QuotaMiddleware>();
            app.MapNearbyShops();
            app.MapShopDataExports();
            app.MapQuotaAdminPages();
            await app.StartAsync();
            using var anonymous = app.GetTestClient();
            using var owner = Client("owner");
            using var otherOwner = Client("other");
            using var reader = Client("reader");
            using var admin = Client("admin");
            const string nearby = "/api/shops/nearby?lat=31.2&lng=121.4";
            const string quotas = "/admin/quotas";
            using var noAuth = await anonymous.GetAsync(nearby);
            Assert.AreEqual(HttpStatusCode.Unauthorized, noAuth.StatusCode);
            using var anonymousAdmin = await anonymous.GetAsync(quotas);
            using var regularAdmin = await owner.GetAsync(quotas);
            Assert.AreEqual(HttpStatusCode.Unauthorized, anonymousAdmin.StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, regularAdmin.StatusCode);

            var run = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => reader.GetAsync(nearby)));
            try
            {
                Assert.AreEqual(20, run.Count(r => r.StatusCode == HttpStatusCode.OK));
                Assert.AreEqual(80, run.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
                var rejected = run.First(r => r.StatusCode == HttpStatusCode.TooManyRequests);
                Assert.Contains("quota_exceeded", await rejected.Content.ReadAsStringAsync());
                Assert.AreEqual("20", Header(rejected, "Limit"));
                Assert.AreEqual("0", Header(rejected, "Remaining"));
                Assert.AreEqual("nearby", Header(rejected, "Metric"));
                Assert.AreEqual("2026-12-01T00:00:00.0000000+08:00", Header(rejected, "Reset"));
                Assert.AreEqual(100L, await db.ExecuteScalarAsync<long>("SELECT count FROM billing.usage_counter WHERE subject_id='reader'"));
                Assert.AreEqual(100L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM billing.usage_event WHERE subject_id='reader'"));
                Console.WriteLine("nearby concurrent=100; HTTP 200=20; HTTP 429=80; counter=100; events=100");
            }
            finally { foreach (var response in run) response.Dispose(); }

            using var independent = await otherOwner.GetAsync(nearby);
            Assert.AreEqual(HttpStatusCode.OK, independent.StatusCode);
            Assert.AreEqual("19", Header(independent, "Remaining"));
            Assert.AreEqual(1L, await db.ExecuteScalarAsync<long>("""
                SELECT count FROM billing.usage_counter WHERE metric='nearby' AND subject_type='shop' AND subject_id=@subject
                """, new { subject = other.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
            using var forbiddenShop = new HttpRequestMessage(HttpMethod.Get, nearby);
            forbiddenShop.Headers.Add("X-Quota-Shop", shop.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var forbiddenNearby = await otherOwner.SendAsync(forbiddenShop);
            Assert.AreEqual(HttpStatusCode.Forbidden, forbiddenNearby.StatusCode);
            var exports = $"/api/shops/{shop}/exports";
            var input = new { type = "orders", format = "csv" };
            using var cross = await otherOwner.PostAsJsonAsync(exports, input);
            Assert.AreEqual(HttpStatusCode.Forbidden, cross.StatusCode);
            using var listing = await owner.GetAsync(exports);
            Assert.AreEqual(HttpStatusCode.OK, listing.StatusCode);
            Assert.AreEqual("10", Header(listing, "Remaining"));
            using var created = await owner.PostAsJsonAsync(exports, input);
            Assert.AreEqual(HttpStatusCode.Accepted, created.StatusCode);
            Assert.AreEqual("9", Header(created, "Remaining"));
            using var otherListing = await otherOwner.GetAsync($"/api/shops/{other}/exports");
            Assert.AreEqual("10", Header(otherListing, "Remaining"));

            await Command("/commands/plans", new()
            {
                ["code"]="growth", ["name"]="成长", ["nearby"]="100000", ["nearbyPrice"]="0.005",
                ["nearbyEnabled"]="true", ["export"]="0", ["exportPrice"]="1.25", ["exportEnabled"]="true", ["reason"]="验收价格"
            });
            await Command($"/commands/shops/{shop}", new()
            {
                ["action"]="plan", ["plan"]="growth", ["overage"]="on", ["reason"]="验收超额"
            });
            // The business queue is single-flight. Clear only the fixture task before exercising the next accepted create.
            await db.ExecuteAsync("UPDATE dbo.shop_data_export SET status='failed' WHERE shop_id=@shop", new { shop });
            using var overage = await owner.PostAsJsonAsync(exports, input);
            Assert.AreEqual(HttpStatusCode.Accepted, overage.StatusCode);
            Assert.AreEqual(1L, await db.ExecuteScalarAsync<long>("SELECT overage_count FROM billing.usage_counter WHERE metric='export'"));
            using var ownerNearby = await owner.GetAsync(nearby);
            Assert.AreEqual("100000", Header(ownerNearby, "Limit"));
            var overview = await admin.GetStringAsync(quotas);
            var details = await admin.GetStringAsync(quotas + $"/shops/{shop}");
            Assert.Contains("Fixture East", overview);
            Assert.Contains("验收超额", details);
            Assert.Contains("value=\"on\" selected", details);
            var csv = await admin.GetStringAsync(quotas + "/csv?search=East&plan=growth");
            Assert.Contains("Fixture East", csv);
            Assert.DoesNotContain("Fixture West", csv);
            if (Environment.GetEnvironmentVariable("ESHOP_QUOTA_CAPTURE_DIRECTORY") is { Length: > 0 } capture)
            {
                await File.WriteAllTextAsync(Path.Combine(capture, "quota-overview.html"), overview);
                await File.WriteAllTextAsync(Path.Combine(capture, "quota-shop.html"), details);
            }

            await Command($"/commands/shops/{shop}", new() { ["action"]="reset", ["reason"]="验收重置" });
            Assert.AreEqual(0L, await db.ExecuteScalarAsync<long>("SELECT count FROM billing.usage_counter WHERE metric='export'"));
            Assert.AreEqual(3L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM billing.quota_admin_audit"));
            var quotaRepository = app.Services.GetRequiredService<QuotaRepository>();
            await quotaRepository.CloseAsync(QuotaMonth.Start(clock.GetUtcNow()), CancellationToken.None);
            Assert.AreEqual(0L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM billing.overage_receivable"));
            clock.Now = clock.Now.AddSeconds(1);
            using var newMonth = await reader.GetAsync(nearby);
            Assert.AreEqual("19", Header(newMonth, "Remaining"));
            for (var retry = 0; retry < 2; retry++)
                await quotaRepository.CloseAsync(QuotaMonth.Start(clock.GetUtcNow()), CancellationToken.None);
            Assert.AreEqual(1.25m, await db.ExecuteScalarAsync<decimal>("SELECT amount FROM billing.overage_receivable"));
            await db.ExecuteAsync("UPDATE billing.quota_plan SET overage_unit_price=2 WHERE code='growth' AND metric='export'");
            await quotaRepository.CloseAsync(QuotaMonth.Start(clock.GetUtcNow()), CancellationToken.None);
            Assert.AreEqual(1.25m, await db.ExecuteScalarAsync<decimal>("SELECT amount FROM billing.overage_receivable"));
            await db.ExecuteAsync("""
                UPDATE billing.quota_plan SET free_limit=0,overage_enabled=true,overage_unit_price=0.01
                WHERE code='free' AND metric='nearby'
                """);
            using var nearbyOverage = await otherOwner.GetAsync(nearby);
            Assert.AreEqual(HttpStatusCode.OK, nearbyOverage.StatusCode);
            Assert.AreEqual(1L, await db.ExecuteScalarAsync<long>("""
                SELECT overage_count FROM billing.usage_counter
                WHERE subject_type='shop' AND subject_id=@subject AND period_start='2026-12-01'
                """, new { subject = other.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
            Console.WriteLine("shop counters isolated; November receivable=CNY 1.25 after reset, repeated closing and new price; December remaining=19");

            HttpClient Client(string actor)
            {
                var http = app.GetTestClient();
                http.DefaultRequestHeaders.Authorization = new("Bearer", actor);
                return http;
            }

            async Task Command(string path, Dictionary<string,string> fields)
            {
                using var response = await admin.PostAsync(quotas + path, new FormUrlEncodedContent(fields));
                Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode, await response.Content.ReadAsStringAsync());
            }

            Task<int> InsertPerson(Guid id) => db.ExecuteScalarAsync<int>("""
                INSERT INTO dbo.Person(PersonGuid,PasswordFormatId,IsTaxExempt,Active,Deleted,Star,IsSystemAccount,CreatedOnUtc,LastActivityDateUtc)
                VALUES(@id,0,false,true,false,0,false,now(),now()) RETURNING id
                """, new { id });

            async Task<int> CreateShop(string name, Guid person)
            {
                var ownerId = await InsertPerson(person);
                return await db.ExecuteScalarAsync<int>("""
                    INSERT INTO dbo.Shop(Name,State,OwnerId,ShopCategoryId,StorageId,Url,SslEnabled,AddressId,ShopInstanceKey,DatabaseProvisioningStatus)
                    VALUES(@name,0,@ownerId,1,1,@url,false,1,@key,2) RETURNING id
                    """, new { name, ownerId, url = Guid.NewGuid().ToString("N"), key = Guid.NewGuid() });
            }
        }
        finally { await master.ExecuteAsync($"""DROP DATABASE "{name}" WITH (FORCE)"""); }
    }

    private static string Header(HttpResponseMessage response, string name) => response.Headers.GetValues("X-Quota-" + name).Single();

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static class Actors
    {
        internal static readonly Guid Owner = Guid.NewGuid();
        internal static readonly Guid Other = Guid.NewGuid();
        internal static readonly Guid Admin = Guid.NewGuid();
        internal static readonly Guid Reader = Guid.NewGuid();
    }

    private sealed class AllowedSession : HttpMessageHandler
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
            var id = actor switch { "owner" => Actors.Owner, "other" => Actors.Other, "admin" => Actors.Admin, "reader" => Actors.Reader, _ => Guid.Empty };
            if (id == Guid.Empty) return Task.FromResult(AuthenticateResult.NoResult());
            List<Claim> claims = [new("sub",actor), new("global_person_id",id.ToString()), new(ClaimTypes.Role,"Registered"),new("scope","shops")];
            if (actor == "admin") claims.AddRange([new(ClaimTypes.Role,SystemAdministrator.Role),new("scope","platform-admin")]);
            else if (actor != "reader") claims.Add(new(ClaimTypes.Role,"ShopAdministrator"));
            return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
