using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.OpenSsl;

namespace eShop.PlatformAdmin.API;

internal sealed class QWeatherJwtProvider(IConfiguration configuration)
{
    private readonly object _gate=new();private string? _token;private DateTimeOffset _renewAt;private string _identity="";private DateTime _keyWrite;
    private string Read(string name)=>configuration["QWeather:"+name]?.Trim()??"";
    internal bool Configured=>new[]{"DeveloperId","ProjectId","CredentialId","PrivateKeyPath"}.All(name=>Read(name).Length>0);
    internal string Token(DateTimeOffset now)
    {
        lock(_gate)
        {
            var developer=Read("DeveloperId");var project=Read("ProjectId");var credential=Read("CredentialId");var path=Read("PrivateKeyPath");
            if(!Configured||!Path.IsPathFullyQualified(path))throw new InvalidOperationException("和风天气JWT尚未配置。");
            var identity=string.Join('|',developer,project,credential,path);var written=File.GetLastWriteTimeUtc(path);
            if(_token is not null&&now<_renewAt&&identity==_identity&&written==_keyWrite)return _token;
            var file=new FileInfo(path);if(!file.Exists||file.Length>16384)throw new InvalidOperationException("和风天气JWT私钥文件无效。");
            _token=Create(File.ReadAllText(path),developer,project,credential,now);_renewAt=now.AddMinutes(10);_identity=identity;_keyWrite=written;return _token;
        }
    }
    internal static string Create(string pem,string developer,string project,string credential,DateTimeOffset now)
    {
        if(new[]{developer,project,credential}.Any(x=>string.IsNullOrWhiteSpace(x)||x.Length>100||x.Any(char.IsControl)))throw new ArgumentException("和风天气JWT标识无效。");
        using var reader=new StringReader(pem);var key=new PemReader(reader).ReadObject() as Ed25519PrivateKeyParameters??throw new ArgumentException("需要Ed25519格式的私钥。");
        static string Base64(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
        var header=Base64(JsonSerializer.SerializeToUtf8Bytes(new{alg="EdDSA",kid=credential}));
        var payload=Base64(JsonSerializer.SerializeToUtf8Bytes(new{iss=developer,sub=project,iat=now.AddSeconds(-30).ToUnixTimeSeconds(),exp=now.AddMinutes(15).ToUnixTimeSeconds()}));
        var unsigned=header+"."+payload;var bytes=Encoding.ASCII.GetBytes(unsigned);var signer=new Ed25519Signer();signer.Init(true,key);signer.BlockUpdate(bytes,0,bytes.Length);
        return unsigned+"."+Base64(signer.GenerateSignature());
    }
}
