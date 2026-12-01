using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Dapper;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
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
public sealed class FeaturedProductTests
{
    [TestMethod]
    public async Task EndpointFiltersRanksCapsAndCachesPerShop()
    {
        var connection = Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION to isolated PostgreSQL.");
        var prefix = "eshop_b6a_" + Guid.NewGuid().ToString("N")[..16];
        var storageBase = Environment.GetEnvironmentVariable("ESHOP_B6A_TEST_STORAGE") ?? Path.GetTempPath();
        var storage = Path.Combine(storageBase, prefix);
        var platform = prefix + "_platform";
        var databases = new List<string> { platform };

        await using var master = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection)
        { Database = "postgres", Pooling = false, CommandTimeout = 90 }.ConnectionString);
        await master.OpenAsync();
        await master.ExecuteAsync($"""CREATE DATABASE "{platform}" """);
        try
        {
            var cs = new NpgsqlConnectionStringBuilder(connection) { Database = platform, Pooling = false };
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:platformdb"] = cs.ConnectionString,
                ["ShopProvisioning:DatabasePrefix"] = prefix,
                ["ShopProvisioning:StorageRoot"] = storage,
                ["ShopProvisioning:PlatformBaseUrl"] = "http://platform.test",
                ["Identity:Url"] = "https://identity.test"
            });
            builder.Services.AddSingleton<PlatformAdminRepository>();
            builder.Services.AddSingleton<ShopProvisioningService>();
            builder.Services.AddSingleton<HostedShopRuntime>();
            builder.Services.AddSingleton<FeaturedProductCache>();
            builder.Services.AddHttpClient("PlatformMessageAccess")
                .ConfigurePrimaryHttpMessageHandler(() => new AuthorizedSession());
            builder.Services.AddAuthentication("test")
                .AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => { });
            builder.Services.AddAuthorizationBuilder().AddPolicy("ShopApplicant", policy => policy.RequireRole("Registered"));
            await PlatformDatabase.InitializeAsync(builder.Configuration, CancellationToken.None);
            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapFeaturedProducts();

            await using var db = new NpgsqlConnection(cs.ConnectionString);
            var shop = await CreateShop("B6a fixtures");
            var empty = await CreateShop("B6a empty");

            await using (var catalog = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(cs.ConnectionString)
                { Database = ShopProvisioningService.DatabaseName(builder.Configuration, shop) }.ConnectionString))
            {
                await catalog.OpenAsync();
                var fixtureProducts = new (string Name, bool Published, bool Deleted, bool TracksStock, bool Image, string Tag, int Age)[]
                {
                    ("推荐商品", true, false, false, true, "推荐", 10),
                    ("热销商品", true, false, false, true, "", 9),
                    ("最新商品", true, false, false, true, "", 0),
                    ("商品四", true, false, false, true, "", 3),
                    ("商品五", true, false, false, true, "", 4),
                    ("商品六", true, false, false, true, "", 5),
                    ("商品七", true, false, false, true, "", 6),
                    ("无图", true, false, false, false, "推荐", 0),
                    ("未发布", false, false, false, true, "推荐", 0),
                    ("已删除", true, true, false, true, "推荐", 0),
                    ("缺货", true, false, true, true, "推荐", 0)
                };
                foreach (var product in fixtureProducts)
                {
                    var args = new { product.Name, product.Published, product.Deleted, product.TracksStock, product.Age,
                        Tags = product.Tag.Length == 0 ? Array.Empty<string>() : new[] { product.Tag } };
                    var key = await catalog.ExecuteScalarAsync<Guid>("""
                        INSERT INTO dbo.product(name,price,published,deleted,trackinventory,tags,updatedonutc)
                        VALUES(@Name,12.50,@Published,@Deleted,@TracksStock,@Tags,now()-@Age*interval '1 hour')
                        RETURNING productkey
                        """, args);
                    if (product.Image)
                    {
                        var objectKey = key.ToString("N") + ".png";
                        await catalog.ExecuteAsync("""
                            INSERT INTO dbo.ImageAsset(OwnerType,OwnerKey,StorageProvider,BucketName,ObjectKey,MimeType,Variant,IsPrimary)
                            VALUES('Product',@key,'Local','shop-media',@objectKey,'image/png','catalog',true)
                            """, new { key, objectKey });
                        var folder = Path.Combine(storage, shop.ToString(System.Globalization.CultureInfo.InvariantCulture), "shop-media");
                        Directory.CreateDirectory(folder);
                        await File.WriteAllBytesAsync(Path.Combine(folder, objectKey), Convert.FromBase64String(
                            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aK2YAAAAASUVORK5CYII="));
                    }
                    if (product.Name == "热销商品")
                        await catalog.ExecuteAsync("""
                            WITH paid AS (
                                INSERT INTO dbo.shoporder(platformordergroupkey,platformshoporderkey,ordernumber,currencycode,
                                    subtotal,payableamount,orderstatus,paymentstatus)
                                VALUES(gen_random_uuid(),gen_random_uuid(),'B6A01','CNY',125,125,2,1) RETURNING id
                            )
                            INSERT INTO dbo.shoporderitem(shoporderid,productid,productkey,productname,unitprice,quantity,linetotal)
                            SELECT paid.id,p.id,p.productkey,p.name,p.price,10,125 FROM paid,dbo.product p WHERE p.productkey=@key
                            """, new { key });
                }
            }

            await app.StartAsync();
            using var client = app.GetTestClient();
            var route = $"/api/shops/{shop}/featured-products";
            using var anonymous = await client.GetAsync(route);
            Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", "registered");
            using var invalidLimit = await client.GetAsync(route + "?limit=0");
            Assert.AreEqual(HttpStatusCode.BadRequest, invalidLimit.StatusCode);
            var result = await client.GetFromJsonAsync<StoreFeaturedProduct[]>(route + "?limit=99");
            Assert.IsNotNull(result);
            Assert.HasCount(6, result);
            CollectionAssert.AreEqual(new[] { "推荐商品", "热销商品", "最新商品", "商品四", "商品五", "商品六" },
                result.Select(x => x.Name).ToArray());
            Assert.AreEqual(12.50m, result[0].Price);
            Assert.AreEqual("CNY", result[0].Currency);
            Assert.AreEqual($"/platform-admin-api/api/hosted-shops/{shop}/api/catalog/items/{result[0].Id}/pic", result[0].ImageUrl);
            Assert.HasCount(0, (await client.GetFromJsonAsync<StoreFeaturedProduct[]>($"/api/shops/{empty}/featured-products"))!);
            await using (var catalog = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(cs.ConnectionString)
                { Database = ShopProvisioningService.DatabaseName(builder.Configuration, shop) }.ConnectionString))
                await catalog.ExecuteAsync("UPDATE dbo.product SET price=99");
            var limited = await client.GetFromJsonAsync<StoreFeaturedProduct[]>(route + "?limit=1");
            Assert.HasCount(1, limited!);
            Assert.AreEqual(12.50m, limited![0].Price);
            await db.ExecuteAsync("UPDATE dbo.shop SET isdisabled=true WHERE id=@shop", new { shop });
            using var disabled = await client.GetAsync(route);
            Assert.AreEqual(HttpStatusCode.NotFound, disabled.StatusCode);
            Console.WriteLine("Featured products: authenticated 200; six cap, recommendation/paid sales/update ordering, product image, empty shop, 60-second cache and disabled shop checked.");

            async Task<int> CreateShop(string name)
            {
                var owner = await db.ExecuteScalarAsync<int>("""
                    INSERT INTO dbo.person(PersonGuid,Username,PasswordFormatId,IsTaxExempt,Active,Deleted,Star,
                        IsSystemAccount,CreatedOnUtc,LastActivityDateUtc)
                    VALUES(gen_random_uuid(),'b6a-test',0,false,true,false,0,false,now(),now()) RETURNING id
                    """);
                await db.ExecuteAsync("""
                    INSERT INTO dbo.PersonRoles SELECT @owner,id FROM dbo.CustomerRole WHERE SystemName='ShopAdministrators'
                    """, new { owner });
                var id = await db.ExecuteScalarAsync<int>("""
                    INSERT INTO dbo.shop(Name,State,OwnerId,ShopCategoryId,StorageId,Url,SslEnabled,AddressId,ShopInstanceKey)
                    VALUES (@name,1,@owner,1,1,@url,false,1,gen_random_uuid()) RETURNING id
                    """, new { name, owner, url = Guid.NewGuid().ToString("N") });
                databases.Add(ShopProvisioningService.DatabaseName(builder.Configuration, id));
                await app.Services.GetRequiredService<ShopProvisioningService>().InitializeAsync(id, CancellationToken.None);
                Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT DatabaseProvisioningStatus FROM dbo.Shop WHERE id=@id", new { id }));
                return id;
            }
        }
        finally
        {
            foreach (var database in databases)
                await master.ExecuteAsync($"""DROP DATABASE IF EXISTS "{database}" WITH (FORCE)""");
            if (Directory.Exists(storage)) Directory.Delete(storage, recursive: true);
        }
    }

    private sealed class AuthorizedSession : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    }

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers.Authorization != "Bearer registered") return Task.FromResult(AuthenticateResult.NoResult());
            ClaimsIdentity identity = new([new Claim("sub","reader"), new Claim(ClaimTypes.Role,"Registered")], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
