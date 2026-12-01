using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Weather;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.X509;

namespace eShop.PlatformAdmin.API;

internal sealed record QWeatherCredentials(bool Enabled,string ApiHost,string DeveloperId,string ProjectId,string CredentialId,string PrivateKeyPem,string Version)
{
    internal bool Complete=>QWeatherService.ValidHost(ApiHost)&&new[]{DeveloperId,ProjectId,CredentialId,PrivateKeyPem}.All(x=>x.Length>0);
}

public sealed class WeatherConfigurationStore(IConfiguration configuration,IDataProtectionProvider protection)
{
    private readonly IDataProtector _protector=protection.CreateProtector("eShop.PlatformAdmin.QWeather.PrivateKey.v1");
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private sealed record Fields(bool Enabled,string ApiHost,string DeveloperId,string ProjectId,string CredentialId);
    private sealed record Row(long Revision,string Settings,string? ProtectedKey,DateTime UpdatedAt);
    private NpgsqlConnection Open()=>new(configuration.GetConnectionString("platformdb"));
    private async Task<Row?> ReadRow(CancellationToken ct)
    {
        await using var db=Open();return await db.QuerySingleOrDefaultAsync<Row>(new CommandDefinition("SELECT revision Revision,settings::text Settings,protectedkey ProtectedKey,updatedatutc UpdatedAt FROM dbo.weatherconfiguration WHERE id=true",cancellationToken:ct));
    }
    internal static async Task Initialize(NpgsqlConnection db,NpgsqlTransaction tx,CancellationToken ct)=>
        _=await db.ExecuteAsync(new CommandDefinition("""
            CREATE TABLE IF NOT EXISTS dbo.weatherconfiguration(id boolean PRIMARY KEY DEFAULT true CHECK(id),revision bigint NOT NULL,settings jsonb NOT NULL,protectedkey text NULL,updatedatutc timestamptz NOT NULL,updatedby uuid NOT NULL);
            CREATE TABLE IF NOT EXISTS dbo.weatherconfigurationaudit(revision bigint PRIMARY KEY,actor uuid NOT NULL,payload jsonb NOT NULL,createdatutc timestamptz NOT NULL);
            """,transaction:tx,cancellationToken:ct));
    internal static QWeatherCredentials EnvironmentCredentials(IConfiguration configuration)
    {
        string Value(string key)=>configuration["QWeather:"+key]?.Trim()??"";
        var pem="";var path=Value("PrivateKeyPath");
        try {if(Path.IsPathFullyQualified(path)&&File.Exists(path)&&new FileInfo(path).Length<=16384)pem=File.ReadAllText(path);}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
        var fields=new[]{Value("ApiHost"),Value("DeveloperId"),Value("ProjectId"),Value("CredentialId")};
        var version=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|',fields)+pem)));
        return new(configuration.GetValue("QWeather:Enabled",true),fields[0],fields[1],fields[2],fields[3],pem,"environment:"+version);
    }
    private string Unprotect(string? ciphertext)
    {
        if(string.IsNullOrEmpty(ciphertext))return "";
        try{return _protector.Unprotect(ciphertext);}catch(CryptographicException){throw new InvalidOperationException("已保存私钥无法解密，请重新上传私钥。请同时检查后端数据保护密钥是否保留。");}
    }
    private QWeatherCredentials Credentials(Row? row)
    {
        if(row is null)return EnvironmentCredentials(configuration);
        var fields=JsonSerializer.Deserialize<Fields>(row.Settings,Json)!;
        return new(fields.Enabled,fields.ApiHost,fields.DeveloperId,fields.ProjectId,fields.CredentialId,Unprotect(row.ProtectedKey),"saved:"+row.Revision);
    }
    internal async Task<QWeatherCredentials> Active(CancellationToken ct)=>Credentials(await ReadRow(ct));
    public async Task<WeatherConfigurationView> Read(CancellationToken ct)
    {
        var row=await ReadRow(ct);var readable=true;QWeatherCredentials credentials;
        try{credentials=Credentials(row);}catch(InvalidOperationException){readable=false;var f=JsonSerializer.Deserialize<Fields>(row!.Settings,Json)!;credentials=new(f.Enabled,f.ApiHost,f.DeveloperId,f.ProjectId,f.CredentialId,"","saved:"+row.Revision);}
        var fingerprint="";try{if(credentials.PrivateKeyPem.Length>0)fingerprint=Fingerprint(credentials.PrivateKeyPem);}catch(ArgumentException){readable=false;}
        await using var db=Open();var documents=await db.QueryAsync<string>(new CommandDefinition("SELECT document::text FROM community.district WHERE COALESCE((document->>'active')::boolean,true) ORDER BY document->>'name',id",cancellationToken:ct));
        var communities=documents.Select(x=>JsonSerializer.Deserialize<eShop.Community.CommunityDistrict>(x,Json)!).Where(x=>x.Active&&x.Center is {Latitude:{} lat,Longitude:{} lng}&&double.IsFinite(lat)&&double.IsFinite(lng)&&Math.Abs(lat)<=90&&Math.Abs(lng)<=180&&(lat!=0||lng!=0)).Select(x=>new WeatherTestCommunity(x.Id,x.Name)).ToArray();
        return new(row?.Revision??0,credentials.Enabled,credentials.ApiHost,credentials.DeveloperId,credentials.ProjectId,credentials.CredentialId,
            row?.ProtectedKey is {Length:>0}||credentials.PrivateKeyPem.Length>0,readable,fingerprint,row is null?"服务器配置":"维护后台",row is null?null:new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt,DateTimeKind.Utc)),communities);
    }
    internal async Task<QWeatherCredentials> Resolve(WeatherConfigurationInput input,bool requireComplete,CancellationToken ct)
    {
        if(input is null||input.ExpectedRevision<0)throw new ArgumentException("天气配置版本无效。");
        var row=await ReadRow(ct);if(input.ExpectedRevision!=(row?.Revision??0))throw new ShopRegistrationException("天气配置已被其他管理员修改，请重新读取。",409);
        string Field(string? text,string name){var value=text?.Trim()??"";if(value.Length>150||value.Any(char.IsControl))throw new ArgumentException(name+"格式无效。");return value;}
        var host=Field(input.ApiHost,"API Host");var developer=Field(input.DeveloperId,"开发者ID");var project=Field(input.ProjectId,"项目ID");var credential=Field(input.CredentialId,"凭据ID");
        if(host.Length>0&&!QWeatherService.ValidHost(host))throw new ArgumentException("API Host须填写专属qweatherapi.com域名，不含协议、路径或端口。");
        foreach(var id in new[]{developer,project,credential})if(id.Any(x=>!char.IsAsciiLetterOrDigit(x)&&x is not '_' and not '-'))throw new ArgumentException("开发者、项目及凭据ID只能包含英文字母、数字、短横线或下划线。");
        var pem=input.PrivateKeyPem?.Trim()??"";
        if(pem.Length>16384)throw new ArgumentException("私钥文件超过16KB。");
        if(pem.Length==0)pem=Credentials(row).PrivateKeyPem;
        if(pem.Length>0)_=Fingerprint(pem);
        var result=new QWeatherCredentials(input.Enabled,host,developer,project,credential,pem,"draft");
        if(requireComplete&&!result.Complete)throw new ArgumentException("请填写API Host、开发者ID、项目ID、JWT凭据ID，并上传Ed25519私钥。");
        return result;
    }
    internal static string Fingerprint(string pem)
    {
        try
        {
            using var reader=new StringReader(pem);var key=new PemReader(reader).ReadObject() as Ed25519PrivateKeyParameters??throw new ArgumentException();
            return Convert.ToHexString(SHA256.HashData(SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(key.GeneratePublicKey()).GetEncoded()));
        }
        catch(Exception error)when(error is IOException or ArgumentException or Org.BouncyCastle.Security.SecurityUtilityException){throw new ArgumentException("私钥无效，请上传未加密的Ed25519私钥PEM文件；公钥或其他算法不能用于签名。");}
    }
    public async Task<WeatherConfigurationView> Save(WeatherConfigurationInput input,Guid actor,CancellationToken ct)
    {
        var credentials=await Resolve(input,input.Enabled,ct);var fields=new Fields(credentials.Enabled,credentials.ApiHost,credentials.DeveloperId,credentials.ProjectId,credentials.CredentialId);
        var settings=JsonSerializer.Serialize(fields,Json);var protectedKey=credentials.PrivateKeyPem.Length==0?null:_protector.Protect(credentials.PrivateKeyPem);var revision=input.ExpectedRevision+1;var now=DateTime.UtcNow;
        await using var db=Open();await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028941)",transaction:tx,cancellationToken:ct));
        var current=await db.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT revision FROM dbo.weatherconfiguration WHERE id=true FOR UPDATE",transaction:tx,cancellationToken:ct));
        if((current??0)!=input.ExpectedRevision)throw new ShopRegistrationException("天气配置已被其他管理员修改，请重新读取。",409);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.weatherconfiguration(id,revision,settings,protectedkey,updatedatutc,updatedby) VALUES(true,@revision,CAST(@settings AS jsonb),@protectedKey,@now,@actor)
            ON CONFLICT(id) DO UPDATE SET revision=EXCLUDED.revision,settings=EXCLUDED.settings,protectedkey=EXCLUDED.protectedkey,updatedatutc=EXCLUDED.updatedatutc,updatedby=EXCLUDED.updatedby;
            INSERT INTO dbo.weatherconfigurationaudit(revision,actor,payload,createdatutc) VALUES(@revision,@actor,CAST(@settings AS jsonb),@now);
            """,new{revision,settings,protectedKey,now,actor},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);return await Read(ct);
    }
}
