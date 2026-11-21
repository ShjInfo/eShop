using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace eShop.Shop.Backups;

// Uses standard S3 Signature V4. No paid account or bucket is created by the application.
public sealed class S3BackupClient
{
    private static readonly HttpClient DefaultClient=new(new SocketsHttpHandler
    {
        AllowAutoRedirect=false,UseProxy=false,
        ConnectCallback=async(context,ct)=>
        {
            var addresses=await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host,ct);
            foreach(var address in addresses)
            {
                if(!Public(address))continue;
                var socket=new Socket(address.AddressFamily,SocketType.Stream,ProtocolType.Tcp);
                try{await socket.ConnectAsync(address,context.DnsEndPoint.Port,ct);return new NetworkStream(socket,true);}catch{socket.Dispose();}
            }
            throw new HttpRequestException("Cloud endpoint has no permitted public address.");
        }
    }){Timeout=TimeSpan.FromMinutes(30)};
    private readonly HttpClient _client;
    public S3BackupClient(HttpClient? client=null)=>_client=client??DefaultClient;
    public static void Validate(CloudStorageInput input)
    {
        if(new[]{input.ServiceName,input.Endpoint,input.Region,input.Bucket,input.Prefix,input.AccessKey,input.SecretKey}.Any(s=>s is null))
            throw new ArgumentException("存储连接信息不完整。");
        if(!Uri.TryCreate(input.Endpoint,UriKind.Absolute,out var uri)||uri.Scheme!="https"||!string.IsNullOrEmpty(uri.UserInfo)||!string.IsNullOrEmpty(uri.Query)||!string.IsNullOrEmpty(uri.Fragment)
            ||string.IsNullOrWhiteSpace(input.ServiceName)||input.ServiceName.Length>100||string.IsNullOrWhiteSpace(input.Region)||input.Region.Length>100
            ||!System.Text.RegularExpressions.Regex.IsMatch(input.Bucket,@"^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$")
            ||input.Prefix.Length>200||input.Prefix.Split('/').Any(p=>p is "." or "..")||input.Prefix.Contains('\\')
            ||string.IsNullOrWhiteSpace(input.AccessKey)||string.IsNullOrWhiteSpace(input.SecretKey)||input.SecretKey.Length>2048
            ||new[]{input.Endpoint,input.Region,input.Bucket,input.Prefix,input.AccessKey,input.SecretKey,input.SessionToken??""}.Any(s=>s.Any(char.IsControl)))
            throw new ArgumentException("请填写有效的HTTPS端点、区域、桶、本店前缀及访问凭据。只支持通过连接测试的S3兼容服务。");
        if(IPAddress.TryParse(uri.Host,out var address)&&!Public(address))throw new ArgumentException("云存储端点不能指向本机或内网地址；NAS请选择外部目录。");
    }
    private static bool Public(IPAddress address)
    {
        if(address.IsIPv4MappedToIPv6)address=address.MapToIPv4();
        if(IPAddress.IsLoopback(address)||address.Equals(IPAddress.Any)||address.Equals(IPAddress.IPv6Any)||address.IsIPv6LinkLocal||address.IsIPv6SiteLocal||address.IsIPv6Multicast)return false;
        var bytes=address.GetAddressBytes();
        if(address.AddressFamily==AddressFamily.InterNetwork)return bytes[0] is not (0 or 10 or 127)&&
            !(bytes[0]==100&&bytes[1] is >=64 and <=127)&&!(bytes[0]==169&&bytes[1]==254)&&
            !(bytes[0]==172&&bytes[1] is >=16 and <=31)&&!(bytes[0]==192&&bytes[1] is 0 or 168)&&
            !(bytes[0]==192&&bytes[1]==2)&&!(bytes[0]==198&&bytes[1] is 18 or 19)&&
            !(bytes[0]==198&&bytes[1]==51&&bytes[2]==100)&&!(bytes[0]==203&&bytes[1]==0&&bytes[2]==113)&&bytes[0]<224;
        // Only global unicast IPv6, excluding documentation and transition address ranges.
        return address.AddressFamily==AddressFamily.InterNetworkV6&&(bytes[0]&0xE0)==0x20&&
            !(bytes[0]==0x20&&bytes[1]==0x01&&bytes[2]<0x02)&&
            !(bytes[0]==0x20&&bytes[1]==0x01&&bytes[2]==0x0D&&bytes[3]==0xB8)&&
            !(bytes[0]==0x20&&bytes[1]==0x02);
    }
    private static byte[] Hmac(byte[] key,string value)=>HMACSHA256.HashData(key,Encoding.UTF8.GetBytes(value));
    private static string Hash(string text)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    public async Task SendAsync(CloudStorageInput settings,Guid shopKey,string objectName,HttpMethod method,string? input,string? output,CancellationToken ct)
    {
        Validate(settings);
        if(input is not null&&new FileInfo(input).Length>5L*1024*1024*1024)
            throw new IOException("单个云备份目前上限为5 GiB，超出时请选择外部目录或联系平台扩容适配。");
        if(objectName.Contains('/')||objectName.Contains('\\')||objectName is "." or "..")throw new ArgumentException("Invalid backup object.");
        var key=string.Join("/",new[]{settings.Prefix.Trim('/'),shopKey.ToString("N"),objectName}.Where(s=>s.Length>0));
        var path="/"+Uri.EscapeDataString(settings.Bucket)+"/"+string.Join("/",key.Split('/').Select(Uri.EscapeDataString));
        var endpoint=new Uri(settings.Endpoint.TrimEnd('/')+path);
        var payloadHash=input is null?Hash(""):await BackupArchive.HashAsync(input,ct);
        var timestamp=DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'",CultureInfo.InvariantCulture);var day=timestamp[..8];
        var headers=new SortedDictionary<string,string>(StringComparer.Ordinal)
        {["host"]=endpoint.Authority,["x-amz-content-sha256"]=payloadHash,["x-amz-date"]=timestamp};
        if(!string.IsNullOrEmpty(settings.SessionToken))headers["x-amz-security-token"]=settings.SessionToken;
        var signed=string.Join(";",headers.Keys);
        var canonical=method.Method+"\n"+endpoint.AbsolutePath+"\n\n"+string.Join("",headers.Select(p=>p.Key+":"+p.Value.Trim()+"\n"))+"\n"+signed+"\n"+payloadHash;
        var scope=day+"/"+settings.Region+"/s3/aws4_request";
        var signing=Hmac(Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes("AWS4"+settings.SecretKey),day),settings.Region),"s3"),"aws4_request");
        var signature=Convert.ToHexStringLower(Hmac(signing,"AWS4-HMAC-SHA256\n"+timestamp+"\n"+scope+"\n"+Hash(canonical)));
        using var request=new HttpRequestMessage(method,endpoint);
        foreach(var header in headers)request.Headers.TryAddWithoutValidation(header.Key,header.Value);
        request.Headers.TryAddWithoutValidation("Authorization",$"AWS4-HMAC-SHA256 Credential={settings.AccessKey}/{scope}, SignedHeaders={signed}, Signature={signature}");
        if(input is not null){request.Content=new StreamContent(File.OpenRead(input));request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/octet-stream");}
        using var response=await _client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(!response.IsSuccessStatusCode)throw new IOException("Cloud storage request failed. Check credentials, permissions, region and endpoint.");
        if(output is not null)
        {
            await using var source=await response.Content.ReadAsStreamAsync(ct);
            await using var file=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            await source.CopyToAsync(file,ct);
        }
    }
}
