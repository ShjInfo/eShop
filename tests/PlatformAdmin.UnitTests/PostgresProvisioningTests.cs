extern alias HostedShopAdmin;
using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using HostedShop = HostedShopAdmin::eShop.Shop.API;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task HostedShopInitializesInPostgresAndRetryPreservesBusinessData()
    {
        var application=await Repository.SubmitApplicationAsync("hosted-pg-"+Guid.NewGuid(),Submit(),CancellationToken.None);
        var approved=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(await OwnerAsync()),"通过"),true,CancellationToken.None);
        var id=approved.ShopId!.Value;
        await using(var platform=new NpgsqlConnection(ConnectionString))
            await platform.ExecuteAsync("UPDATE dbo.ShopApplication SET Status=2,Latitude=NULL,Longitude=NULL WHERE Id=@Id",new{application.Id});
        var prefix="eshop_hosted_test_"+Guid.NewGuid().ToString("N")[..8];
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["ConnectionStrings:platformdb"]=ConnectionString,["ShopProvisioning:DatabasePrefix"]=prefix,
            ["ShopProvisioning:PlatformBaseUrl"]="https://platform.test",["Identity:Url"]="https://identity.test"
        }).Build();
        var name=ShopProvisioningService.DatabaseName(config,id);
        var service=new ShopProvisioningService(config,Repository,NullLogger<ShopProvisioningService>.Instance);
        try
        {
            var invalidConfig=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
                {["ConnectionStrings:platformdb"]=ConnectionString}).Build();
            var invalid=new ShopProvisioningService(invalidConfig,Repository,NullLogger<ShopProvisioningService>.Instance);
            var rejected=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>invalid.StartAsync(id,CancellationToken.None));
            Assert.AreEqual(503,rejected.StatusCode);
            await service.InitializeAsync(id,CancellationToken.None);
            Assert.AreEqual((byte)2,(await Repository.GetShopAsync(id,CancellationToken.None))!.DatabaseProvisioningStatus);
            await using(var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable()))
            {
                using var client=app.GetTestClient();
                var url=$"/api/hosted-shops/{id}";
                Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync(url+"/health")).StatusCode);
                client.DefaultRequestHeaders.Add("X-Test-User","customer");
                client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
                Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync(url+"/health")).StatusCode);
                Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync(url+"/api/catalog/items")).StatusCode);
                Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync(url+"/api/catalog/items?includeUnpublished=true")).StatusCode);
                Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync(url+"/api/catalog/items",new{Name="禁止越权",Price=1})).StatusCode);
                client.DefaultRequestHeaders.Remove("X-Test-User");
                client.DefaultRequestHeaders.Add("X-Test-User","shop-owner");
                client.DefaultRequestHeaders.Add("X-Test-Person",approved.OwnerGlobalPersonId.ToString());
                var created=await client.PostAsJsonAsync(url+"/api/catalog/items",new{Name="路由新增商品",Price=2,Published=true});
                Assert.AreEqual(HttpStatusCode.OK,created.StatusCode);
                using var document=System.Text.Json.JsonDocument.Parse(await created.Content.ReadAsStringAsync());
                var productId=document.RootElement.GetProperty("id").GetInt32();
                var owned=await client.GetFromJsonAsync<List<ShopDirectoryEntry>>("/api/shops/directory?owned=true");
                var directoryEntry = owned!.Single(s => s.Id == id && s.CanManage);
                Assert.IsNull(directoryEntry.Latitude);
                Assert.IsNull(directoryEntry.Longitude);
                Assert.IsTrue(directoryEntry.IsOpen);
                Assert.AreEqual(3000, directoryEntry.DeliveryRadiusMeters);
                Assert.IsFalse(directoryEntry.SupportsPickup);
                Assert.IsNull(directoryEntry.Rating);
                Assert.IsNull(directoryEntry.CoverImageUrl);
                var coverBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a7QAAAABJRU5ErkJggg==");
                await using (var coverDb = new NpgsqlConnection(ConnectionString))
                    await coverDb.ExecuteAsync("""
                        INSERT INTO dbo.ShopApplicationImage(ApplicationId,Kind,FileName,Content,ContentHash)
                        VALUES(@applicationId,'storefront','cover.png',@coverBytes,@hash)
                        """, new { applicationId = application.Id, coverBytes, hash = System.Security.Cryptography.SHA256.HashData(coverBytes) });
                var platformConfig = new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string,string?> { ["ConnectionStrings:platformdb"] = ConnectionString }).Build();
                await using (var stateDb = new NpgsqlConnection(ConnectionString))
                {
                    await stateDb.ExecuteAsync("UPDATE dbo.ShopApplication SET Status=1 WHERE Id=@Id",new{application.Id});
                    await PlatformDatabase.InitializeAsync(platformConfig, CancellationToken.None);
                    Assert.IsNull(await stateDb.ExecuteScalarAsync<string?>("SELECT CoverImageUrl FROM dbo.Shop WHERE Id=@id",new{id}));
                    await Repository.CompleteApplicationAuthorizationAsync(application.Id,CancellationToken.None);
                    Assert.AreEqual($"/platform-admin-api/api/shops/{id}/cover",
                        await stateDb.ExecuteScalarAsync<string>("SELECT CoverImageUrl FROM dbo.Shop WHERE Id=@id",new{id}));
                    await stateDb.ExecuteAsync("UPDATE dbo.Shop SET CoverImageUrl=NULL WHERE Id=@id",new{id});
                }
                await PlatformDatabase.InitializeAsync(platformConfig, CancellationToken.None);
                await PlatformDatabase.InitializeAsync(platformConfig, CancellationToken.None);
                await using (var operatingDb = new NpgsqlConnection(ConnectionString))
                    await operatingDb.ExecuteAsync("""
                        UPDATE dbo.Shop SET IsOpen=false,DeliveryRadiusMeters=1500,SupportsPickup=true WHERE Id=@id
                        """, new { id });
                await using (var locationDb = new NpgsqlConnection(ConnectionString))
                    await locationDb.ExecuteAsync("""
                        UPDATE dbo.ShopApplication SET Latitude=31.2304,Longitude=121.4737 WHERE ShopId=@id
                        """, new { id });
                var located = (await client.GetFromJsonAsync<List<ShopDirectoryEntry>>("/api/shops/directory?owned=true"))!
                    .Single(s => s.Id == id);
                Assert.AreEqual(31.2304, located.Latitude);
                Assert.AreEqual(121.4737, located.Longitude);
                Assert.IsFalse(located.IsOpen);
                Assert.AreEqual(1500, located.DeliveryRadiusMeters);
                Assert.IsTrue(located.SupportsPickup);
                Assert.IsNull(located.Rating);
                Assert.AreEqual($"/platform-admin-api/api/shops/{id}/cover", located.CoverImageUrl);
                using (var anonymous = app.GetTestClient())
                using (var cover = await anonymous.GetAsync($"/api/shops/{id}/cover"))
                {
                    Assert.AreEqual(HttpStatusCode.OK, cover.StatusCode);
                    Assert.AreEqual("image/png", cover.Content.Headers.ContentType!.MediaType);
                    CollectionAssert.AreEqual(coverBytes, await cover.Content.ReadAsByteArrayAsync());
                }
                using var picture=new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a7QAAAABJRU5ErkJggg=="));
                picture.Headers.ContentType=new("image/png");
                using var upload=new HttpRequestMessage(HttpMethod.Put,url+$"/api/catalog/items/{productId}/pic"){Content=picture};
                upload.Headers.Add("X-Image-Variant","catalog");
                Assert.AreEqual(HttpStatusCode.OK,(await client.SendAsync(upload)).StatusCode);
                Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync(url+$"/api/catalog/items/{productId}/pic")).StatusCode);
                Assert.AreEqual(HttpStatusCode.OK,(await client.PutAsJsonAsync(url+$"/api/catalog/items/{productId}",new{Name="已下架商品",Price=2,Published=false})).StatusCode);
                client.DefaultRequestHeaders.Remove("X-Test-User");client.DefaultRequestHeaders.Add("X-Test-User","customer");
                var browsable=await client.GetFromJsonAsync<List<ShopDirectoryEntry>>("/api/shops/directory");
                Assert.IsTrue(browsable!.Any(s=>s.Id==id&&!s.CanManage));
                Assert.IsFalse((await client.GetFromJsonAsync<List<ShopDirectoryEntry>>("/api/shops/directory?owned=true"))!.Any(s=>s.Id==id));
                Assert.AreEqual(HttpStatusCode.NotFound,(await client.GetAsync(url+$"/api/catalog/items/{productId}")).StatusCode);
                Assert.AreEqual(HttpStatusCode.NotFound,(await client.GetAsync(url+$"/api/catalog/items/{productId}/pic")).StatusCode);
                Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync(url+$"/api/catalog/items/{productId}?includeUnpublished=true")).StatusCode);
                var list=await client.GetStringAsync(url+"/api/catalog/items");Assert.IsFalse(list.Contains("已下架商品"));
                client.DefaultRequestHeaders.Remove("X-Test-User");client.DefaultRequestHeaders.Add("X-Test-User","shop-owner");
                Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync(url+$"/api/catalog/items/{productId}?includeUnpublished=true")).StatusCode);
                Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync(url+$"/api/catalog/items/{productId}/pic?includeUnpublished=true")).StatusCode);
                Assert.AreEqual(HttpStatusCode.NoContent,(await client.DeleteAsync(url+$"/api/catalog/items/{productId}")).StatusCode);
                Assert.AreEqual(HttpStatusCode.NotFound,(await client.GetAsync(url+$"/api/catalog/items/{productId}?includeUnpublished=true")).StatusCode);
                client.DefaultRequestHeaders.Remove("X-Test-Person");
                client.DefaultRequestHeaders.Add("X-Test-Person",Guid.NewGuid().ToString());
                Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync(url+"/api/catalog/items",new{Name="其他店主禁止",Price=1})).StatusCode);
                await using var platform=new NpgsqlConnection(ConnectionString);
                await platform.ExecuteAsync("UPDATE dbo.Shop SET IsDisabled=true WHERE Id=@id",new{id});
                Assert.AreEqual(HttpStatusCode.Locked,(await client.GetAsync(url+"/health")).StatusCode);
                await platform.ExecuteAsync("UPDATE dbo.Shop SET IsDisabled=false WHERE Id=@id",new{id});
            }
            // A new service host reconstructs the same isolated route from the registry.
            await using(var restarted=await TestAppAsync(selfHostingSettings:config.AsEnumerable()))
            {
                using var client=restarted.GetTestClient();
                client.DefaultRequestHeaders.Add("X-Test-User","customer");
                client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
                Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync($"/api/hosted-shops/{id}/health")).StatusCode);
            }
            var runtimeConnection=new NpgsqlConnectionStringBuilder(ConnectionString){Database=name}.ConnectionString;
            await using var shop=new NpgsqlConnection(runtimeConnection);
            Assert.AreEqual(approved.OwnerGlobalPersonId,await shop.ExecuteScalarAsync<Guid>("SELECT OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1"));
            var shopKey=await shop.ExecuteScalarAsync<Guid>("SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1");
            var shopConfig=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            { ["ConnectionStrings:shopdb"]=runtimeConnection,["PlatformRegistry:Url"]="https://platform.test" }).Build();
            var factory=new RegistryFactory();
            var catalog=new HostedShop.ShopCatalogRepository(shopConfig,new TestHostEnvironment(),Options.Create(new HostedShop.ShopStorageOptions{Root=AppContext.BaseDirectory}),factory);
            Assert.IsNotNull(await catalog.GetShopAsync(CancellationToken.None));
            factory.DisabledKeys=[shopKey];
            var denied=await Assert.ThrowsExactlyAsync<BadHttpRequestException>(()=>catalog.GetShopAsync(CancellationToken.None));
            Assert.AreEqual(423,denied.StatusCode);
            factory.Unavailable=true;
            var unavailable=await Assert.ThrowsExactlyAsync<BadHttpRequestException>(()=>catalog.GetShopAsync(CancellationToken.None));
            Assert.AreEqual(503,unavailable.StatusCode);
            await shop.ExecuteAsync("INSERT INTO dbo.Product(Name,Price,Published) VALUES('保留的经营商品',12.34,true)");
            using var health=new HostedShopHealthWorker(config,Repository,service,NullLogger<HostedShopHealthWorker>.Instance);
            await shop.ExecuteAsync("UPDATE dbo.ShopInstance SET ShopInstanceKey=@wrong WHERE Id=1",new{wrong=Guid.NewGuid()});
            await health.CheckAsync(CancellationToken.None);
            Assert.AreEqual((byte)3,(await Repository.GetShopAsync(id,CancellationToken.None))!.DatabaseProvisioningStatus);
            await shop.ExecuteAsync("UPDATE dbo.ShopInstance SET ShopInstanceKey=@shopKey WHERE Id=1",new{shopKey});
            await service.InitializeAsync(id,CancellationToken.None);
            Assert.AreEqual(1,await shop.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Product WHERE Name='保留的经营商品'"));
            Assert.AreEqual(12.34m,await shop.ExecuteScalarAsync<decimal>("SELECT Price FROM dbo.Product WHERE Name='保留的经营商品'"));
            Assert.AreEqual((byte)2,(await Repository.GetShopAsync(id,CancellationToken.None))!.DatabaseProvisioningStatus);
            await using(var platform=new NpgsqlConnection(ConnectionString))
                await platform.ExecuteAsync("UPDATE dbo.Shop SET DatabaseProvisioningStatus=1 WHERE Id=@id",new{id});
            await health.CheckAsync(CancellationToken.None);
            Assert.AreEqual((byte)2,(await Repository.GetShopAsync(id,CancellationToken.None))!.DatabaseProvisioningStatus);
            Assert.AreEqual(1,await shop.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Product WHERE Name='保留的经营商品'"));
        }
        finally
        {
            Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(name,"^eshop_hosted_test_[a-f0-9]{8}_[0-9]{10}$"));
            await using var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString){Database="postgres",Pooling=false}.ConnectionString);
            await master.ExecuteAsync($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }
    private sealed class RegistryFactory:HttpMessageHandler,IHttpClientFactory
    {
        public Guid[] DisabledKeys {get;set;}=[];
        public bool Unavailable {get;set;}
        public HttpClient CreateClient(string name)=>new(this,disposeHandler:false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(Unavailable)throw new HttpRequestException("Registry unavailable");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(DisabledKeys)});
        }
    }
    private sealed class TestHostEnvironment:IWebHostEnvironment
    {
        public string ApplicationName{get;set;}="Tests";
        public string EnvironmentName{get;set;}="Test";
        public string ContentRootPath{get;set;}=AppContext.BaseDirectory;
        public string WebRootPath{get;set;}=AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();
        public IFileProvider WebRootFileProvider{get;set;}=new NullFileProvider();
    }
}
