using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;
using eShop.Storage;

namespace eShop.PlatformAdmin.API;

/// <summary>Independent, durable platform custody keys. This is not end-to-end chat encryption.</summary>
public sealed class WitnessStorageProtection
{
    private const string Application="eShop.WitnessStorage.v1";
    private readonly DurableAttachmentProtection _protection;

    public WitnessStorageProtection(IConfiguration configuration,IHostEnvironment environment)
    {
        var keys=configuration["WitnessStorage:KeyDirectory"];
        var backup=configuration["WitnessStorage:KeyBackupDirectory"];
        if(environment.IsDevelopment()&&OperatingSystem.IsWindows())
        {
            var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Jieshanghui","WitnessStorage");
            keys??=Path.Combine(root,"keys");backup??=Path.Combine(root,"key-backups");
        }
        _protection=new(Application,keys,backup,configuration["WitnessStorage:CertificateThumbprint"],environment,
            configuration["WitnessStorage:PreviousCertificateThumbprints"]);
    }

    internal WitnessStorageProtection(IDataProtectionProvider provider,string? keys=null,string? backup=null)
    { _protection=new(Application,provider,keys,backup); }

    public byte[] Protect(string kind,Guid contact,Guid record,int position,byte[] clear)
    {
        try{return _protection.Protect(kind,contact,record,position,clear);}
        catch(CryptographicException)
        {throw new ShopRegistrationException("见证存储密钥或备份不可用，未保存新的见证内容，请联系平台维护。",503);}
    }

    public byte[] Unprotect(string kind,Guid contact,Guid record,int position,byte[] cipher)
    {
        try{return _protection.Unprotect(kind,contact,record,position,cipher);}
        catch(CryptographicException)
        {throw new ShopRegistrationException("见证内容无法通过密钥或完整性校验，请恢复原密钥，勿重新生成密钥覆盖记录。",503);}
    }

    internal static byte[] ProbeText => Encoding.UTF8.GetBytes("eShop witness custody keyring probe v1");
}
