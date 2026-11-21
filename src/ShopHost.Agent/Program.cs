using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using eShop.SelfHosting;

if(args.Length==3&&args[0]=="--install")
{
    try{await InstallCommand.RunAsync(args[1],args[2]);return 0;}
    catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
}
if(args.Length!=1){Console.Error.WriteLine("Usage: ShopHost.Agent <local.json>");return 2;}
var configPath=Path.GetFullPath(args[0]);
var settings=JsonSerializer.Deserialize<LocalSettings>(await File.ReadAllTextAsync(configPath))??throw new InvalidDataException();
var manifest=settings.Installation;
var dataRoot=settings.DataRoot??Path.GetDirectoryName(configPath)!;
if(File.Exists(Path.Combine(dataRoot,"stop.request")))return 0;
FileStream hostLock;
try{hostLock=new FileStream(Path.Combine(dataRoot,"agent.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
catch(IOException){return 0;}
using var heldHostLock=hostLock;
using var stop=new CancellationTokenSource();
Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;stop.Cancel();};
using var platform=new HttpClient(new SocketsHttpHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(50)};
platform.DefaultRequestHeaders.Add("X-Shop-Agent-Key",manifest.AgentKey);
var baseUrl=$"{manifest.PlatformUrl}/api/self-hosting/{manifest.ShopId}/{manifest.Generation:D}";
var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
var directory=settings.DataRoot??Path.GetDirectoryName(configPath)!;
var runtimeDirectory=settings.RuntimeDirectory??Path.Combine(directory,"runtime");
var start=new ProcessStartInfo(Path.Combine(runtimeDirectory,"ShopHost.Runtime.exe")){WorkingDirectory=runtimeDirectory,UseShellExecute=false,CreateNoWindow=true};
start.Environment["ASPNETCORE_URLS"]=$"http://127.0.0.1:{port}";
start.Environment["Identity__Url"]=manifest.IdentityUrl;
start.Environment["Identity__Audience"]="shops";
// A shop installation never receives the platform's internal introspection credential.
start.Environment["Identity__UseLegacyAccountContext"]="true";
start.Environment["ConnectionStrings__shopdb"]=settings.ConnectionString;
start.Environment["ShopStorage__Root"]=Path.Combine(directory,"storage");
start.Environment["ASPNETCORE_ENVIRONMENT"]="Production";
start.Environment["ShopBackups__Root"]=Path.Combine(directory,"recovery");
start.Environment["ShopBackups__ToolsDirectory"]=settings.PostgresBin;
Process? runtime=null;
using var local=new HttpClient(new SocketsHttpHandler{AllowAutoRedirect=false}){BaseAddress=new Uri($"http://127.0.0.1:{port}"),Timeout=TimeSpan.FromSeconds(25)};
try
{
    await EmbeddedPostgres.StartAsync(settings,stop.Token);
    runtime=Process.Start(start)??throw new InvalidOperationException("Cannot start shop runtime.");
    var healthy=false;
    for(var i=0;i<45&&!stop.IsCancellationRequested;i++)
    {
        if(runtime.HasExited)throw new InvalidOperationException("Shop runtime exited.");
        try
        {
            using var response=await local.GetAsync("/api/shop",stop.Token);
            if(response.IsSuccessStatusCode)
            {
                using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(stop.Token));
                healthy=json.RootElement.GetProperty("globalShopId").GetInt32()==manifest.ShopId
                    &&json.RootElement.GetProperty("shopInstanceKey").GetGuid()==manifest.ShopInstanceKey;
                if(healthy)break;
                throw new InvalidDataException("Shop identity mismatch.");
            }
        }
        catch(HttpRequestException){}
        await Task.Delay(1000,stop.Token);
    }
    if(!healthy)throw new InvalidOperationException("Local shop health check failed.");
    var announced=false;
    while(!stop.IsCancellationRequested&&!runtime.HasExited&&!File.Exists(Path.Combine(directory,"stop.request")))
    {
        try
        {
            if(!announced)
            {
                using var report=await platform.PostAsJsonAsync(baseUrl+"/report",new AgentReport("Initialized"),stop.Token);
                if(report.StatusCode==HttpStatusCode.Unauthorized)throw new InvalidDataException("Installation credentials expired. Download the current package.");
                report.EnsureSuccessStatusCode();announced=true;
            }
            using var poll=await platform.PostAsync(baseUrl+"/poll",null,stop.Token);
            if(poll.StatusCode==HttpStatusCode.Unauthorized)throw new InvalidDataException("Installation credentials expired or shop disabled.");
            if(poll.StatusCode==HttpStatusCode.NoContent)continue;
            poll.EnsureSuccessStatusCode();
            var job=await poll.Content.ReadFromJsonAsync<AgentJob>(stop.Token);
            if(job is null)continue;
            AgentReply reply;
            try
            {
                if(!Allowed(job)||job.Body.Length>5*1024*1024)throw new InvalidDataException();
                using var request=new HttpRequestMessage(new HttpMethod(job.Method),job.Path);
                if(!string.IsNullOrEmpty(job.Authorization))request.Headers.TryAddWithoutValidation("Authorization",job.Authorization);
                if(job.Body.Length>0)
                {
                    request.Content=new ByteArrayContent(job.Body);
                    if(job.ContentType is not null)request.Content.Headers.TryAddWithoutValidation("Content-Type",job.ContentType);
                }
                using var response=await local.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,stop.Token);
                await using var input=await response.Content.ReadAsStreamAsync(stop.Token);using var bytes=new MemoryStream();
                var buffer=new byte[81920];int count;
                while((count=await input.ReadAsync(buffer,stop.Token))>0)
                {if(bytes.Length+count>8*1024*1024)throw new InvalidDataException("Response too large.");bytes.Write(buffer,0,count);}
                reply=new(job.Id,(int)response.StatusCode,response.Content.Headers.ContentType?.ToString(),bytes.ToArray());
            }
            catch(Exception ex)when(ex is HttpRequestException or InvalidDataException or TaskCanceledException)
            {reply=new(job.Id,502,"text/plain",System.Text.Encoding.UTF8.GetBytes("Shop runtime request failed."));}
            using var completed=await platform.PostAsJsonAsync(baseUrl+"/complete",reply,stop.Token);
            if(completed.StatusCode!=HttpStatusCode.Conflict)completed.EnsureSuccessStatusCode();
        }
        catch(Exception ex)when(ex is HttpRequestException or TaskCanceledException&&!stop.IsCancellationRequested)
        {await Task.Delay(TimeSpan.FromSeconds(5),stop.Token);}
    }
    if(runtime.HasExited&&!stop.IsCancellationRequested)throw new InvalidOperationException("Shop runtime stopped.");
}
catch(OperationCanceledException)when(stop.IsCancellationRequested){}
catch(Exception)
{
    await File.AppendAllTextAsync(Path.Combine(directory,"agent-error.log"),$"{DateTime.UtcNow:O} 本机运行或代理验证失败，请检查服务、网络和安装包凭据。{Environment.NewLine}");
    try{using var report=await platform.PostAsJsonAsync(baseUrl+"/report",new AgentReport("Failed"));}catch(HttpRequestException){}
    return 1;
}
finally{if(runtime is not null){if(!runtime.HasExited)runtime.Kill(true);runtime.Dispose();}await EmbeddedPostgres.StopAsync(settings);}
return 0;

static bool Allowed(AgentJob job)
{
    var path=job.Path.Split('?')[0];var decoded=Uri.UnescapeDataString(path);
    return job.Method is "GET" or "POST" or "PUT" or "DELETE"
        &&!decoded.Contains("..")&&!decoded.Contains("//")&&!decoded.Contains('\\')&&!decoded.Contains('#')
        &&(path=="/api/shop"||path.StartsWith("/api/shop/",StringComparison.Ordinal)||path.StartsWith("/api/catalog/",StringComparison.Ordinal));
}

