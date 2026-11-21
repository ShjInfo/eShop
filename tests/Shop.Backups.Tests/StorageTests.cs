using System.Net;
using System.Security.Cryptography;
using System.Text;
using eShop.Shop.Backups;

namespace Shop.Backups.Tests;

[TestClass]
public sealed class StorageTests
{
    private string _root=null!;
    private BackupTarget _target=null!;
    private ShopBackupOptions _options=null!;
    private BackupStore _store=null!;
    private ShopBackupEngine _engine=null!;
    [TestInitialize] public void Init()
    {
        _root=Path.Combine(Path.GetTempPath(),"eshop-backup-test-"+Guid.NewGuid().ToString("N"));
        _target=new(910001,Guid.NewGuid(),Guid.NewGuid(),"本机验收店","Host=127.0.0.1;Database=not_used",Path.Combine(_root,"attachments"));
        _options=new(){Root=Path.Combine(_root,"backups")};_store=new(_options);_engine=new(_store,new(_options),_options);
        Directory.CreateDirectory(_root);
    }
    [TestCleanup] public void Cleanup()
    {
        var resolved=Path.GetFullPath(_root);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()),resolved);
        Assert.StartsWith("eshop-backup-test-",Path.GetFileName(resolved));
        if(Directory.Exists(resolved))Directory.Delete(resolved,true);
    }
    [TestMethod] public async Task EncryptedArchiveRoundTripsWithoutPlaintext()
    {
        var source=Path.Combine(_root,"data");var output=Path.Combine(_root,"encrypted");var restored=Path.Combine(_root,"restored");
        var bytes=Encoding.UTF8.GetBytes("private-customer-data-"+new string('x',100000));var key=RandomNumberGenerator.GetBytes(32);
        await File.WriteAllBytesAsync(source,bytes);await BackupArchive.ProtectAsync(source,output,key,default);
        Assert.IsFalse(Encoding.UTF8.GetString(await File.ReadAllBytesAsync(output)).Contains("private-customer-data"));
        await BackupArchive.UnprotectAsync(output,restored,key,default);CollectionAssert.AreEqual(bytes,await File.ReadAllBytesAsync(restored));
    }
    [TestMethod] public async Task WrongKeyAndTamperNeverProducePlaintext()
    {
        var source=Path.Combine(_root,"source");var archive=Path.Combine(_root,"backup");var result=Path.Combine(_root,"result");var key=RandomNumberGenerator.GetBytes(32);
        await File.WriteAllTextAsync(source,"customer secret");await BackupArchive.ProtectAsync(source,archive,key,default);
        await Assert.ThrowsAsync<CryptographicException>(()=>BackupArchive.UnprotectAsync(archive,result,RandomNumberGenerator.GetBytes(32),default));
        Assert.IsFalse(File.Exists(result));var bytes=await File.ReadAllBytesAsync(archive);bytes[30]^=0x40;await File.WriteAllBytesAsync(archive,bytes);
        await Assert.ThrowsAsync<CryptographicException>(()=>BackupArchive.UnprotectAsync(archive,result,key,default));Assert.IsFalse(File.Exists(result));
    }
    [TestMethod] public async Task MissingExistingKeyIsNeverReplaced()
    {
        await _store.WriteAsync(_target,new(new(),Records:[new(Guid.NewGuid(),DateTimeOffset.UtcNow,99,"hash",true)]),default);
        await Assert.ThrowsAsync<CryptographicException>(()=>_store.KeyAsync(_target,default));
        Assert.IsFalse(File.Exists(Path.Combine(_store.ShopDirectory(_target),"recovery.key")));
    }
    [TestMethod] public async Task DisconnectedExistingUsbMayKeepItsPolicyButCannotBeNewlySelected()
    {
        await _store.WriteAsync(_target,new(new(ExternalTargetId:"usb:offline")),default);
        var status=await _engine.ConfigureAsync(_target,new(IntervalMinutes:30,ExternalTargetId:"usb:offline"),default);
        Assert.AreEqual(30,status.Policy.IntervalMinutes);Assert.IsFalse(status.ExternalAvailable);
        await Assert.ThrowsAsync<ArgumentException>(()=>_engine.ConfigureAsync(_target,new(ExternalTargetId:"usb:other"),default));
    }
    [TestMethod] public void CatalogExcludesIncompleteOrNonHttpsRecommendationsAndNeverEnablesService()
    {
        var valid=new StorageServiceRecommendation("sample","验收服务","https://storage.example.com","店主选择区域","店主自付，以供应商账单为准","平台持有运行密钥","创建专用桶后测试接入");
        _options.StorageServices=[valid,valid with{Id="bad",ServiceUrl="http://storage.example.com"},valid with{Id="missing",CostDescription=""}];
        var status=_engine.Status(_target);
        CollectionAssert.AreEqual(new[]{valid},status.StorageServices!.ToArray());Assert.IsFalse(status.ExternalConfigured);Assert.IsFalse(status.FormalSwitchEnabled);
        Assert.IsFalse(File.Exists(Path.Combine(_store.ShopDirectory(_target),"cloud.esbk")));
    }
    private static CloudStorageInput Settings(string endpoint="https://storage.example.com")=>new("已有服务",endpoint,"region-one","backup-bucket","owner", "test-access","test-secret");
    [TestMethod] public void PlatformCloudRequiresPublishedServiceDisclosure()
    {
        _options.PlatformCloud=Settings();Assert.IsFalse(_engine.Status(_target).Destinations.Any(d=>d.Id=="cloud:platform"));
        _options.PlatformStorageService=new("platform","平台云验收服务","https://storage.example.com","店主指定区域","服务商计费，平台条款明确承担方","平台持有运行密钥","确认服务条款后选择");
        Assert.IsTrue(_engine.Status(_target).Destinations.Any(d=>d.Id=="cloud:platform"));
        Assert.IsFalse(_engine.Status(_target).ExternalConfigured);
    }
    [TestMethod]
    [DataRow("http://storage.example.com")][DataRow("https://127.0.0.1")][DataRow("https://10.0.0.1")]
    [DataRow("https://100.64.0.1")][DataRow("https://169.254.169.254")][DataRow("https://192.0.2.1")]
    [DataRow("https://198.18.0.1")][DataRow("https://[::1]")][DataRow("https://[2001:db8::1]")]
    public void RejectsUnsafeCloudEndpoint(string endpoint)=>Assert.Throws<ArgumentException>(()=>S3BackupClient.Validate(Settings(endpoint)));
    [TestMethod] public async Task S3RequestsAreSignedAndIsolatedByShopAndEncryptedContentIsPreserved()
    {
        var handler=new MemoryStorage();using var http=new HttpClient(handler);var client=new S3BackupClient(http);
        var first=Guid.NewGuid();var second=Guid.NewGuid();var source=Path.Combine(_root,"opaque");var received=Path.Combine(_root,"received");
        var bytes=RandomNumberGenerator.GetBytes(256);await File.WriteAllBytesAsync(source,bytes);
        await client.SendAsync(Settings(),first,"backup.esbk",HttpMethod.Put,source,null,default);
        await client.SendAsync(Settings(),first,"backup.esbk",HttpMethod.Get,null,received,default);
        CollectionAssert.AreEqual(bytes,await File.ReadAllBytesAsync(received));Assert.AreEqual(2,handler.Paths.Count);
        Assert.IsTrue(handler.Paths.All(p=>p.Contains("/"+first.ToString("N")+"/")));
        await Assert.ThrowsAsync<IOException>(()=>client.SendAsync(Settings(),second,"backup.esbk",HttpMethod.Get,null,Path.Combine(_root,"wrong-shop"),default));
    }
    [TestMethod] public async Task OwnerAndPlatformMustApproveSeparatelyAndStaleRevisionIsRejected()
    {
        var input=new RecoverySubmission(Guid.NewGuid(),"Adjustment",null,"本机验收：核对差异");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>_engine.SubmitAsync(_target,Guid.NewGuid(),input,default));
        var request=await _engine.SubmitAsync(_target,_target.OwnerId,input,default);
        Assert.AreEqual(request,await _engine.SubmitAsync(_target,_target.OwnerId,input,default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>_engine.DecideAsync(_target,_target.OwnerId,true,request.Id,new(1,"approve","不能自审"),default));
        var admin=Guid.NewGuid();request=await _engine.DecideAsync(_target,admin,true,request.Id,new(1,"approve","已核对处理方案"),default);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>_engine.DecideAsync(_target,_target.OwnerId,false,request.Id,new(1,"confirm","旧版本状态"),default));
        request=await _engine.DecideAsync(_target,_target.OwnerId,false,request.Id,new(request.Revision,"confirm","确认调整方案"),default);
        Assert.AreEqual("AdjustmentInProgress",request.State);
        request=await _engine.DecideAsync(_target,_target.OwnerId,false,request.Id,new(request.Revision,"submit-result","单据及核对依据"),default);
        request=await _engine.DecideAsync(_target,admin,true,request.Id,new(request.Revision,"complete","核对完成"),default);
        Assert.AreEqual("Completed",request.State);Assert.IsFalse(_store.HasRecoveryGate());
    }
    private sealed class MemoryStorage:HttpMessageHandler
    {
        private readonly Dictionary<string,byte[]> _objects=[];
        public List<string> Paths {get;}=[];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var path=request.RequestUri!.AbsolutePath;Paths.Add(path);
            Assert.IsTrue(request.Headers.GetValues("Authorization").Single().StartsWith("AWS4-HMAC-SHA256 Credential=test-access/"));
            if(request.Method==HttpMethod.Put){_objects[path]=await request.Content!.ReadAsByteArrayAsync(ct);return new(HttpStatusCode.OK);}
            return _objects.TryGetValue(path,out var value)?new(HttpStatusCode.OK){Content=new ByteArrayContent(value)}:new(HttpStatusCode.NotFound);
        }
    }
}
