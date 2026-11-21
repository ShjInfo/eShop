using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.SelfHosting;
namespace eShop.PlatformAdmin.API;

public sealed record CachedInstallation(InstallationRelease Release,string Path);
public sealed class SelfHostedPackage(IConfiguration config,PlatformAdminRepository repository,SelfHostedProxy proxy)
{
    public const string Version="2.1.0";
    private readonly SemaphoreSlim _gate=new(1,1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,(long Length,long Stamp)> _verified=new();
    private InstallationRelease? _current;
    private string? _fingerprint;
    private string BundleRoot=>Path.GetFullPath(string.IsNullOrWhiteSpace(config["SelfHosting:BundleRoot"])
        ?Path.Combine(AppContext.BaseDirectory,"selfhosting","postgres-win-x64-v2.1.0"):config["SelfHosting:BundleRoot"]!);
    private string CacheRoot=>Path.GetFullPath(string.IsNullOrWhiteSpace(config["SelfHosting:PackageCacheRoot"])
        ?Path.Combine(AppContext.BaseDirectory,"selfhosting","package-cache"):config["SelfHosting:PackageCacheRoot"]!);
    private static bool Included(string path)=>(path.StartsWith("runtime/")||path.StartsWith("agent/")||path.StartsWith("postgres/")
        ||path is "Install.ps1" or "Install.cmd" or "README.txt")&&!path.Contains("appsettings",StringComparison.OrdinalIgnoreCase)&&!path.EndsWith(".pdb",StringComparison.OrdinalIgnoreCase);
    public async Task<InstallationRelease> GetCurrentAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root=BundleRoot;
            foreach(var required in new[]{"runtime/ShopHost.Runtime.exe","agent/ShopHost.Agent.exe","Install.ps1","postgres/bin/initdb.exe","postgres/bin/pg_ctl.exe","postgres/bin/postgres.exe","postgres/bin/pg_dump.exe","postgres/bin/pg_restore.exe","postgres/VERSION","postgres/vc_redist.x64.exe","postgres/server_license.txt"})
                if(!File.Exists(Path.Combine(root,required)))throw new ShopRegistrationException("通用安装包运行文件尚未发布，请平台维护人员发布。",503);
            var assets=Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)
                .Select(path=>(Path:path,Name:Path.GetRelativePath(root,path).Replace('\\','/')))
                .Where(x=>Included(x.Name)).OrderBy(x=>x.Name,StringComparer.Ordinal).ToArray();
            var stamp=Version+"|"+root+"|"+string.Join("|",assets.Select(x=>{var info=new FileInfo(x.Path);return x.Name+":"+info.Length+":"+info.LastWriteTimeUtc.Ticks;}));
            var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stamp)));
            if(_fingerprint==fingerprint&&_current is not null&&await FindAsync(_current.Id,ct) is {} ready)return ready.Release;
            Directory.CreateDirectory(CacheRoot);
            var index=Path.Combine(CacheRoot,"current.json");
            if(File.Exists(index))
            {
                try
                {
                    var cached=JsonSerializer.Deserialize<CacheIndex>(await File.ReadAllTextAsync(index,ct));
                    if(cached?.Fingerprint==fingerprint&&await FindAsync(cached.Release.Id,ct) is {} previous)
                    {_current=previous.Release;_fingerprint=fingerprint;return _current;}
                }
                catch(JsonException){}
            }
            var hashes=new SortedDictionary<string,string>(StringComparer.Ordinal);
            foreach(var asset in assets)
            {await using var input=File.OpenRead(asset.Path);hashes[asset.Name]=Convert.ToHexString(await SHA256.HashDataAsync(input,ct));}
            var id=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{Version,Files=hashes}))).ToLowerInvariant();
            if(await FindAsync(id,ct) is {} existing)
            {
                _current=existing.Release;_fingerprint=fingerprint;
                await SaveIndexAsync(index,new(fingerprint,_current),ct);return _current;
            }
            var temporary=Path.Combine(CacheRoot,Guid.NewGuid().ToString("N")+".part");
            try
            {
                await using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                {
                    using(var zip=new ZipArchive(file,ZipArchiveMode.Create,true))
                    {
                        foreach(var asset in assets)
                        {
                            var entry=Entry(zip,asset.Name);
                            await using var input=File.OpenRead(asset.Path);await using var output=entry.Open();
                            await input.CopyToAsync(output,ct);input.Position=0;
                            if(Convert.ToHexString(await SHA256.HashDataAsync(input,ct))!=hashes[asset.Name])
                                throw new ShopRegistrationException("发布文件正在更新，请稍后下载。",503);
                        }
                        await using(var output=Entry(zip,"integrity.json").Open())await JsonSerializer.SerializeAsync(output,hashes,cancellationToken:ct);
                        await using(var output=Entry(zip,"package.json").Open())await JsonSerializer.SerializeAsync(output,new CommonPackageIdentity(id,Version),cancellationToken:ct);
                    }
                    file.Position=0;
                    var hash=Convert.ToHexString(await SHA256.HashDataAsync(file,ct)).ToLowerInvariant();
                    _current=new(id,Version,$"eshop-common-{Version}-{id[..12]}-win-x64.zip",hash,file.Length);
                }
                File.Move(temporary,Path.Combine(CacheRoot,id+".zip"),true);
                await File.WriteAllTextAsync(Path.Combine(CacheRoot,id+".json"),JsonSerializer.Serialize(_current),ct);
                _fingerprint=fingerprint;await SaveIndexAsync(index,new(fingerprint,_current),ct);
                return _current;
            }
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        finally{_gate.Release();}
    }
    private static ZipArchiveEntry Entry(ZipArchive zip,string name)
    {var e=zip.CreateEntry(name,CompressionLevel.Fastest);e.LastWriteTime=new DateTimeOffset(2020,1,1,0,0,0,TimeSpan.Zero);return e;}
    private static async Task SaveIndexAsync(string path,CacheIndex value,CancellationToken ct)
    {
        var temporary=path+"."+Guid.NewGuid().ToString("N")+".part";
        try{await File.WriteAllTextAsync(temporary,JsonSerializer.Serialize(value),ct);File.Move(temporary,path,true);}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    public async Task<CachedInstallation?> FindAsync(string id,CancellationToken ct)
    {
        if(!System.Text.RegularExpressions.Regex.IsMatch(id,"^[a-f0-9]{64}$"))return null;
        var path=Path.Combine(CacheRoot,id+".zip");var metadata=Path.Combine(CacheRoot,id+".json");
        if(!File.Exists(path)||!File.Exists(metadata))return null;
        try
        {
            var release=JsonSerializer.Deserialize<InstallationRelease>(await File.ReadAllTextAsync(metadata,ct));
            var info=new FileInfo(path);
            if(release?.Id!=id||info.Length!=release.Length)return null;
            var stamp=(info.Length,info.LastWriteTimeUtc.Ticks);
            if(!_verified.TryGetValue(id,out var known)||known!=stamp)
            {
                await using var file=File.OpenRead(path);
                if(!Convert.ToHexString(await SHA256.HashDataAsync(file,ct)).Equals(release.Sha256,StringComparison.OrdinalIgnoreCase))return null;
                _verified[id]=stamp;
            }
            return new(release,path);
        }
        catch(JsonException){return null;}
    }
    public async Task<InstallManifest> CreateConfigurationAsync(int id,string subject,CancellationToken ct)
    {
        var shop=await repository.RequireInstallationOwnerAsync(id,subject,ct);
        var release=await GetCurrentAsync(ct);
        var platform=string.IsNullOrWhiteSpace(config["SelfHosting:PublicUrl"])?config["ShopProvisioning:PlatformBaseUrl"]??"":config["SelfHosting:PublicUrl"]!;
        var identity=string.IsNullOrWhiteSpace(config["SelfHosting:IdentityUrl"])?config["Identity:Url"]??"":config["SelfHosting:IdentityUrl"]!;
        foreach(var url in new[]{platform,identity})
            if(!Uri.TryCreate(url,UriKind.Absolute,out var u)||u.Scheme!="https"||!string.IsNullOrEmpty(u.UserInfo)||!string.IsNullOrEmpty(u.Query))
                throw new ShopRegistrationException("需要有效的 HTTPS 平台和身份服务地址。",503);
        var generation=Guid.NewGuid();var key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var manifest=new InstallManifest(shop.Id,shop.ShopInstanceKey,shop.Name,shop.OwnerGlobalPersonId,shop.OwnerUsername,shop.PlatformStoreId,platform.TrimEnd('/'),identity.TrimEnd('/'),generation,key,release.Version,release.Id);
        await repository.IssueInstallationAsync(id,generation,key,ct);proxy.Revoke(id);
        return manifest;
    }
    private sealed record CacheIndex(string Fingerprint,InstallationRelease Release);
}
