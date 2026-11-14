#nullable enable
namespace eShop.SelfHosting;
public sealed record InstallationRelease(string Id,string Version,string FileName,string Sha256,long Length);
public sealed record CommonPackageIdentity(string Id,string Version);
public sealed record LocalSettings(InstallManifest Installation,string ConnectionString,string? PostgresBin=null,string? PostgresData=null,string? DataRoot=null,string? RuntimeDirectory=null);
public sealed record DeploymentStatus(string Stage,DateTime? LastSeenUtc,string? Error,Guid Generation)
{
    public bool IsOnline=>Stage=="Online"&&LastSeenUtc>DateTime.UtcNow.AddSeconds(-90);
    public string StatusText=>Stage switch{"Issued"=>"待下载后安装","Installing"=>"本机安装初始化中","Initialized"=>"初始化完成，等待代理验证","Online"=>IsOnline?"已部署，代理已接入":"代理离线，请检查主机","Failed"=>"部署失败："+Error,_=>"待下载安装包"};
}
public sealed record AgentJob(Guid Id,string Method,string Path,string? Authorization,string? ContentType,byte[] Body);
public sealed record AgentReply(Guid Id,int Status,string? ContentType,byte[] Body);
public sealed record AgentReport(string Stage,string? Error=null);
public sealed record InstallManifest(int ShopId,Guid ShopInstanceKey,string Name,Guid OwnerGlobalPersonId,string OwnerUsername,int PlatformStoreId,string PlatformUrl,string IdentityUrl,Guid Generation,string AgentKey,string PackageVersion="2.1.0",string? PackageId=null);
