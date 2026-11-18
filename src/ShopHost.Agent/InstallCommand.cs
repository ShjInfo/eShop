using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
namespace eShop.SelfHosting;

public static class InstallCommand
{
    public static async Task RunAsync(string manifestPath,string dataRoot)
    {
        var manifest=JsonSerializer.Deserialize<InstallManifest>(await File.ReadAllTextAsync(manifestPath))??throw new InvalidDataException();
        if(!System.Text.RegularExpressions.Regex.IsMatch(manifest.PackageVersion,@"^[0-9]+\.[0-9]+\.[0-9]+$"))throw new InvalidDataException("Invalid package version.");
        dataRoot=Path.GetFullPath(dataRoot);
        var package=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
        var identity=JsonSerializer.Deserialize<CommonPackageIdentity>(await File.ReadAllTextAsync(Path.Combine(package,"package.json")))??throw new InvalidDataException("Missing common package identity.");
        if(manifest.PackageId!=identity.Id||manifest.PackageVersion!=identity.Version)
            throw new InvalidDataException("Shop configuration does not match this common package. Download the matching package and configuration.");
        Directory.CreateDirectory(dataRoot);
        await using var guard=new FileStream(Path.Combine(dataRoot,"install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var config=Path.Combine(dataRoot,"local.json");
        LocalSettings? old=null;
        if(File.Exists(config))old=JsonSerializer.Deserialize<LocalSettings>(await File.ReadAllTextAsync(config));
        else if(File.Exists(config+".bootstrap"))old=JsonSerializer.Deserialize<LocalSettings>(await File.ReadAllTextAsync(config+".bootstrap"));
        if(old is not null&&old.PostgresData is null)throw new InvalidDataException("Only PostgreSQL shop data is supported. Existing data has not been changed.");
        if(old is not null&&(old.Installation.ShopId!=manifest.ShopId||old.Installation.ShopInstanceKey!=manifest.ShopInstanceKey||old.Installation.OwnerGlobalPersonId!=manifest.OwnerGlobalPersonId))
            throw new InvalidDataException("Existing data belongs to a different shop or owner; it will not be overwritten.");
        var stop=Path.Combine(dataRoot,"stop.request");await File.WriteAllTextAsync(stop,"upgrade");
        FileStream? hostLock=null;
        for(var i=0;i<70&&hostLock is null;i++)
        {
            try{hostLock=new FileStream(Path.Combine(dataRoot,"agent.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException){await Task.Delay(1000);}
        }
        if(hostLock is null)throw new InvalidOperationException("The old shop process has not stopped. Data has been preserved.");
        await using var heldHostLock=hostLock;
        try
        {
            var release=Path.Combine(dataRoot,"releases",manifest.PackageVersion+"-"+manifest.Generation.ToString("N"));
            foreach(var folder in new[]{"runtime","agent","postgres"})
                CopyTree(Path.Combine(package,folder),Path.Combine(release,folder));
            var pgBin=Path.Combine(release,"postgres","bin");
            var pgData=Path.Combine(dataRoot,"postgres","data");
            if(old?.PostgresData is {} previousData&&!Path.GetFullPath(previousData).Equals(Path.GetFullPath(pgData),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Existing PostgreSQL data uses another directory. Reuse the original data root; no empty replacement will be created.");
            var pgVersionPath=Path.Combine(pgData,"PG_VERSION");
            var major=(await File.ReadAllTextAsync(Path.Combine(package,"postgres","VERSION"))).Trim().Split('.')[0];
            if(File.Exists(pgVersionPath)&&(await File.ReadAllTextAsync(pgVersionPath)).Trim()!=major)
                throw new InvalidDataException("PostgreSQL major version differs. A separate database upgrade is required; existing data is untouched.");
            var existing=File.Exists(pgVersionPath);
            if(existing&&old?.PostgresData is null)throw new InvalidDataException("An existing database was found without its credentials. It will not be reset.");
            var credentials=existing?new NpgsqlConnectionStringBuilder(old!.ConnectionString):new NpgsqlConnectionStringBuilder
            {
                Host="127.0.0.1",Port=FreePort(),Database="eshop",Username="eshop",Password=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),Pooling=false
            };
            var next=new LocalSettings(manifest,credentials.ConnectionString,pgBin,pgData,dataRoot,Path.Combine(release,"runtime"));
            await File.WriteAllTextAsync(config+".bootstrap",JsonSerializer.Serialize(next));
            if(!existing)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(pgData)!);
                var passwordFile=Path.Combine(dataRoot,".init-password");
                try
                {
                    await File.WriteAllTextAsync(passwordFile,credentials.Password+"\n",new UTF8Encoding(false));
                    await EmbeddedPostgres.RunAsync(Path.Combine(pgBin,"initdb.exe"),["-D",pgData,"-U","eshop","--pwfile",passwordFile,"-A","scram-sha-256","--encoding=UTF8","--locale=C"]);
                }
                finally{if(File.Exists(passwordFile))File.Delete(passwordFile);}
            }
            await EmbeddedPostgres.StartAsync(next,CancellationToken.None);
            var draft=config+".new";
            try
            {
                var databaseExists=false;
                var admin=new NpgsqlConnectionStringBuilder(credentials.ConnectionString){Database="postgres"};
                await using(var db=new NpgsqlConnection(admin.ConnectionString))
                {
                    await db.OpenAsync();
                    await using var inspect=new NpgsqlCommand("SELECT COUNT(*) FROM pg_database WHERE datname='eshop'",db);
                    databaseExists=(long)(await inspect.ExecuteScalarAsync())! >0;
                    if(!databaseExists)
                    {await using var create=new NpgsqlCommand("CREATE DATABASE eshop",db);await create.ExecuteNonQueryAsync();}
                }
                if(existing&&databaseExists)
                {
                    var backups=Path.Combine(dataRoot,"backups");Directory.CreateDirectory(backups);
                    await EmbeddedPostgres.BackupAsync(next,Path.Combine(backups,DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")+".dump"),CancellationToken.None);
                }
                await File.WriteAllTextAsync(draft,JsonSerializer.Serialize(next));
                await EmbeddedPostgres.RunAsync(Path.Combine(next.RuntimeDirectory!,"ShopHost.Runtime.exe"),["--initialize",draft]);
                File.Move(draft,config,true);
                File.Delete(config+".bootstrap");
                Console.WriteLine(config);
            }
            finally{if(File.Exists(draft))File.Delete(draft);await EmbeddedPostgres.StopAsync(next);}
        }
        finally{if(File.Exists(stop))File.Delete(stop);}
    }
    private static int FreePort(){var l=new TcpListener(IPAddress.Loopback,0);l.Start();var p=((IPEndPoint)l.LocalEndpoint).Port;l.Stop();return p;}
    private static void CopyTree(string source,string target)
    {
        Directory.CreateDirectory(target);
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
        {
            var destination=Path.GetFullPath(Path.Combine(target,Path.GetRelativePath(source,file)));
            if(!destination.StartsWith(Path.GetFullPath(target)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file,destination,true);
        }
    }
}
