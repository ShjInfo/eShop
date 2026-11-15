using System.Collections.Concurrent;
using System.Security.Cryptography;
using eShop.SelfHosting;
namespace eShop.ClientApp.Services.Shops;

public sealed record CachedCommonInstallation(string FileName,string Path,bool FromCache);
public sealed class InstallationPackageCache(string root)
{
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> Gates=new();
    public async Task<CachedCommonInstallation> GetAsync(InstallationRelease release,Func<Stream,CancellationToken,Task> download,CancellationToken ct)
    {
        if(string.IsNullOrEmpty(release.Id)||string.IsNullOrEmpty(release.Sha256)||!System.Text.RegularExpressions.Regex.IsMatch(release.Id,"^[a-f0-9]{64}$")
            ||!System.Text.RegularExpressions.Regex.IsMatch(release.Sha256,"^[a-f0-9]{64}$")||release.Length<=0)
            throw new InvalidOperationException("通用安装包信息无效。");
        Directory.CreateDirectory(root);
        var path=System.IO.Path.Combine(root,release.Id+"-"+release.Sha256+".zip");
        var gate=Gates.GetOrAdd(path,_=>new SemaphoreSlim(1,1));await gate.WaitAsync(ct);
        try
        {
            if(await ValidAsync(path,release,ct))return new(System.IO.Path.GetFileName(release.FileName),path,true);
            var temporary=path+"."+Guid.NewGuid().ToString("N")+".part";
            try
            {
                await using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    await download(file,ct);
                if(!await ValidAsync(temporary,release,ct))throw new InvalidOperationException("通用安装包校验失败，请重试下载。");
                File.Move(temporary,path,true);
                return new(System.IO.Path.GetFileName(release.FileName),path,false);
            }
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        finally{gate.Release();}
    }
    private static async Task<bool> ValidAsync(string path,InstallationRelease release,CancellationToken ct)
    {
        if(!File.Exists(path)||new FileInfo(path).Length!=release.Length)return false;
        await using var file=File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file,ct)).Equals(release.Sha256,StringComparison.OrdinalIgnoreCase);
    }
}
