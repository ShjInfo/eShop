using System.Security.Cryptography;
using System.Text;
using eShop.ClientApp.Services.Shops;
using eShop.SelfHosting;
namespace ClientApp.UnitTests.Services;

[TestClass]
public class InstallationPackageCacheTests
{
    [TestMethod]
    public async Task CommonPackageDownloadsOnceAcrossInstancesAndRepairsCorruption()
    {
        var root=Path.Combine(Path.GetTempPath(),"eshop-common-cache-"+Guid.NewGuid().ToString("N"));
        try
        {
            var bytes=Encoding.UTF8.GetBytes("common release bytes");var hash=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var release=new InstallationRelease(new string('a',64),"2.1.0","common.zip",hash,bytes.Length);var downloads=0;
            Task Download(Stream output,CancellationToken ct){Interlocked.Increment(ref downloads);return output.WriteAsync(bytes,ct).AsTask();}
            var first=await new InstallationPackageCache(root).GetAsync(release,Download,CancellationToken.None);
            Assert.IsFalse(first.FromCache);
            var second=await new InstallationPackageCache(root).GetAsync(release,Download,CancellationToken.None);
            Assert.IsTrue(second.FromCache);Assert.AreEqual(1,downloads);
            await File.WriteAllBytesAsync(first.Path,new byte[bytes.Length]);
            var repaired=await new InstallationPackageCache(root).GetAsync(release,Download,CancellationToken.None);
            Assert.IsFalse(repaired.FromCache);Assert.AreEqual(2,downloads);
            CollectionAssert.AreEqual(bytes,await File.ReadAllBytesAsync(repaired.Path));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
    [TestMethod]
    public async Task ConcurrentRequestsShareOneDownloadAndInvalidHashIsNotCached()
    {
        var root=Path.Combine(Path.GetTempPath(),"eshop-common-cache-"+Guid.NewGuid().ToString("N"));
        try
        {
            var bytes=Encoding.UTF8.GetBytes("package");var hash=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var release=new InstallationRelease(new string('b',64),"2.1.0","common.zip",hash,bytes.Length);var calls=0;var cache=new InstallationPackageCache(root);
            async Task Download(Stream output,CancellationToken ct){Interlocked.Increment(ref calls);await Task.Delay(30,ct);await output.WriteAsync(bytes,ct);}
            await Task.WhenAll(cache.GetAsync(release,Download,CancellationToken.None),cache.GetAsync(release,Download,CancellationToken.None));
            Assert.AreEqual(1,calls);
            var invalid=release with{Id=new string('c',64),Sha256=new string('f',64)};
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>cache.GetAsync(invalid,Download,CancellationToken.None));
            Assert.IsFalse(File.Exists(Path.Combine(root,invalid.Id+"-"+invalid.Sha256+".zip")));
            Assert.HasCount(0,Directory.GetFiles(root,"*.part"));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
