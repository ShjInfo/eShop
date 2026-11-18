using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

[assembly: DoNotParallelize]

namespace Shop.FunctionalTests;

[TestClass, DoNotParallelize]
public sealed class ShopManagementAuthorizationTests
{
    public TestContext TestContext { get; set; } = null!;
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid ShopKey = Guid.NewGuid();
    private static readonly string Database = "eshop_shop_auth_tests_" + Guid.NewGuid().ToString("N");
    private static string _master = "", _connection = "";
    private static ShopFactory _factory = null!;
    private static HttpClient _client = null!;

    [ClassInitialize]
    public static async Task Initialize(TestContext context)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION")
            ?? Environment.GetEnvironmentVariable("ESHOP_TEST_IDENTITY_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured)) Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated shop authorization tests.");
        _master = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false }.ConnectionString;
        _connection = new NpgsqlConnectionStringBuilder(configured) { Database = Database }.ConnectionString;
        await using (var master = new NpgsqlConnection(_master))
            await master.ExecuteAsync($"CREATE DATABASE \"{Database}\"");
        _factory = new ShopFactory();
        _client = _factory.CreateClient();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDbContext>();
        await db.Database.EnsureCreatedAsync(context.CancellationToken);
        db.Shops.Add(new eShop.Shop.API.Shop { Id = ShopKey, Name = "Original shop" });
        db.InventoryItems.Add(new InventoryItem { Id = 1, ProductKey = Guid.NewGuid(), ShopId = ShopKey, QuantityOnHand = 10, QuantityAvailable = 10, UpdatedOnUtc = DateTime.UtcNow });
        db.Shipments.Add(new Shipment { Id = 1, ShopOrderKey = Guid.NewGuid(), CreatedOnUtc = DateTime.UtcNow });
        db.ProductFeedbacks.Add(new ProductFeedback { Id = 1, ProductKey = Guid.NewGuid(), CustomerId = Guid.NewGuid(), Rating = 5, Comment = "Customer feedback", CreatedOnUtc = DateTime.UtcNow });
        db.Categories.Add(new Category { Id = 1, CategoryKey = Guid.NewGuid(), Name = "Original category", Published = true, CreatedOnUtc = DateTime.UtcNow, UpdatedOnUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(context.CancellationToken);
        await using var shop = new NpgsqlConnection(_connection);
        await shop.ExecuteAsync("""
            CREATE SCHEMA dbo;
            CREATE TABLE dbo.ShopInstance(Id integer PRIMARY KEY, ShopInstanceKey uuid, GlobalShopId integer,
                OwnerGlobalPersonId uuid, IsActive boolean, Name text, PlatformBaseUrl text, DefaultCurrencyCode text);
            INSERT INTO dbo.ShopInstance VALUES(1,@ShopKey,1,@Owner,true,'Original shop','https://platform.test','CNY');
            SELECT setval(pg_get_serial_sequence('shipments','Id'),1);
            SELECT setval(pg_get_serial_sequence('categories','Id'),1);
            SELECT setval(pg_get_serial_sequence('product_feedback','Id'),1);
            """, new { ShopKey, Owner });
    }

    [ClassCleanup]
    public static async Task Cleanup()
    {
        _client?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
        if (string.IsNullOrEmpty(_master)) return;
        Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(Database, "^eshop_shop_auth_tests_[a-f0-9]{32}$"));
        NpgsqlConnection.ClearAllPools();
        await using var master = new NpgsqlConnection(_master);
        await master.ExecuteAsync($"DROP DATABASE IF EXISTS \"{Database}\" WITH (FORCE)");
    }

    [TestMethod]
    [DataRow("POST", "/api/shop/inventory/1/adjust", "{\"quantity\":2,\"transactionType\":1}", 200)]
    [DataRow("PUT", "/api/shop/shipments/1/dispatch", "{\"trackingNumber\":\"owner-tracking\"}", 200)]
    [DataRow("PUT", "/api/shop", "{\"name\":\"Owner updated shop\"}", 200)]
    [DataRow("POST", "/api/shop/shipments", "{}", 201)]
    [DataRow("POST", "/api/shop/orders/mirror", "{}", 200)]
    [DataRow("POST", "/api/catalog/categories", "{\"name\":\"Owner category\"}", 201)]
    [DataRow("PUT", "/api/catalog/categories/1", "{\"name\":\"Owner updated category\",\"published\":true}", 200)]
    [DataRow("DELETE", "/api/catalog/categories/1", null, 204)]
    [DataRow("PUT", "/api/catalog/feedback/1/reply", "{\"reply\":\"Owner reply\"}", 200)]
    [DataRow("GET", "/api/shop/inventory", null, 200)]
    [DataRow("GET", "/api/shop/shipments", null, 200)]
    [DataRow("GET", "/api/platform/filter-config", null, 200)]
    public async Task ManagementRoutesRequireTheCurrentShopOwner(string method, string path, string? body, int ownerStatus)
    {
        var before = await SnapshotAsync();
        foreach (var actor in new[] { "anonymous", "guest", "member", "foreign-owner", "owner-no-scope", "owner-no-role", "platform-admin" })
        {
            using var response = await SendAsync(method, path, body, actor);
            Assert.AreEqual(actor == "anonymous" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, response.StatusCode, $"{actor}: {method} {path}");
        }
        Assert.AreEqual(before, await SnapshotAsync(), "被拒绝的调用不得修改任何经营数据。");
        using var allowed = await SendAsync(method, path, body, "owner");
        Assert.AreEqual((HttpStatusCode)ownerStatus, allowed.StatusCode, await allowed.Content.ReadAsStringAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task OwnerWritesPersistAndDisabledShopRejectsFurtherWrites()
    {
        await using var connection = new NpgsqlConnection(_connection);
        var initial = await connection.ExecuteScalarAsync<decimal>("SELECT \"QuantityOnHand\" FROM inventory_items WHERE \"Id\"=1");
        using (var response = await SendAsync("POST", "/api/shop/inventory/1/adjust", "{\"quantity\":3,\"transactionType\":1}", "owner"))
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(initial + 3, await connection.ExecuteScalarAsync<decimal>("SELECT \"QuantityOnHand\" FROM inventory_items WHERE \"Id\"=1"));
        await connection.ExecuteAsync("UPDATE dbo.ShopInstance SET IsActive=false WHERE Id=1");
        try
        {
            var before = await SnapshotAsync();
            using var denied = await SendAsync("POST", "/api/shop/inventory/1/adjust", "{\"quantity\":100,\"transactionType\":1}", "owner");
            Assert.AreEqual((HttpStatusCode)423, denied.StatusCode);
            Assert.AreEqual(before, await SnapshotAsync());
        }
        finally { await connection.ExecuteAsync("UPDATE dbo.ShopInstance SET IsActive=true WHERE Id=1"); }
    }

    [TestMethod]
    public async Task CustomerAndPublicRoutesKeepTheirExistingAccess()
    {
        using (var categories = await _client.GetAsync("/api/catalog/categories", TestContext.CancellationToken)) Assert.AreEqual(HttpStatusCode.OK, categories.StatusCode);
        using (var shop = await _client.GetAsync("/api/shop", TestContext.CancellationToken)) Assert.AreEqual(HttpStatusCode.OK, shop.StatusCode);
        using (var quote = await SendAsync("POST", "/api/shop/pricing/quote", "{\"currencyCode\":\"CNY\",\"items\":[]}", "guest"))
            Assert.AreEqual(HttpStatusCode.OK, quote.StatusCode);
        using var feedback = await SendAsync("POST", "/api/catalog/feedback", "{\"rating\":5,\"comment\":\"Guest feedback\"}", "guest");
        Assert.AreEqual(HttpStatusCode.Created, feedback.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendAsync(string method, string path, string? body, string actor)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null) request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        if (actor != "anonymous") request.Headers.Add("X-Test-Actor", actor);
        return await _client.SendAsync(request);
    }

    private static async Task<string> SnapshotAsync()
    {
        await using var connection = new NpgsqlConnection(_connection);
        return await connection.ExecuteScalarAsync<string>("""
            SELECT json_build_array(
                (SELECT json_agg(t ORDER BY "Id") FROM inventory_items t),
                (SELECT json_agg(t ORDER BY "Id") FROM inventory_transactions t),
                (SELECT json_agg(t ORDER BY "Id") FROM shipments t),
                (SELECT json_agg(t ORDER BY "Id") FROM shops t),
                (SELECT json_agg(t ORDER BY "Id") FROM shop_orders t),
                (SELECT json_agg(t ORDER BY "Id") FROM categories t),
                (SELECT json_agg(t ORDER BY "Id") FROM product_feedback t))::text;
            """) ?? throw new InvalidOperationException("Missing database snapshot.");
    }

    private sealed class ShopFactory : WebApplicationFactory<ShopCatalogRepository>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.UseSetting("ConnectionStrings:shopdb", _connection);
            builder.UseSetting("Identity:IntrospectionSecret", "unused-test-secret");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            { ["ConnectionStrings:shopdb"] = _connection, ["Identity:IntrospectionSecret"] = "unused-test-secret" }));
            builder.ConfigureServices(services =>
            {
                foreach (var service in services.Where(s => s.ImplementationType == typeof(ShopMigrationService)).ToArray()) services.Remove(service);
                services.AddAuthentication(options =>
                { options.DefaultAuthenticateScheme = "Test"; options.DefaultChallengeScheme = "Test"; options.DefaultForbidScheme = "Test"; })
                    .AddScheme<AuthenticationSchemeOptions, ActorAuthentication>("Test", _ => { });
            });
        }
    }

    private sealed class ActorAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var actor = Request.Headers["X-Test-Actor"].ToString();
            if (string.IsNullOrEmpty(actor)) return Task.FromResult(AuthenticateResult.NoResult());
            var person = actor.StartsWith("owner", StringComparison.Ordinal) ? Owner : Guid.NewGuid();
            var claims = new List<Claim> { new("sub", actor), new("global_person_id", person.ToString("D")) };
            claims.Add(new(ClaimTypes.Role, actor == "guest" ? "Guests" : "Registered"));
            if (actor is "owner" or "foreign-owner" or "owner-no-scope") claims.Add(new(ClaimTypes.Role, "ShopAdministrator"));
            if (actor == "platform-admin") claims.Add(new(ClaimTypes.Role, "PlatformAdministrators"));
            if (actor != "owner-no-scope") claims.Add(new("scope", "shops"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
