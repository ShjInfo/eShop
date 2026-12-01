using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using eShop.SelfHosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    private static async Task<(ShopApplicationSummary App,string Subject)> ApprovedSelfAsync()
    {
        var subject="self-host-test-"+Guid.NewGuid();
        var app=await Repository.SubmitApplicationAsync(subject,Submit() with{HostingMode="self"},CancellationToken.None);
        var owner=await OwnerAsync();
        var registered=await Repository.ReviewApplicationAsync(app.Id,Guid.NewGuid(),new(Shop(owner),"通过"),true,CancellationToken.None);
        await Repository.CompleteApplicationAuthorizationAsync(app.Id,CancellationToken.None);
        return(registered with{Status=2},subject);
    }
    [TestMethod]
    public async Task CommonPackageIsCachedPublicAndOnlyShopConfigurationRotatesCredentials()
    {
        var (a,subject)=await ApprovedSelfAsync();
        var root=Path.Combine(Path.GetTempPath(),"eshop-install-assets-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            foreach(var assetPath in new[]{"runtime/ShopHost.Runtime.exe","agent/ShopHost.Agent.exe","Install.ps1","postgres/bin/initdb.exe","postgres/bin/pg_ctl.exe","postgres/bin/postgres.exe","postgres/bin/pg_dump.exe","postgres/bin/pg_restore.exe","postgres/VERSION","postgres/vc_redist.x64.exe","postgres/server_license.txt"})
            {Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root,assetPath))!);await File.WriteAllTextAsync(Path.Combine(root,assetPath),"test asset");}
            await File.WriteAllTextAsync(Path.Combine(root,"runtime/appsettings.json"),"private-platform-connection");
            await File.WriteAllTextAsync(Path.Combine(root,"installation.json"),"private-old-shop-key");
            var settings=new Dictionary<string,string?>{["SelfHosting:BundleRoot"]=root,["SelfHosting:PackageCacheRoot"]=Path.Combine(root,"cache"),["SelfHosting:PublicUrl"]="https://platform.example.com",["SelfHosting:IdentityUrl"]="https://platform.example.com/identity",["Identity:Url"]="https://localhost:5243"};
            await using var app=await TestAppAsync(selfHostingSettings:settings);using var client=app.GetTestClient();
            var common=(await client.GetFromJsonAsync<InstallationRelease>("/api/shop-installation/releases/current"))!;
            var binary=$"/api/shop-installation/releases/{common.Id}/package";
            using var response=await client.GetAsync(binary);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);Assert.IsTrue(response.Headers.CacheControl?.Public==true);
            Assert.Contains("immutable",response.Headers.CacheControl!.ToString());
            var etag=response.Headers.ETag;
            var bytes=await response.Content.ReadAsByteArrayAsync();
            Assert.AreEqual(common.Length,bytes.LongLength);
            Assert.AreEqual(common.Sha256,Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            using(var zip=new ZipArchive(new MemoryStream(bytes)))
            {
                Assert.IsNotNull(zip.GetEntry("runtime/ShopHost.Runtime.exe"));Assert.IsNotNull(zip.GetEntry("package.json"));
                Assert.IsNull(zip.GetEntry("installation.json"));Assert.IsNull(zip.GetEntry("runtime/appsettings.json"));
            }
            var cacheFile=Path.Combine(root,"cache",common.Id+".zip");var stamp=File.GetLastWriteTimeUtc(cacheFile);
            var recreated=new SelfHostedPackage(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),Repository,new SelfHostedProxy(Repository));
            Assert.AreEqual(common,await recreated.GetCurrentAsync(CancellationToken.None));Assert.AreEqual(stamp,File.GetLastWriteTimeUtc(cacheFile));
            using(var conditional=new HttpRequestMessage(HttpMethod.Get,binary))
            {conditional.Headers.IfNoneMatch.Add(etag!);Assert.AreEqual(HttpStatusCode.NotModified,(await client.SendAsync(conditional)).StatusCode);}
            using(var range=new HttpRequestMessage(HttpMethod.Get,binary))
            {range.Headers.Range=new(0,15);using var partial=await client.SendAsync(range);Assert.AreEqual(HttpStatusCode.PartialContent,partial.StatusCode);Assert.AreEqual(16,(await partial.Content.ReadAsByteArrayAsync()).Length);}

            var path=$"/api/shop-applications/{a.Id}/installation-config";
            Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.PostAsync(path,null)).StatusCode);
            client.DefaultRequestHeaders.Add("X-Test-User","registered");client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
            client.DefaultRequestHeaders.Add("X-Test-Subject","another-owner");
            Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PostAsync(path,null)).StatusCode);
            client.DefaultRequestHeaders.Remove("X-Test-Subject");client.DefaultRequestHeaders.Add("X-Test-Subject",subject);
            using var config=await client.PostAsync(path,null);Assert.AreEqual(HttpStatusCode.OK,config.StatusCode);
            Assert.IsTrue(config.Headers.CacheControl?.NoStore==true);
            var configuration=await config.Content.ReadAsByteArrayAsync();Assert.IsLessThan(4096,configuration.Length);
            var manifest=JsonSerializer.Deserialize<InstallManifest>(configuration)!;
            Assert.AreEqual(a.ShopId,manifest.ShopId);Assert.AreEqual(common.Id,manifest.PackageId);
            Assert.AreEqual("https://platform.example.com",manifest.PlatformUrl);
            Assert.AreEqual("https://platform.example.com/identity",manifest.IdentityUrl);
            Assert.IsTrue(await Repository.ValidateAgentAsync(manifest.ShopId,manifest.Generation,manifest.AgentKey,CancellationToken.None));
            Assert.DoesNotContain(manifest.AgentKey,Encoding.UTF8.GetString(bytes));
            await client.GetAsync(binary);
            Assert.AreEqual(manifest.Generation,(await Repository.GetDeploymentAsync(manifest.ShopId,CancellationToken.None))!.Generation);
            Assert.AreEqual(common,(await client.GetFromJsonAsync<InstallationRelease>("/api/shop-installation/releases/current"))!);
            Assert.AreEqual(stamp,File.GetLastWriteTimeUtc(cacheFile));
            using var next=await client.PostAsync(path,null);Assert.AreEqual(HttpStatusCode.OK,next.StatusCode);
            Assert.IsFalse(await Repository.ValidateAgentAsync(manifest.ShopId,manifest.Generation,manifest.AgentKey,CancellationToken.None));
            var current=await client.GetStringAsync("/api/shop-applications");Assert.DoesNotContain("AgentKey",current);

            var corrupted=(byte[])bytes.Clone();corrupted[0]^=255;await File.WriteAllBytesAsync(cacheFile,corrupted);
            Assert.AreEqual(common,(await client.GetFromJsonAsync<InstallationRelease>("/api/shop-installation/releases/current"))!);
            CollectionAssert.AreEqual(bytes,await File.ReadAllBytesAsync(cacheFile));
            await File.WriteAllTextAsync(Path.Combine(root,"README.txt"),"updated common release");
            var updated=(await client.GetFromJsonAsync<InstallationRelease>("/api/shop-installation/releases/current"))!;
            Assert.AreNotEqual(common.Id,updated.Id);
            Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync(binary)).StatusCode);
        }
        finally{if(Path.GetFullPath(root).StartsWith(Path.Combine(Path.GetTempPath(),"eshop-install-assets-"),StringComparison.OrdinalIgnoreCase))Directory.Delete(root,true);}
    }
    [TestMethod]
    public async Task ProxyVerifiesShopIdentityThenForwardsRequestsWithoutUsingExternalAddress()
    {
        var (a,_)=await ApprovedSelfAsync();var id=a.ShopId!.Value;
        var generation=Guid.NewGuid();var key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await Repository.IssueInstallationAsync(id,generation,key,CancellationToken.None);
        await Repository.SetDeploymentAsync(id,generation,"Initialized",null,CancellationToken.None);
        var proxy=new SelfHostedProxy(Repository);
        var health=await proxy.PollAsync(id,generation,CancellationToken.None);
        Assert.AreEqual("/api/shop",health!.Path);
        var shopKey=await Repository.GetShopInstanceKeyAsync(id,CancellationToken.None);
        await proxy.CompleteAsync(id,generation,new(health.Id,200,"application/json",JsonSerializer.SerializeToUtf8Bytes(new{globalShopId=id,shopInstanceKey=shopKey})),CancellationToken.None);
        Assert.IsTrue((await Repository.GetDeploymentAsync(id,CancellationToken.None))!.IsOnline);
        var request=new AgentJob(Guid.NewGuid(),"GET","/api/catalog/items?pageIndex=0","Bearer owner-token",null,[]);
        var forward=proxy.ForwardAsync(id,request,CancellationToken.None);
        var received=await proxy.PollAsync(id,generation,CancellationToken.None);
        Assert.AreEqual(request.Id,received!.Id);Assert.AreEqual("Bearer owner-token",received.Authorization);
        await proxy.CompleteAsync(id,generation,new(received.Id,404,"application/json",Encoding.UTF8.GetBytes("{}")),CancellationToken.None);
        Assert.AreEqual(404,(await forward).Status);
        var row=(await Repository.GetApplicationsAsync(null,CancellationToken.None)).Single(x=>x.Id==a.Id);
        Assert.IsTrue(row.Deployment!.IsOnline);
    }
    [TestMethod]
    public async Task InvalidIdentityCannotClaimOnlineAndCredentialsRespectDisableAndRotation()
    {
        var (a,_)=await ApprovedSelfAsync();var id=a.ShopId!.Value;var generation=Guid.NewGuid();var key=new string('a',64);
        await Repository.IssueInstallationAsync(id,generation,key,CancellationToken.None);
        Assert.IsFalse(await Repository.ValidateAgentAsync(id,generation,new string('b',64),CancellationToken.None));
        Assert.IsFalse(await Repository.ValidateAgentAsync(id+1000,generation,key,CancellationToken.None));
        await Repository.SetDeploymentAsync(id,generation,"Initialized",null,CancellationToken.None);
        var proxy=new SelfHostedProxy(Repository);var job=await proxy.PollAsync(id,generation,CancellationToken.None);
        await proxy.CompleteAsync(id,generation,new(job!.Id,200,"application/json",Encoding.UTF8.GetBytes("{\"globalShopId\":999,\"shopInstanceKey\":\""+Guid.NewGuid()+"\"}")),CancellationToken.None);
        Assert.AreEqual("Failed",(await Repository.GetDeploymentAsync(id,CancellationToken.None))!.Stage);
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.Shop SET IsDisabled=true WHERE Id=@id",new{id});
        Assert.IsFalse(await Repository.ValidateAgentAsync(id,generation,key,CancellationToken.None));
        Assert.IsFalse(new DeploymentStatus("Online",DateTime.UtcNow.AddMinutes(-5),null,generation).IsOnline);
    }
    [TestMethod]
    public void ProxyRejectsArbitraryDestinationsAndTraversal()
    {
        foreach(var path in new[]{"https://example.com","//example.com","/api/catalog/../admin","/api/catalog/%2e%2e/secret","/api/catalog/%5csecret","/api/identity/account","/health"})
            Assert.IsFalse(SelfHostedProxy.AllowedPath(path),path);
        Assert.IsTrue(SelfHostedProxy.AllowedPath("/api/catalog/items/1"));
    }
    [TestMethod]
    public async Task HttpProxyPreservesUpstreamErrorStatusAndRequiresLogin()
    {
        var (a,_)=await ApprovedSelfAsync();var id=a.ShopId!.Value;var generation=Guid.NewGuid();var key=new string('c',64);
        await Repository.IssueInstallationAsync(id,generation,key,CancellationToken.None);
        await Repository.SetDeploymentAsync(id,generation,"Initialized",null,CancellationToken.None);
        await using var app=await TestAppAsync();using var agent=app.GetTestClient();agent.DefaultRequestHeaders.Add("X-Shop-Agent-Key",key);
        var agentPath=$"/api/self-hosting/{id}/{generation}";
        var health=(await agent.PostAsync(agentPath+"/poll",null)).Content;
        var job=await health.ReadFromJsonAsync<AgentJob>();
        var instance=await Repository.GetShopInstanceKeyAsync(id,CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.NoContent,(await agent.PostAsJsonAsync(agentPath+"/complete",new AgentReply(job!.Id,200,"application/json",JsonSerializer.SerializeToUtf8Bytes(new{globalShopId=id,shopInstanceKey=instance})))).StatusCode);
        using var customer=app.GetTestClient();
        var route=$"/api/self-hosted/shops/{id}/proxy/api/catalog/items";
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await customer.GetAsync(route)).StatusCode);
        customer.DefaultRequestHeaders.Add("X-Test-User","registered");
        var forward=customer.GetAsync(route);
        var next=(await agent.PostAsync(agentPath+"/poll",null)).Content;
        var received=(await next.ReadFromJsonAsync<AgentJob>())!;
        // Periodic identity verification may be queued before the customer request.
        if(received.Path=="/api/shop")
        {
            await agent.PostAsJsonAsync(agentPath+"/complete",new AgentReply(received.Id,200,"application/json",JsonSerializer.SerializeToUtf8Bytes(new{globalShopId=id,shopInstanceKey=instance})));
            received=(await (await agent.PostAsync(agentPath+"/poll",null)).Content.ReadFromJsonAsync<AgentJob>())!;
        }
        Assert.AreEqual("/api/catalog/items",received.Path);
        await agent.PostAsJsonAsync(agentPath+"/complete",new AgentReply(received.Id,404,"application/json",Encoding.UTF8.GetBytes("{\"detail\":\"missing\"}")));
        using var response=await forward;Assert.AreEqual(HttpStatusCode.NotFound,response.StatusCode);
        Assert.Contains("missing",await response.Content.ReadAsStringAsync());
    }
    [TestMethod]
    public async Task AgentCannotReportOnlineWithoutPlatformVerification()
    {
        var (a,_)=await ApprovedSelfAsync();var id=a.ShopId!.Value;var generation=Guid.NewGuid();var key=new string('f',64);
        await Repository.IssueInstallationAsync(id,generation,key,CancellationToken.None);
        await using var app=await TestAppAsync();using var client=app.GetTestClient();
        var path=$"/api/self-hosting/{id}/{generation}/report";
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.PostAsJsonAsync(path,new AgentReport("Online"))).StatusCode);
        client.DefaultRequestHeaders.Add("X-Shop-Agent-Key",key);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.PostAsJsonAsync(path,new AgentReport("Online"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent,(await client.PostAsJsonAsync(path,new AgentReport("Installing"))).StatusCode);
        Assert.AreEqual("Installing",(await Repository.GetDeploymentAsync(id,CancellationToken.None))!.Stage);
    }
}
