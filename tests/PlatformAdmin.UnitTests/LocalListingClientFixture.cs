using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class LocalListingTests
{
    [TestMethod]
    public async Task HostThreeClientListingFixture()
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        var key = Environment.GetEnvironmentVariable("ESHOP_TEST_INFORMATION_KEY");
        var port = Environment.GetEnvironmentVariable("ESHOP_TEST_INFORMATION_PORT");
        var validPort = int.TryParse(port, out var number);
        if (string.IsNullOrWhiteSpace(configured) || string.IsNullOrWhiteSpace(key) || !validPort)
            Assert.Inconclusive("Set the isolated connection and loopback fixture settings.");
        var clock = new ListingTestClock();
        var publisher = Guid.Parse(Environment.GetEnvironmentVariable("ESHOP_TEST_INFORMATION_PUBLISHER")!);
        var visitor = Guid.Parse(Environment.GetEnvironmentVariable("ESHOP_TEST_INFORMATION_VISITOR")!);
        var reviewer = Guid.NewGuid();
        var dbName = "eshop_information_client_" + Guid.NewGuid().ToString("N");
        var admin = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
        Assert.AreEqual("127.0.0.1", admin.Host);
        await using var server = new NpgsqlConnection(admin.ConnectionString);
        await server.OpenAsync(TestContext.CancellationToken);
        await server.ExecuteAsync($"CREATE DATABASE \"{dbName}\"");
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Database = dbName }.ConnectionString;
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls($"http://127.0.0.1:{number}");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:platformdb"] = connection,
                ["LocalCommerce:ListingsEnabled"] = "true",
                ["Identity:Url"] = "http://127.0.0.1:8"
            });
            builder.Services.AddSingleton<PlatformAdminRepository>();
            builder.Services.AddSingleton<LocalListings>();
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.AddHttpClient("PlatformMessageAccess").ConfigurePrimaryHttpMessageHandler(() => new MockListingIdentity());
            builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, FixtureAuth>("Test", _ => { });
            builder.Services.AddAuthorizationBuilder()
                .AddPolicy("ShopApplicant", policy => policy.RequireAuthenticatedUser().RequireClaim("scope", "shops"))
                .AddPolicy("PlatformAdmin", policy => policy.RequireRole("PlatformAdministrators"));
            await PlatformDatabase.InitializeAsync(builder.Configuration, TestContext.CancellationToken);
            await using var db = new NpgsqlConnection(connection);
            await db.ExecuteAsync("""
                INSERT INTO dbo.person(personguid,passwordformatid,istaxexempt,active,deleted,star,issystemaccount,createdonutc,lastactivitydateutc)
                SELECT person,0,false,true,false,0,false,now(),now() FROM unnest(@people) person
                """, new { people = new[] { publisher, visitor, reviewer } });

            await using var app = builder.Build();
            var store = app.Services.GetRequiredService<LocalListings>();
            var grants = new Dictionary<string, Guid>();
            foreach (var category in new[] { "housing-offer", "job-opening", "recycling" })
                grants.Add(category, await store.GrantAsync(reviewer,
                    new(publisher, category, "隔离测试发布主体", "I01–I06 合成授权", clock.Now.AddYears(1)),
                    TestContext.CancellationToken));

            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool Authorized(HttpContext http) => http.Request.Headers["X-Information-Fixture"] == key;
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapLocalListings();
            app.MapGet("/fixture/information", (HttpContext http) => Authorized(http)
                ? Results.Ok(new { publisher, visitor, grants, now = clock.Now })
                : Results.NotFound());
            app.MapPost("/fixture/information/clock", (HttpContext http, DateTimeOffset at) =>
            {
                if (!Authorized(http)) return Results.NotFound();
                clock.Now = at.ToUniversalTime();
                return Results.NoContent();
            });
            app.MapPost("/fixture/information/done", (HttpContext http) =>
            {
                if (!Authorized(http)) return Results.NotFound();
                http.Response.OnCompleted(() => { done.TrySetResult(); return Task.CompletedTask; });
                return Results.NoContent();
            });
            await app.StartAsync(TestContext.CancellationToken);
            await done.Task.WaitAsync(TimeSpan.FromMinutes(20), TestContext.CancellationToken);
        }
        finally { await server.ExecuteAsync($"DROP DATABASE IF EXISTS \"{dbName}\" WITH (FORCE)"); }
    }
}
