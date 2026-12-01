using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;

namespace eShop.PlatformAdmin.API;

/// <summary>Independent, durable platform custody keys. This is not end-to-end chat encryption.</summary>
public sealed class WitnessStorageProtection
{
    private const string Application = "eShop.WitnessStorage.v1";
    private readonly IDataProtectionProvider _provider;
    private readonly string? _keys, _backup;
    private readonly object _backupGate = new();

    public WitnessStorageProtection(IConfiguration configuration,IHostEnvironment environment)
    {
        var keys=configuration["WitnessStorage:KeyDirectory"];
        var backup=configuration["WitnessStorage:KeyBackupDirectory"];
        if(environment.IsDevelopment()&&OperatingSystem.IsWindows())
        {
            var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Jieshanghui","WitnessStorage");
            keys??=Path.Combine(root,"keys");backup??=Path.Combine(root,"key-backups");
        }
        if(string.IsNullOrWhiteSpace(keys)||string.IsNullOrWhiteSpace(backup)||!Path.IsPathFullyQualified(keys)||!Path.IsPathFullyQualified(backup))
            throw new InvalidOperationException("见证存储需要明确的持久密钥目录及独立备份目录。");
        _keys=Path.GetFullPath(keys);_backup=Path.GetFullPath(backup);
        var keyPrefix=_keys.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        var backupPrefix=_backup.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(keyPrefix.StartsWith(backupPrefix,StringComparison.OrdinalIgnoreCase)||backupPrefix.StartsWith(keyPrefix,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("见证密钥目录与备份目录不能相同或互相包含。");
        var certificate=configuration["WitnessStorage:CertificateThumbprint"];
        if(string.IsNullOrWhiteSpace(certificate)&&(!environment.IsDevelopment()||!OperatingSystem.IsWindows()))
            throw new InvalidOperationException("正式部署须配置见证密钥保护证书，不能将持久密钥明文保存。");
        Directory.CreateDirectory(_keys);
        _provider=DataProtectionProvider.Create(new DirectoryInfo(_keys),builder=>
        {
            builder.SetApplicationName(Application);
            if(!string.IsNullOrWhiteSpace(certificate))builder.ProtectKeysWithCertificate(certificate);
            else if(OperatingSystem.IsWindows())builder.ProtectKeysWithDpapi();
        });
    }

    internal WitnessStorageProtection(IDataProtectionProvider provider,string? keys=null,string? backup=null)
    { _provider=provider;_keys=keys;_backup=backup; }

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
        {throw new ShopRegistrationException("见证存储密钥或备份不可用，未保存新的见证内容，请联系平台维护。",503);}
    }

    public byte[] Unprotect(string kind,Guid contact,Guid record,int position,byte[] cipher)
    {
        try{return Protector(kind,contact,record,position).Unprotect(cipher);}
        catch(Exception ex)when(ex is CryptographicException or IOException or UnauthorizedAccessException)
        {throw new ShopRegistrationException("见证内容无法通过密钥或完整性校验，请恢复原密钥，勿重新生成密钥覆盖记录。",503);}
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

    internal static byte[] ProbeText => Encoding.UTF8.GetBytes("eShop witness custody keyring probe v1");
}
