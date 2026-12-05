using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

[assembly: DoNotParallelize]

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed partial class ShopApplicationTests
{
    private static readonly string Database = "eshop_shop_app_tests_" + Guid.NewGuid().ToString("N");
    private static string ConnectionString = "";
    private static readonly IDataProtectionProvider TestWitnessProvider=new EphemeralDataProtectionProvider();
    private static readonly WitnessStorageProtection TestWitnessStorage=new(TestWitnessProvider);
    private static PlatformAdminRepository Repository => new(Configuration,TestWitnessStorage);
    private static IConfiguration Configuration => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string,string?> { ["ConnectionStrings:platformdb"]=ConnectionString }).Build();

    [ClassInitialize]
    public static async Task InitializeAsync(TestContext context)
    {
        var configured=Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if(string.IsNullOrWhiteSpace(configured))Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION for isolated PostgreSQL tests.");
        ConnectionString=new NpgsqlConnectionStringBuilder(configured){Database=Database}.ConnectionString;
        await using var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configured){Database="postgres"}.ConnectionString);
        await master.ExecuteAsync($"CREATE DATABASE \"{Database}\";");
        await PlatformDatabase.InitializeAsync(Configuration,context.CancellationToken);
        await PlatformDatabase.InitializeAsync(Configuration,context.CancellationToken);
        await using var connection=new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.Address(City,Address1,CreatedOnUtc) VALUES('测试城市','测试路1号',CURRENT_TIMESTAMP);");
        await connection.ExecuteAsync("UPDATE dbo.ShopCategory SET Name='测试分类' WHERE Id=1;");
    }
    [ClassCleanup]
    public static async Task CleanupAsync()
    {
        if(string.IsNullOrWhiteSpace(ConnectionString))return;
        if(!System.Text.RegularExpressions.Regex.IsMatch(Database,"^eshop_shop_app_tests_[a-f0-9]{32}$"))throw new InvalidOperationException("Unexpected test database.");
        NpgsqlConnection.ClearAllPools();
        await using var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString){Database="postgres",Pooling=false}.ConnectionString);
        await master.ExecuteAsync($"DROP DATABASE \"{Database}\" WITH (FORCE);");
    }

    [TestMethod]
    public async Task SubmissionIsIdempotentAndPrivateToApplicant()
    {
        var subject = Guid.NewGuid().ToString();
        var request = Submit();
        var repository = Repository;
        var first = await repository.SubmitApplicationAsync(subject, request, CancellationToken.None);
        var retry = await repository.SubmitApplicationAsync(subject, request, CancellationToken.None);
        Assert.AreEqual(first.Id, retry.Id);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.SubmitApplicationAsync(subject, request with { Name = "不同的资料" }, CancellationToken.None));
        Assert.HasCount(1, await repository.GetApplicationsAsync(subject, CancellationToken.None));
        Assert.IsEmpty(await repository.GetApplicationsAsync("other-user", CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.SubmitApplicationAsync("other-user", request, CancellationToken.None));
    }

    [TestMethod]
    public async Task AnotherPendingApplicationIsRejected()
    {
        var subject = Guid.NewGuid().ToString();
        var repository = Repository;
        await repository.SubmitApplicationAsync(subject, Submit(), CancellationToken.None);
        var error = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.SubmitApplicationAsync(subject, Submit(), CancellationToken.None));
        Assert.AreEqual(409, error.StatusCode);
    }

    [TestMethod]
    public async Task RejectionRequiresReasonAndAllowsNewApplication()
    {
        var subject = Guid.NewGuid().ToString();
        var repository = Repository;
        var application = await repository.SubmitApplicationAsync(subject, Submit(), CancellationToken.None);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(), new(null, ""), false, CancellationToken.None));
        var rejected = await repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(), new(null, "资料不完整"), false, CancellationToken.None);
        Assert.AreEqual((byte)3, rejected.Status);
        Assert.AreEqual("资料不完整", rejected.ReviewNote);
        Assert.IsNull(rejected.ShopId);
        await repository.SubmitApplicationAsync(subject, Submit(), CancellationToken.None);
        Assert.HasCount(2, await repository.GetApplicationsAsync(subject, CancellationToken.None));
    }

    [TestMethod]
    public async Task ConcurrentApprovalCreatesOneShopAndRetryFinishesAuthorization()
    {
        var repository = Repository;
        var application = await repository.SubmitApplicationAsync(Guid.NewGuid().ToString(), Submit(), CancellationToken.None);
        var owner = await OwnerAsync();
        var request = new ReviewShopApplicationRequest(Shop(owner), "审核通过");
        var approvals = await Task.WhenAll(
            repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(), request, true, CancellationToken.None),
            repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(), request, true, CancellationToken.None));
        Assert.AreEqual(approvals[0].ShopId, approvals[1].ShopId);
        Assert.AreEqual((byte)1, approvals[0].Status);
        await using var connection = new NpgsqlConnection(ConnectionString);
        Assert.AreEqual(1, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId WHERE p.PersonGuid=@owner", new { owner }));
        await repository.CompleteApplicationAuthorizationAsync(application.Id, CancellationToken.None);
        var completed = await repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(), new(null, null), true, CancellationToken.None);
        Assert.AreEqual((byte)2, completed.Status);
        Assert.AreEqual(approvals[0].ShopId, completed.ShopId);
        Assert.AreEqual((byte)0, completed.DatabaseProvisioningStatus);
    }

    [TestMethod]
    public async Task InvalidShopRollsBackRoleGrantAndLeavesApplicationPending()
    {
        var repository = Repository;
        var application = await repository.SubmitApplicationAsync(Guid.NewGuid().ToString(), Submit(), CancellationToken.None);
        var owner = await OwnerAsync();
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(),
            new(Shop(owner) with { ShopCategoryId = 999 }, null), true, CancellationToken.None));
        Assert.AreEqual((byte)0, (await repository.GetApplicationAsync(application.Id, CancellationToken.None)).Status);
        await using var connection = new NpgsqlConnection(ConnectionString);
        Assert.AreEqual(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.PersonRoles r JOIN dbo.Person p ON p.Id=r.Person_Id WHERE p.PersonGuid=@owner", new { owner }));
    }

    [TestMethod]
    public async Task ApplicantEndpointsRejectAnonymousAndGuestAndFilterBySubject()
    {
        await using var app = await TestAppAsync();
        using var client = app.GetTestClient();
        using var anonymous = await client.GetAsync("/api/shop-applications", CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-User", "guest");
        using var guest = await client.GetAsync("/api/shop-applications", CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Forbidden, guest.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-User");
        client.DefaultRequestHeaders.Add("X-Test-User", "registered");
        using var own = await client.GetAsync("/api/shop-applications", CancellationToken.None);
        Assert.AreEqual("[]", await own.Content.ReadAsStringAsync(CancellationToken.None));
        using var admin = await client.GetAsync("/api/platform/shop-applications", CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Forbidden, admin.StatusCode);
    }

    [TestMethod]
    public async Task ReviewEndpointResumesAuthorizationWithoutRegisteringAnotherShop()
    {
        var repository = Repository;
        var application = await repository.SubmitApplicationAsync(Guid.NewGuid().ToString(), Submit(), CancellationToken.None);
        var actor = await OwnerAsync();
        var owner = await OwnerAsync();
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.ExecuteAsync("""
                INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING;
                """, new { actor });
        }
        using var identity = new IdentityHandler();
        await using var app = await TestAppAsync(identity);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "registered");
        client.DefaultRequestHeaders.Add("X-Test-Person", actor.ToString());
        client.DefaultRequestHeaders.Authorization = new("Bearer", "admin-test-token");
        using var first = await client.PostAsJsonAsync($"/api/platform/shop-applications/{application.Id}/approve",
            new ReviewShopApplicationRequest(Shop(owner), "通过"), CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Conflict, first.StatusCode);
        var pending = await repository.GetApplicationAsync(application.Id, CancellationToken.None);
        Assert.AreEqual((byte)1, pending.Status);
        using var retry = await client.PostAsJsonAsync($"/api/platform/shop-applications/{application.Id}/approve",
            new ReviewShopApplicationRequest(null, null), CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.OK, retry.StatusCode);
        var completed = await retry.Content.ReadFromJsonAsync<ShopApplicationSummary>(CancellationToken.None);
        Assert.AreEqual(pending.ShopId, completed?.ShopId);
        Assert.AreEqual((byte)2, completed?.Status);
        Assert.AreEqual(identity.OwnerGuid,completed?.OwnerGlobalPersonId);
        Assert.AreNotEqual(owner,completed?.OwnerGlobalPersonId); // The submitted GUID is not trusted.
        Assert.AreEqual(2, identity.Authorizations);
        Assert.AreEqual(1, identity.Preflights);
    }

    private static async Task<WebApplication> TestAppAsync(HttpMessageHandler? identityHandler = null, HttpMessageHandler? messageAccessHandler = null,IEnumerable<KeyValuePair<string,string?>>? selfHostingSettings=null,bool network=false,bool dataExports=false,bool governance=false,bool financialServices=false,bool feeReport=false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders().AddConsole();
        if(network)builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");else builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Identity:Url"] = "https://identity.example" });
        if(selfHostingSettings is not null)builder.Configuration.AddInMemoryCollection(selfHostingSettings);
        if(governance)builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?> { ["ConnectionStrings:platformdb"]=ConnectionString });
        builder.Services.AddSingleton(Repository);
        builder.Services.AddMessagingTrafficProtection();
        builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("public-nearby", limiter =>
        {
            limiter.PermitLimit = 300;
            limiter.Window = TimeSpan.FromMinutes(1);
            limiter.QueueLimit = 0;
        }));
        builder.Services.AddSingleton<ChatImageReader>();
        builder.Services.AddSingleton<HostedShopRuntime>();
        builder.Services.AddSingleton<ListingTemplateLibrary>();
        if(financialServices)builder.AddFinancialServices();
        if (dataExports) builder.Services.AddShopDataExports();
        eShop.ServiceDefaults.OwnedResourceAuthorization.AddOwnedResourceAuthorization(builder.Services);
        builder.Services.AddSingleton<SelfHostedProxy>();
        builder.Services.AddSingleton<SelfHostedPackage>();
        builder.Services.AddHttpClient();
        builder.Services.AddHttpClient("PlatformMessageAccess").ConfigurePrimaryHttpMessageHandler(() => messageAccessHandler ?? new MessageAccessHandler(HttpStatusCode.NoContent));
        if (identityHandler is not null)
            builder.Services.AddHttpClient("ShopOwnerAuthorization").ConfigurePrimaryHttpMessageHandler(() => identityHandler);
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthentication>("Test", _ => { });
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("ShopApplicant", policy => policy.RequireAuthenticatedUser().RequireClaim("scope", "shops")
                .RequireAssertion(c => c.User.IsInRole("Registered") && !c.User.IsInRole("Guests")))
            .AddPolicy("PlatformAdmin", policy => policy.RequireAuthenticatedUser().RequireClaim("scope", "platform-admin"))
            .AddPolicy("PlatformFinance", policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(c => c.User.IsInRole("Registered") && !c.User.IsInRole("Guests")
                    && (c.User.IsInRole("PlatformAdministrators") || c.User.IsInRole("PlatformProcurementFinance"))));
        var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter(); app.MapShopApplications(); app.MapSelfHosting(); app.MapShopApplicationExtras(); app.MapShopApplicationImages(); app.MapShopAgreementSigning();
        app.MapPlatformMessages();
        app.MapPlatformChats();
        app.MapContactInvitations();
        if(financialServices)app.MapFinancialServices();
        app.MapShopCategoryManagement();
        app.MapProductTags();
        app.MapHostedShops();
        app.MapShopBusinessHours();
        app.MapShopLocation();
        app.MapPublicServiceCards();
        app.MapLocalShopDiscovery();
        app.MapPublicMall();
        app.MapShopMapPromotion();
        if (dataExports) app.MapShopDataExports();
        app.MapNearbyShops();
        if(governance){app.MapGovernanceLedger();app.MapCommittee();app.MapGroupBuying();}
        if(feeReport)app.MapPlatformFeeReports();
        await app.StartAsync();
        return app;
    }

    [TestMethod]
    public async Task ApplicationAndApprovalRequireValidCoordinates()
    {
        await using var app = await TestAppAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "customer");
        client.DefaultRequestHeaders.Authorization = new("Bearer", "customer-token");
        foreach (var invalid in new[] { Submit() with { Latitude = null, Longitude = null },
            Submit() with { Longitude = null }, Submit() with { Latitude = 0, Longitude = 0 },
            Submit() with { Latitude = 91 } })
        {
            using var response = await client.PostAsJsonAsync("/api/shop-applications", invalid);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
            StringAssert.Contains(await response.Content.ReadAsStringAsync(), "地图");
        }

        var request = Submit();
        await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(), request, CancellationToken.None);
        await using var db = new NpgsqlConnection(ConnectionString);
        var owner = await OwnerAsync();
        foreach (var coordinate in new double?[] { null, 0 })
        {
            await db.ExecuteAsync("UPDATE dbo.ShopApplication SET Latitude=@coordinate,Longitude=@coordinate WHERE Id=@Id",
                new { coordinate, request.Id });
            var error = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
                Repository.ReviewApplicationAsync(request.Id, Guid.NewGuid(), new(Shop(owner), "通过"), true, CancellationToken.None));
            Assert.AreEqual(400, error.StatusCode);
        }
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>(
            "SELECT Status::int FROM dbo.ShopApplication WHERE Id=@Id", request));
    }

    private static SubmitShopApplicationRequest Submit() => new(Guid.NewGuid(), "测试店", "联系人", "123456789", "测试说明", Latitude: 31.2, Longitude: 121.4);
    private static RegisterShopRequest Shop(Guid owner) => new("审核店铺", owner, 1, 1, 1, "test-" + Guid.NewGuid().ToString("N"));
    private static async Task<Guid> OwnerAsync()
    {
        var owner = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.Person(PersonGuid,Username,Active,Deleted,PasswordFormatId,IsTaxExempt,Star,IsSystemAccount,CreatedOnUtc,LastActivityDateUtc) VALUES(@owner,@username,true,false,1,false,0,false,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP);", new { owner, username = owner.ToString() });
        return owner;
    }

    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-User", out var user)) return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, Request.Headers["X-Test-Subject"].FirstOrDefault() ?? "endpoint-test-user"), new("scope", "shops"),
                new("scope", "platform-admin"), new(ClaimTypes.Role, user == "guest" ? "Guests" : "Registered") };
            if (Request.Headers.TryGetValue("X-Test-Person", out var person)) claims.Add(new("global_person_id", person.ToString()));
            if(user=="shop-owner"||user=="customer")
            {
                claims.RemoveAll(claim=>claim.Type=="scope"&&claim.Value=="platform-admin");
                if(user=="shop-owner")claims.Add(new(ClaimTypes.Role,"ShopAdministrator"));
            }
            if (user=="shop-platform-admin")
            {
                claims.Add(new(ClaimTypes.Role,"ShopAdministrator"));
                claims.Add(new(ClaimTypes.Role,"PlatformAdministrators"));
            }
            if(user=="investor")claims.Add(new(ClaimTypes.Role,"Investors"));
            if(user=="ledger-reader")claims.Add(new(ClaimTypes.Role,"PlatformLedgerReaders"));
            if(user=="procurement-finance")claims.Add(new(ClaimTypes.Role,"PlatformProcurementFinance"));
            if(user=="system-admin")claims.Add(new(ClaimTypes.Role,"Administrators"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")), "Test")));
        }
    }

    private sealed class IdentityHandler : HttpMessageHandler
    {
        public Guid OwnerGuid {get;}=Guid.NewGuid();
        public int Preflights { get; private set; }
        public int Authorizations { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.AreEqual("admin-test-token", request.Headers.Authorization?.Parameter);
            if (request.Method == HttpMethod.Post)
            {
                Assert.IsTrue(request.RequestUri!.AbsolutePath.EndsWith("/resolve"));
                Preflights++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(new ResolvedShopOwner(OwnerGuid,"resolved-applicant"))});
            }
            Authorizations++;
            return Task.FromResult(new HttpResponseMessage(Authorizations == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        }
    }
}
