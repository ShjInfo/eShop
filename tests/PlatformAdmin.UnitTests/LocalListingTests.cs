using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Dapper;
using eShop.LocalCommerce;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass, DoNotParallelize]
public sealed partial class LocalListingTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("I01", "housing-offer", "owner", "仓库出租", "month", true)]
    [DataRow("I02", "housing-wanted", "seeker", "求租商铺", "month", false)]
    [DataRow("I03", "job-opening", "employer", "招装卸工", "hour", true)]
    [DataRow("I04", "job-wanted", "candidate", "周末场务", null, false)]
    [DataRow("I05", "used-goods", "seller", "个人转让书桌", "item", false)]
    [DataRow("I06", "recycling", "collector", "旧手机回收", "item", true)]
    public async Task PublicationAndWithdrawalNeverCreateACommerceRecord(string scenario, string category,
        string role, string title, string? amountUnit, bool needsAuthorization)
    {
        var ct = TestContext.CancellationToken;
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured)) Assert.Inconclusive("Set an isolated PostgreSQL connection.");
        var name = "eshop_local_listing_test_" + Guid.NewGuid().ToString("N");
        await using var adminDb = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configured)
            { Database = "postgres", Pooling = false }.ConnectionString);
        await adminDb.OpenAsync(ct);
        await adminDb.ExecuteAsync($"CREATE DATABASE \"{name}\"");
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(configured) { Database = name, Pooling = false }.ConnectionString;
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:platformdb"] = connection,
                ["LocalCommerce:ListingsEnabled"] = "true"
            });
            builder.Services.AddSingleton<PlatformAdminRepository>();
            builder.Services.AddSingleton<LocalListings>();
            var clock = new ListingTestClock();
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.AddHttpClient("PlatformMessageAccess").ConfigurePrimaryHttpMessageHandler(() => new MockListingIdentity());
            builder.Configuration["Identity:Url"] = "http://127.0.0.1:8";
            builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, FixtureAuth>("Test", _ => { });
            builder.Services.AddAuthorizationBuilder()
                .AddPolicy("ShopApplicant", policy => policy.RequireAuthenticatedUser().RequireRole("Registered").RequireClaim("scope", "shops"))
                .AddPolicy("PlatformAdmin", policy => policy.RequireAuthenticatedUser().RequireRole("PlatformAdministrators").RequireClaim("scope", "platform-admin"));

            await PlatformDatabase.InitializeAsync(builder.Configuration, ct);
            await using var db = new NpgsqlConnection(connection);
            await db.OpenAsync(ct);
            var publisher = Guid.NewGuid();
            var other = Guid.NewGuid();
            var reviewer = Guid.NewGuid();
            await db.ExecuteAsync("""
                INSERT INTO dbo.person(personguid,passwordformatid,istaxexempt,active,deleted,star,issystemaccount,createdonutc,lastactivitydateutc)
                SELECT person,0,false,true,false,0,false,now(),now() FROM unnest(@people) person;
                INSERT INTO dbo.personroles
                SELECT p.id,r.id FROM dbo.person p CROSS JOIN dbo.customerrole r
                WHERE p.personguid=@reviewer AND r.systemname='PlatformAdministrators';
                """, new { people = new[] { publisher, other, reviewer }, reviewer });

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapLocalListings();
            await app.StartAsync(ct);
            using var client = app.GetTestClient();
            const string root = "/api/local-listings";
            const string subject = "隔离测试发布主体";
            var seedText = Environment.GetEnvironmentVariable("ESHOP_TEST_COMMERCE_SEED");
            var seed = seedText is null ? 41017 : int.Parse(seedText,CultureInfo.InvariantCulture);
            var index = int.Parse(scenario.AsSpan(1),CultureInfo.InvariantCulture);
            var random = new Random(unchecked(seed * 31 + index));
            var region = random.Next(2) == 0 ? "371083" : "440305";
            var days = random.Next(1,10);
            var minimum = random.Next(20,201);
            var maximum = minimum + random.Next(1,51);
            var input = new LocalListingInput(Guid.NewGuid(), category, region, title + " " + random.Next(100,1000), "隔离测试用例",
                days, role, needsAuthorization ? subject : null, "测试片区", "周六上午",
                amountUnit is null ? null : minimum, amountUnit is null ? null : maximum, amountUnit, null);
            await AssertStatusAsync(HttpStatusCode.Unauthorized, HttpMethod.Post, root, null, input);

            if (needsAuthorization)
            {
                await AssertStatusAsync(HttpStatusCode.BadRequest, HttpMethod.Post, root, publisher, input);
                var authorization = new LocalListingAuthorizationInput(publisher, category, subject,
                    "isolated-review-" + scenario, DateTimeOffset.UtcNow.AddDays(10).ToOffset(TimeSpan.FromHours(8)));
                await AssertStatusAsync(HttpStatusCode.Forbidden, HttpMethod.Post, root + "/authorizations", publisher, authorization);
                using var grant = await RequestAsync(HttpMethod.Post, root + "/authorizations", reviewer, authorization, isReviewer: true);
                Assert.AreEqual(HttpStatusCode.OK, grant.StatusCode, await grant.Content.ReadAsStringAsync(ct));
                input = input with { AuthorizationId = (await grant.Content.ReadFromJsonAsync<AuthorizationResult>(ct))!.Id };
                await AssertStatusAsync(HttpStatusCode.Forbidden, HttpMethod.Post, root, other, input);
            }

            builder.Configuration["LocalCommerce:ListingsEnabled"] = "false";
            await AssertStatusAsync(HttpStatusCode.NotFound, HttpMethod.Post, root, publisher, input);
            builder.Configuration["LocalCommerce:ListingsEnabled"] = "true";
            using var posted = await RequestAsync(HttpMethod.Post, root, publisher, input);
            Assert.AreEqual(HttpStatusCode.Created, posted.StatusCode, await posted.Content.ReadAsStringAsync(ct));
            var listing = (await posted.Content.ReadFromJsonAsync<LocalListing>(ct))!;
            using var replay = await RequestAsync(HttpMethod.Post, root, publisher, input);
            Assert.AreEqual(HttpStatusCode.Created, replay.StatusCode);
            Assert.AreEqual(listing.Id, (await replay.Content.ReadFromJsonAsync<LocalListing>(ct))!.Id);
            await AssertStatusAsync(HttpStatusCode.Conflict, HttpMethod.Post, root, publisher, input with { Title = "篡改标题" });

            using var visible = await client.GetAsync($"{root}/{listing.Id}", ct);
            Assert.AreEqual(HttpStatusCode.OK, visible.StatusCode);
            var publicJson = await visible.Content.ReadAsStringAsync(ct);
            Assert.IsFalse(publicJson.Contains(publisher.ToString(), StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(publicJson.Contains("isolated-review", StringComparison.Ordinal));
            using var list = await client.GetAsync($"{root}?region={region}&category={category}", ct);
            Assert.AreEqual(listing.Id, (await list.Content.ReadFromJsonAsync<LocalListing[]>(ct))!.Single().Id);

            await AssertStatusAsync(HttpStatusCode.Unauthorized, HttpMethod.Post, $"{root}/{listing.Id}/contact", null);
            await AssertStatusAsync(HttpStatusCode.Conflict, HttpMethod.Post, $"{root}/{listing.Id}/contact", publisher);
            using var contact = await RequestAsync(HttpMethod.Post, $"{root}/{listing.Id}/contact", other);
            Assert.AreEqual(HttpStatusCode.OK, contact.StatusCode, await contact.Content.ReadAsStringAsync(ct));
            var contactEntry = (await contact.Content.ReadFromJsonAsync<eShop.Chat.ContactEntry>(ct))!;
            Assert.AreEqual("Pending", contactEntry.State);
            using var retryContact = await RequestAsync(HttpMethod.Post, $"{root}/{listing.Id}/contact", other);
            Assert.AreEqual(contactEntry.Id, (await retryContact.Content.ReadFromJsonAsync<eShop.Chat.ContactEntry>(ct))!.Id);
            Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PlatformContactRequest WHERE Id=@Id",
                new { contactEntry.Id }));

            await AssertStatusAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"{root}/{listing.Id}/checkout", publisher, new { amount = 60 });
            await AssertStatusAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"{root}/{listing.Id}/payment", publisher, new { amount = 60 });
            await AssertStatusAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"{root}/{listing.Id}/withdraw", other);
            await AssertStatusAsync(HttpStatusCode.NoContent, HttpMethod.Post, $"{root}/{listing.Id}/withdraw", publisher);
            await AssertStatusAsync(HttpStatusCode.NoContent, HttpMethod.Post, $"{root}/{listing.Id}/withdraw", publisher);
            await AssertStatusAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{root}/{listing.Id}", null);
            await AssertStatusAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"{root}/{listing.Id}/contact", other);
            using var afterWithdraw = await client.GetAsync($"{root}?region={region}&category={category}", ct);
            Assert.IsEmpty((await afterWithdraw.Content.ReadFromJsonAsync<LocalListing[]>(ct))!);
            using var second = await RequestAsync(HttpMethod.Post, root, publisher, input with { RequestId = Guid.NewGuid(), Days = 1 });
            Assert.AreEqual(HttpStatusCode.Created, second.StatusCode, await second.Content.ReadAsStringAsync(ct));
            var expiring = (await second.Content.ReadFromJsonAsync<LocalListing>(ct))!;
            await AssertStatusAsync(HttpStatusCode.OK, HttpMethod.Get, $"{root}/{expiring.Id}", null);
            clock.Now = expiring.ExpiresAt;
            await AssertStatusAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{root}/{expiring.Id}", null);
            await AssertStatusAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"{root}/{expiring.Id}/contact", other);
            using var afterExpiry = await client.GetAsync($"{root}?region={region}&category={category}", ct);
            Assert.IsEmpty((await afterExpiry.Content.ReadFromJsonAsync<LocalListing[]>(ct))!);
            using var mine = await RequestAsync(HttpMethod.Get, root + "/mine", publisher);
            var personal = (await mine.Content.ReadFromJsonAsync<LocalListing[]>(ct))!;
            var withdrawn = personal.Single(row => row.Id == listing.Id);
            Assert.IsNotNull(withdrawn.WithdrawnAt);
            Assert.AreEqual("withdrawn", withdrawn.Status);
            Assert.AreEqual("expired", personal.Single(row => row.Id == expiring.Id).Status);
            Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM local_commerce.listing"));
            TestContext.WriteLine($"COMMERCE_INPUT\t{scenario}\t{seed}\t{region}\t{days}\t{(amountUnit is null ? null : minimum)}\t{(amountUnit is null ? null : maximum)}");
            TestContext.WriteLine($"{scenario}\t{listing.Id}\t{category}\t{contactEntry.Id}\t201\t404/404\t204\t404\t{withdrawn.WithdrawnAt:O}\t{expiring.Id}\t{expiring.ExpiresAt:O}");

            async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string path, Guid? actor, object? payload = null, bool isReviewer = false)
            {
                using var request = new HttpRequestMessage(method, path);
                if (actor.HasValue) request.Headers.Add("X-Test-Actor", actor.Value.ToString());
                if (isReviewer) request.Headers.Add("X-Test-Reviewer", "true");
                if (payload is not null) request.Content = JsonContent.Create(payload);
                return await client.SendAsync(request, ct);
            }

            async Task AssertStatusAsync(HttpStatusCode expected, HttpMethod method, string path, Guid? actor, object? payload = null)
            {
                using var response = await RequestAsync(method, path, actor, payload);
                Assert.AreEqual(expected, response.StatusCode, await response.Content.ReadAsStringAsync(ct));
            }
        }
        finally
        {
            await adminDb.ExecuteAsync($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    private sealed record AuthorizationResult(Guid Id);

    private sealed class ListingTestClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class MockListingIdentity : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/recipient", StringComparison.Ordinal) != true)
                return new(HttpStatusCode.NoContent);
            var input = await request.Content!.ReadFromJsonAsync<MockRecipient>(ct);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { input!.Subject, UserName = "隔离测试发布者" }) };
        }
    }

    private sealed record MockRecipient(string Subject);

    private sealed class FixtureAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Test-Actor"].ToString(), out var actor) &&
                !Guid.TryParse(Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.Ordinal), out actor))
                return Task.FromResult(AuthenticateResult.NoResult());
            if (!Request.Headers.ContainsKey("Authorization")) Request.Headers.Authorization = $"Bearer {actor:D}";
            var reviewer = Request.Headers.ContainsKey("X-Test-Reviewer");
            var claims = new List<Claim> { new("global_person_id", actor.ToString()), new("sub", actor.ToString()), new(ClaimTypes.Role, "Registered"), new("scope", "shops") };
            if (reviewer)
            {
                claims.Add(new(ClaimTypes.Role, "PlatformAdministrators"));
                claims.Add(new("scope", "platform-admin"));
            }
            return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
