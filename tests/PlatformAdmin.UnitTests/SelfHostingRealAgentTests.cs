extern alias PgRuntime;
using System.Diagnostics;
using System.IO.Compression;
using eShop.PlatformAdmin.API;
using System.Text.Json;
using Dapper;
using eShop.SelfHosting;
using Npgsql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using PgRepo=PgRuntime::eShop.Shop.API.ShopCatalogRepository;
using PgProduct=PgRuntime::eShop.Shop.API.ShopCatalogItem;
using PgStorage=PgRuntime::eShop.Shop.API.ShopStorageOptions;
namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    private static async Task<Process> StartToolAsync(string executable,string[] args)
    {
        var capture=!(Path.GetFileNameWithoutExtension(executable)=="pg_ctl"&&args.FirstOrDefault()=="start");
        var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=capture,RedirectStandardError=capture};
        foreach(var arg in args)start.ArgumentList.Add(arg);
        var process=Process.Start(start)!;
        await Task.Yield();return process;
    }
    private static async Task<int> RunToolAsync(string executable,params string[] args)
    {
        using var process=await StartToolAsync(executable,args);
        var output=process.StartInfo.RedirectStandardOutput?process.StandardOutput.ReadToEndAsync():Task.FromResult("");var error=process.StartInfo.RedirectStandardError?process.StandardError.ReadToEndAsync():Task.FromResult("");
        try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));}
        catch{if(!process.HasExited)process.Kill(true);throw;}
        var result=(await output)+(await error);
        Assert.AreEqual(0,process.ExitCode,result);
        return process.ExitCode;
    }
    private static void CopyTreeForTest(string source,string target)
    {
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
        {var destination=Path.Combine(target,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(destination)!);File.Copy(file,destination);}
    }
    [TestMethod]
    public async Task PublishedPostgresPackageInstallsRetainsDataAndConnectsThroughProxy()
    {
        var bundle=Environment.GetEnvironmentVariable("ESHOP_SELFHOST_BUNDLE");
        if(string.IsNullOrWhiteSpace(bundle))Assert.Inconclusive("Set ESHOP_SELFHOST_BUNDLE to the PostgreSQL Windows bundle.");
        var (application,_)=await ApprovedSelfAsync();var id=application.ShopId!.Value;
        var generation=Guid.NewGuid();var agentKey=new string('e',64);
        await Repository.IssueInstallationAsync(id,generation,agentKey,CancellationToken.None);
        await using var platform=await TestAppAsync(network:true);var platformUrl=platform.Urls.Single();
        var instance=await Repository.GetShopInstanceKeyAsync(id,CancellationToken.None);
        await using var db=new NpgsqlConnection(ConnectionString);
        var owner=await db.QuerySingleAsync<string>("SELECT Username FROM dbo.Person WHERE PersonGuid=@person",new{person=application.OwnerGlobalPersonId});
        var manifest=new InstallManifest(id,instance,"PostgreSQL verification shop",application.OwnerGlobalPersonId!.Value,owner,1,platformUrl,"https://localhost:5243",generation,agentKey);
        var root=Path.Combine(Path.GetTempPath(),"eshop-real-pg-"+Guid.NewGuid().ToString("N"));
        var package=Path.Combine(root,"package");Directory.CreateDirectory(package);
        var data=Path.Combine(root,"persistent-data");
        var manifestPath=Path.Combine(root,"shop-configuration.json");
        var configPath=Path.Combine(data,"local.json");
        Process? agent=null;
        LocalSettings? settings=null;
        try
        {
            var packageService=new SelfHostedPackage(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["SelfHosting:BundleRoot"]=bundle,["SelfHosting:PackageCacheRoot"]=Path.Combine(root,"common-cache")}).Build(),Repository,new SelfHostedProxy(Repository));
            var release=await packageService.GetCurrentAsync(CancellationToken.None);
            var common=(await packageService.FindAsync(release.Id,CancellationToken.None))!;
            ZipFile.ExtractToDirectory(common.Path,package);
            manifest=manifest with{PackageVersion=release.Version,PackageId=release.Id};
            await File.WriteAllTextAsync(manifestPath,JsonSerializer.Serialize(manifest));
            var installer=Path.Combine(package,"agent","ShopHost.Agent.exe");
            await RunToolAsync(installer,"--install",manifestPath,data);
            settings=JsonSerializer.Deserialize<LocalSettings>(await File.ReadAllTextAsync(configPath))!;
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["ConnectionStrings:shopdb"]=settings.ConnectionString}).Build();
            var repository=new PgRepo(config,platform.Environment,Options.Create(new PgStorage{Root=Path.Combine(data,"storage")}));
            await RunToolAsync(Path.Combine(settings.PostgresBin!,"pg_ctl.exe"),"start","-D",settings.PostgresData!,"-w","-l",Path.Combine(data,"postgres.log"),"-o",$"-h 127.0.0.1 -p {new NpgsqlConnectionStringBuilder(settings.ConnectionString).Port}");
            var product=await repository.CreateItemAsync(new PgProduct{Name="kept product",Price=12.5m,AvailableStock=7},CancellationToken.None);
            Assert.AreEqual("kept product",(await repository.GetItemsAsync(0,10,null,false,CancellationToken.None)).Data.Single().Name);
            product.Price=19;await repository.UpdateItemAsync(product.Id,product,CancellationToken.None);
            await repository.SaveImageAsync(product.Id,"catalog",new MemoryStream(new byte[]{137,80,78,71,13,10,26,10,0}),"image/png",CancellationToken.None);
            Assert.IsNotNull(await repository.GetImageAsync(product.Id,CancellationToken.None));
            await RunToolAsync(Path.Combine(settings.PostgresBin!,"pg_ctl.exe"),"stop","-D",settings.PostgresData!,"-m","fast","-w");

            // Reinstall from the same shop package: schema, products, image files and credentials survive.
            await RunToolAsync(installer,"--install",manifestPath,data);
            var reinstalled=JsonSerializer.Deserialize<LocalSettings>(await File.ReadAllTextAsync(configPath))!;
            Assert.AreEqual(settings.ConnectionString,reinstalled.ConnectionString);
            Assert.IsTrue(Directory.EnumerateFiles(Path.Combine(data,"backups"),"*.dump").Any());
            var executable=Path.Combine(Path.GetDirectoryName(reinstalled.RuntimeDirectory!)!,"agent","ShopHost.Agent.exe");
            agent=await StartToolAsync(executable,[configPath]);
            var stdout=agent.StandardOutput.ReadToEndAsync();var stderr=agent.StandardError.ReadToEndAsync();
            var connected=false;
            for(var i=0;i<90;i++)
            {
                if(agent.HasExited)Assert.Fail("Agent exited: "+(await stdout)+(await stderr));
                if((await Repository.GetDeploymentAsync(id,CancellationToken.None))?.IsOnline==true){connected=true;break;}
                await Task.Delay(500);
            }
            Assert.IsTrue(connected,"Published PostgreSQL shop did not complete platform identity verification.");
            Assert.AreEqual(19m,(await repository.GetItemAsync(product.Id,CancellationToken.None))!.Price);
            Assert.IsNotNull(await repository.GetImageAsync(product.Id,CancellationToken.None));
            using var client=new HttpClient{BaseAddress=new Uri(platformUrl)};client.DefaultRequestHeaders.Add("X-Test-User","registered");
            using var response=await client.GetAsync($"/api/self-hosted/shops/{id}/proxy/api/shop");response.EnsureSuccessStatusCode();
            using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            Assert.AreEqual(instance,json.RootElement.GetProperty("shopInstanceKey").GetGuid());

            await File.WriteAllTextAsync(Path.Combine(data,"stop.request"),"test stop");
            await agent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45));agent.Dispose();agent=null;
            File.Delete(Path.Combine(data,"stop.request"));
            var mismatched=manifest with{PackageId=new string('0',64)};
            await File.WriteAllTextAsync(manifestPath,JsonSerializer.Serialize(mismatched));
            using(var rejected=await StartToolAsync(installer,["--install",manifestPath,data]))
            {
                var output=rejected.StandardOutput.ReadToEndAsync();var error=rejected.StandardError.ReadToEndAsync();await rejected.WaitForExitAsync();
                Assert.AreNotEqual(0,rejected.ExitCode);Assert.Contains("does not match",(await output)+(await error));
            }
            var wrong=manifest with{OwnerGlobalPersonId=Guid.NewGuid()};
            await File.WriteAllTextAsync(manifestPath,JsonSerializer.Serialize(wrong));
            using(var rejected=await StartToolAsync(installer,["--install",manifestPath,data]))
            {
                var output=rejected.StandardOutput.ReadToEndAsync();var error=rejected.StandardError.ReadToEndAsync();
                await rejected.WaitForExitAsync();Assert.AreNotEqual(0,rejected.ExitCode);await output;await error;
            }
            Assert.AreEqual(settings.ConnectionString,JsonSerializer.Deserialize<LocalSettings>(await File.ReadAllTextAsync(configPath))!.ConnectionString);
            await File.WriteAllTextAsync(manifestPath,JsonSerializer.Serialize(manifest));
            await RunToolAsync(Path.Combine(settings.PostgresBin!,"pg_ctl.exe"),"start","-D",settings.PostgresData!,"-w","-l",Path.Combine(data,"postgres.log"),"-o",$"-h 127.0.0.1 -p {new NpgsqlConnectionStringBuilder(settings.ConnectionString).Port}");
            await using(var pg=new NpgsqlConnection(settings.ConnectionString))await pg.ExecuteAsync("UPDATE dbo.DatabaseVersion SET Version=99");
            await RunToolAsync(Path.Combine(settings.PostgresBin!,"pg_ctl.exe"),"stop","-D",settings.PostgresData!,"-m","fast","-w");
            var before=await File.ReadAllTextAsync(configPath);
            using(var rejected=await StartToolAsync(installer,["--install",manifestPath,data]))
            {
                var output=rejected.StandardOutput.ReadToEndAsync();var error=rejected.StandardError.ReadToEndAsync();
                await rejected.WaitForExitAsync();Assert.AreNotEqual(0,rejected.ExitCode);
                Assert.Contains("Unsupported database version",(await output)+(await error));
            }
            Assert.AreEqual(before,await File.ReadAllTextAsync(configPath));
            await RunToolAsync(Path.Combine(settings.PostgresBin!,"pg_ctl.exe"),"start","-D",settings.PostgresData!,"-w","-l",Path.Combine(data,"postgres.log"),"-o",$"-h 127.0.0.1 -p {new NpgsqlConnectionStringBuilder(settings.ConnectionString).Port}");
            Assert.AreEqual(19m,(await repository.GetItemAsync(product.Id,CancellationToken.None))!.Price);
            await RunToolAsync(Path.Combine(settings.PostgresBin!,"pg_restore.exe"),"--list",Directory.EnumerateFiles(Path.Combine(data,"backups"),"*.dump").First());
        }
        finally
        {
            if(agent is not null){await File.WriteAllTextAsync(Path.Combine(data,"stop.request"),"cleanup");try{await agent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));}catch{agent.Kill(true);}agent.Dispose();}
            if(settings is not null)
            {
                using var stop=await StartToolAsync(Path.Combine(settings.PostgresBin!,"pg_ctl.exe"),["stop","-D",settings.PostgresData!,"-m","fast","-w"]);
                var output=stop.StandardOutput.ReadToEndAsync();var error=stop.StandardError.ReadToEndAsync();await stop.WaitForExitAsync();await output;await error;
            }
            NpgsqlConnection.ClearAllPools();
            if(Path.GetFullPath(root).StartsWith(Path.Combine(Path.GetTempPath(),"eshop-real-pg-"),StringComparison.OrdinalIgnoreCase))Directory.Delete(root,true);
        }
    }
}
