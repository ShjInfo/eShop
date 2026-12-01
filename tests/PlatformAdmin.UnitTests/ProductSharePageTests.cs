using System.Net;
using Dapper;
using eShop.Bundles;
using eShop.PlatformAdmin.API;
using eShop.ProductDisplay;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass]
public class ProductSharePageTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task PreviewPageMatchesFixtureShowsBenefitsAndIsUnavailableInProduction()
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var fixture = CatalogPreviewData.Create(day).Single(item => item.Id == 100);
        var reader = new Reader
        {
            Document = new(fixture.Name, fixture.Description, fixture.Display.Price, "CNY", "街商汇 · 模拟商品", [], true)
            { Display = fixture.Display, IsPreview = true }
        };
        var url = $"/share/preview/{day:yyyy-MM-dd}/products/100";
        await using (var app = await StartAsync(reader, development: true))
        {
            using var client = app.GetTestClient();
            var html = WebUtility.HtmlDecode(await client.GetStringAsync(url, TestContext.CancellationToken));
            Assert.AreEqual(new(0, 100, PreviewDay: day), reader.Last);
            Assert.Contains(fixture.Name, html);
            Assert.Contains("80.00", html);
            Assert.Contains("100.00", html);
            Assert.Contains("限折", html);
            Assert.Contains("满减", html);
            Assert.Contains("购买可参与抽奖", html);
            Assert.Contains("好评度：4.2 / 5", html);
            Assert.Contains("<span class=lit>★★★★</span><span class=dim>★</span>", html);
            Assert.Contains("data-target=", html);
            Assert.Contains("data-days", html);
            Assert.Contains("?script=1", html);
            Assert.Contains("模拟数据", html);
            var script = await client.GetAsync(url + "?script=1", TestContext.CancellationToken);
            Assert.AreEqual("application/javascript", script.Content.Headers.ContentType!.MediaType);
            Assert.Contains("setInterval(tick,1000)", await script.Content.ReadAsStringAsync(TestContext.CancellationToken));
        }
        await using (var app = await StartAsync(reader))
        {
            using var client = app.GetTestClient();
            Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(url, TestContext.CancellationToken)).StatusCode);
        }
    }

    [TestMethod]
    public async Task RealHostedSharesSeparateShopsAndRejectUnpublishedBundleParts()
    {
        var connection = Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION for isolated PostgreSQL tests.");
        var prefix = "eshop_share_" + Guid.NewGuid().ToString("N")[..12];
        var platform = prefix + "_platform";
        var storage = Path.Combine(Path.GetTempPath(), prefix);
        var databases = new List<string> { platform };
        await using var master = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection) { Database = "postgres", Pooling = false }.ConnectionString);
        await master.OpenAsync(TestContext.CancellationToken);
        await master.ExecuteAsync($"CREATE DATABASE \"{platform}\"");
        try
        {
            var cs = new NpgsqlConnectionStringBuilder(connection) { Database = platform, Pooling = false }.ConnectionString;
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:platformdb"] = cs, ["ShopProvisioning:DatabasePrefix"] = prefix,
                ["ShopProvisioning:StorageRoot"] = storage, ["ShopProvisioning:PlatformBaseUrl"] = "http://platform.test",
                ["Identity:Url"] = "https://identity.test"
            });
            builder.Services.AddSingleton<PlatformAdminRepository>();
            builder.Services.AddSingleton<ShopProvisioningService>();
            builder.Services.AddSingleton<HostedShopRuntime>();
            builder.Services.AddHttpClient();
            builder.Services.AddScoped<IProductShareReader, ProductShareReader>();
            builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("public-nearby", limiter =>
            { limiter.PermitLimit = 100; limiter.Window = TimeSpan.FromMinutes(1); }));
            await PlatformDatabase.InitializeAsync(builder.Configuration, TestContext.CancellationToken);
            await using var app = builder.Build();
            app.UseRateLimiter();
            app.MapProductSharePages();
            await using var db = new NpgsqlConnection(cs);
            var first = await CreateShop("分享店甲");
            var second = await CreateShop("分享店乙");
            var a = await app.Services.GetRequiredService<HostedShopRuntime>().OpenAsync(first, TestContext.CancellationToken);
            var b = await app.Services.GetRequiredService<HostedShopRuntime>().OpenAsync(second, TestContext.CancellationToken);
            var productA = await a.CreateItemAsync(new() { Name = "甲店商品", Price = 12, Published = true }, TestContext.CancellationToken);
            var productB = await b.CreateItemAsync(new() { Name = "乙店商品", Price = 24, Published = true }, TestContext.CancellationToken);
            var part = await a.CreateItemAsync(new() { Name = "组合配件", Price = 5, Published = true }, TestContext.CancellationToken);
            Assert.AreEqual(productA!.Id, productB!.Id);
            var bundle = await a.SaveBundleAsync(null, new ShopBundle(0, "甲店组合", 15,
                [new(productA.Id, 1), new(part!.Id, 2)]), TestContext.CancellationToken);
            await app.StartAsync(TestContext.CancellationToken);
            using var client = app.GetTestClient();
            var routeA = $"/share/shops/{first}/products/{productA.Id}";
            var routeB = $"/share/shops/{second}/products/{productB.Id}";
            var htmlA = WebUtility.HtmlDecode(await client.GetStringAsync(routeA, TestContext.CancellationToken));
            var htmlB = WebUtility.HtmlDecode(await client.GetStringAsync(routeB, TestContext.CancellationToken));
            Assert.Contains("甲店商品", htmlA);
            Assert.IsFalse(htmlA.Contains("乙店商品"));
            Assert.Contains("乙店商品", htmlB);
            var bundleUrl = $"/share/shops/{first}/bundles/{bundle!.Id}";
            Assert.Contains("组合配件 × 2", WebUtility.HtmlDecode(await client.GetStringAsync(bundleUrl, TestContext.CancellationToken)));
            await using (var catalog = new NpgsqlConnection(a.ConnectionString))
                await catalog.ExecuteAsync("UPDATE dbo.product SET published=false WHERE id=@id", new { id = part.Id });
            Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(bundleUrl, TestContext.CancellationToken)).StatusCode);
            var hidden = $"/share/shops/{first}/products/{part.Id}";
            Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(hidden, TestContext.CancellationToken)).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(hidden + "?image=1", TestContext.CancellationToken)).StatusCode);
            await db.ExecuteAsync("UPDATE dbo.shop SET isdisabled=true WHERE id=@first", new { first });
            Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(routeA, TestContext.CancellationToken)).StatusCode);

            async Task<int> CreateShop(string name)
            {
                var owner = await db.ExecuteScalarAsync<int>("""
                    INSERT INTO dbo.person(PersonGuid,Username,PasswordFormatId,IsTaxExempt,Active,Deleted,Star,IsSystemAccount,CreatedOnUtc,LastActivityDateUtc)
                    VALUES(gen_random_uuid(),'share-test',0,false,true,false,0,false,now(),now()) RETURNING id
                    """);
                await db.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT @owner,id FROM dbo.CustomerRole WHERE SystemName='ShopAdministrators'", new { owner });
                var id = await db.ExecuteScalarAsync<int>("""
                    INSERT INTO dbo.shop(Name,State,OwnerId,ShopCategoryId,StorageId,Url,SslEnabled,AddressId,ShopInstanceKey)
                    VALUES (@name,1,@owner,1,1,@url,false,1,gen_random_uuid()) RETURNING id
                    """, new { name, owner, url = Guid.NewGuid().ToString("N") });
                databases.Add(ShopProvisioningService.DatabaseName(builder.Configuration, id));
                await app.Services.GetRequiredService<ShopProvisioningService>().InitializeAsync(id, TestContext.CancellationToken);
                return id;
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            foreach (var database in databases.AsEnumerable().Reverse())
                if (database.StartsWith(prefix + "_", StringComparison.Ordinal)) await master.ExecuteAsync($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
            var fullStorage = Path.GetFullPath(storage);
            if (fullStorage.StartsWith(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(fullStorage)) Directory.Delete(fullStorage, true);
        }
    }

    [TestMethod]
    public async Task AnonymousBrowserPageKeepsShopIdentityAndEncodesMerchantText()
    {
        var reader = new Reader();
        await using var app = await StartAsync(reader);
        using var client = app.GetTestClient();
        var response = await client.GetAsync("/share/shops/21/products/7", TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(new(21, 7), reader.Last);
        var html = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.Contains("&lt;script&gt;", html);
        Assert.IsFalse(html.Contains("<script>"));
        Assert.Contains("?image=1", html);
        Assert.AreEqual("no-store", response.Headers.CacheControl!.ToString());
        await client.GetAsync("/share/shops/22/products/7", TestContext.CancellationToken);
        Assert.AreEqual(new(22, 7), reader.Last);
        await client.GetAsync("/share/shops/22/bundles/90", TestContext.CancellationToken);
        Assert.AreEqual(new(22, 90, true), reader.Last);
        var invalid = await client.GetAsync("/share/shops/0/products/7", TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.NotFound, invalid.StatusCode);
        Assert.AreEqual(new(22, 90, true), reader.Last);
    }

    [TestMethod]
    public async Task UnpublishedOrUnavailableProductsCannotExposeImages()
    {
        var reader = new Reader { Available = false };
        await using var app = await StartAsync(reader);
        using var client = app.GetTestClient();
        var response = await client.GetAsync("/share/shops/21/products/7?image=1", TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.AreEqual(0, reader.ImageReads);
        reader.Available = true;
        response = await client.GetAsync("/share/shops/21/products/7?image=1", TestContext.CancellationToken);
        Assert.AreEqual("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.AreEqual(1, reader.ImageReads);
    }

    private static async Task<WebApplication> StartAsync(Reader reader, bool development = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = development ? "Development" : "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IProductShareReader>(reader);
        builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("public-nearby", limiter =>
        { limiter.PermitLimit = 100; limiter.Window = TimeSpan.FromMinutes(1); }));
        var app = builder.Build();
        app.UseRateLimiter();
        app.MapProductSharePages();
        await app.StartAsync();
        return app;
    }

    private sealed class Reader : IProductShareReader
    {
        internal ProductShareTarget? Last;
        internal bool Available = true;
        internal int ImageReads;
        internal ProductShareDocument? Document;
        public Task<ProductShareDocument?> ReadAsync(ProductShareTarget target, CancellationToken ct)
        {
            Last = target;
            return Task.FromResult<ProductShareDocument?>(Available ? Document ?? new("<script>商品</script>", "<img onerror=bad>",
                10, "CNY", "店铺", [], true) : null);
        }
        public Task<ProductShareImage?> ReadImageAsync(ProductShareTarget target, CancellationToken ct)
        {
            ImageReads++;
            return Task.FromResult<ProductShareImage?>(new([1, 2, 3], "image/png"));
        }
    }
}
