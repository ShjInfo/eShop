using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;

namespace eShop.Storage;

internal sealed class DurableAttachmentProtection
{
    private readonly string Application;
    private readonly IDataProtectionProvider _provider;
    private readonly string? _keys,_backup;
    private readonly object _backupGate=new();

    public DurableAttachmentProtection(string application,string? keys,string? backup,string? certificate,
        IHostEnvironment environment,string? previousCertificates=null)
    {
        Application=application;
        if(string.IsNullOrWhiteSpace(keys)||string.IsNullOrWhiteSpace(backup)||!Path.IsPathFullyQualified(keys)||!Path.IsPathFullyQualified(backup))
            throw new InvalidOperationException("见证存储需要明确的持久密钥目录及独立备份目录。");
        _keys=Path.GetFullPath(keys);_backup=Path.GetFullPath(backup);
        var keyPrefix=_keys.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        var backupPrefix=_backup.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(keyPrefix.StartsWith(backupPrefix,StringComparison.OrdinalIgnoreCase)||backupPrefix.StartsWith(keyPrefix,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("见证密钥目录与备份目录不能相同或互相包含。");

        if(string.IsNullOrWhiteSpace(certificate)&&(!environment.IsDevelopment()||!OperatingSystem.IsWindows()))
            throw new InvalidOperationException("正式部署须配置见证密钥保护证书，不能将持久密钥明文保存。");
        var previous=previousCertificates?.Split([',',';'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)??[];
        if(previous.Length>0&&string.IsNullOrWhiteSpace(certificate))
            throw new InvalidOperationException("配置旧证书时须同时指定当前写入证书。");
        var active=string.IsNullOrWhiteSpace(certificate)?null:ResolveCertificate(certificate);
        var retained=previous.Distinct(StringComparer.OrdinalIgnoreCase).Select(ResolveCertificate).ToArray();
        Directory.CreateDirectory(_keys);
        _provider=DataProtectionProvider.Create(new DirectoryInfo(_keys),builder=>
        {
            builder.SetApplicationName(Application);
            if(active is not null)ConfigureCertificates(builder,active,retained);
            else if(OperatingSystem.IsWindows())builder.ProtectKeysWithDpapi();
        });
    }

    public DurableAttachmentProtection(string application,IDataProtectionProvider provider,string? keys=null,string? backup=null)
    { Application=application;_provider=provider;_keys=keys;_backup=backup; }

    internal static void ConfigureCertificates(IDataProtectionBuilder builder,X509Certificate2 current,X509Certificate2[] previous)
    {
        builder.ProtectKeysWithCertificate(current);
        if(previous.Length>0)builder.UnprotectKeysWithAnyCertificate(previous);
    }

    internal static X509Certificate2 ResolveCertificate(string thumbprint)
    {
        foreach(var location in new[]{StoreLocation.CurrentUser,StoreLocation.LocalMachine})
        {
            using var store=new X509Store(StoreName.My,location);
            try{store.Open(OpenFlags.ReadOnly|OpenFlags.OpenExistingOnly);}
            catch(CryptographicException){continue;}
            // The configured thumbprint pins the wrapping certificate. Expired certificates may still decrypt old keys.
            var matches=store.Certificates.Find(X509FindType.FindByThumbprint,thumbprint.Trim(),validOnly:false);
            X509Certificate2? selected=null;
            foreach(var certificate in matches)
            {
                using var rsa=certificate.GetRSAPrivateKey();
                if(selected is null&&rsa is not null)selected=certificate;
                else certificate.Dispose();
            }
            if(selected is not null)return selected;
        }
        throw new InvalidOperationException("服务身份无法使用配置的附件存储证书私钥。");
    }

    private IDataProtector Protector(string kind,Guid contact,Guid record,int position) =>
        _provider.CreateProtector(Application,kind,contact.ToString("D"),record.ToString("D"),position.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public byte[] Protect(string kind,Guid contact,Guid record,int position,byte[] clear)
    {
        try
        {
            var protector=Protector(kind,contact,record,position);
            var cipher=protector.Protect(clear);
            var restored=protector.Unprotect(cipher);
            try{if(!CryptographicOperations.FixedTimeEquals(clear,restored))throw new CryptographicException();}
            finally{CryptographicOperations.ZeroMemory(restored);}
            BackupKeys();
            return cipher;
        }
        catch(Exception ex)when(ex is CryptographicException or IOException or UnauthorizedAccessException)
        {throw new CryptographicException("Protected attachment storage keys or backup unavailable.",ex);}
    }

    public byte[] Unprotect(string kind,Guid contact,Guid record,int position,byte[] cipher)
    {
        try{return Protector(kind,contact,record,position).Unprotect(cipher);}
        catch(Exception ex)when(ex is CryptographicException or IOException or UnauthorizedAccessException)
        {throw new CryptographicException("Protected attachment authentication failed.",ex);}
    }

    private void BackupKeys()
    {
        if(_keys is null)return; // Injected test providers do not write deployment keys.
        lock(_backupGate)
        {
            Directory.CreateDirectory(_backup!);
            var keys=Directory.GetFiles(_keys,"*.xml");
            if(!keys.Any(path=>Path.GetFileName(path).StartsWith("key-",StringComparison.Ordinal)))throw new CryptographicException("No durable key material.");
            foreach(var source in keys)
            {
                var bytes=File.ReadAllBytes(source);var target=Path.Combine(_backup!,Path.GetFileName(source));
                if(!File.Exists(target))
                {
                    // A partial copy is not accepted as a recovery copy after interruption.
                    var temporary=target+"."+Guid.NewGuid().ToString("N")+".tmp";
                    File.WriteAllBytes(temporary,bytes);
                    try{File.Move(temporary,target,false);}
                    catch(IOException)when(File.Exists(target)){File.Delete(temporary);}
                }
                if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes),SHA256.HashData(File.ReadAllBytes(target))))
                    throw new CryptographicException("Recovery key copy differs.");
            }
        }
    }

}
