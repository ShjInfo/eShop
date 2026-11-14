using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using eShop.SelfHosting;
namespace eShop.PlatformAdmin.API;

public sealed class SelfHostedProxy(PlatformAdminRepository repository)
{
    private sealed class Pending(AgentJob job,bool health=false)
    {
        public AgentJob Job=job;public bool Health=health;public DateTime Created=DateTime.UtcNow;
        public TaskCompletionSource<AgentReply> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class Session
    {
        public Channel<Pending> Queue=Channel.CreateBounded<Pending>(32);
        public ConcurrentDictionary<Guid,Pending> Pending=new();
    }
    private readonly ConcurrentDictionary<(int,Guid),Session> _sessions=new();
    public void Revoke(int id)
    {
        foreach(var pair in _sessions.Where(x=>x.Key.Item1==id))
            if(_sessions.TryRemove(pair.Key,out var session)){session.Queue.Writer.TryComplete();foreach(var p in session.Pending.Values)p.Result.TrySetException(new ShopRegistrationException("代理凭据已更新，请重新启动最新安装包。",409));}
    }
    public static bool AllowedPath(string path)
    {
        var decoded=Uri.UnescapeDataString(path);
        return path.StartsWith("/api/",StringComparison.Ordinal)&&!decoded.Contains("..")&&!decoded.Contains("//")&&!decoded.Contains('\\')
            &&!decoded.Contains('#')&&(path=="/api/shop"||path.StartsWith("/api/shop/",StringComparison.Ordinal)||path.StartsWith("/api/catalog/",StringComparison.Ordinal));
    }
    public async Task<AgentJob?> PollAsync(int id,Guid generation,CancellationToken ct)
    {
        var session=_sessions.GetOrAdd((id,generation),_=>new());
        foreach(var p in session.Pending.Values.Where(x=>x.Created<DateTime.UtcNow.AddSeconds(-45)))
            if(session.Pending.TryRemove(p.Job.Id,out _))p.Result.TrySetException(new TimeoutException());
        var status=await repository.GetDeploymentAsync(id,ct);
        if((status?.Stage=="Initialized"||status?.Stage=="Online"&&status.LastSeenUtc<DateTime.UtcNow.AddSeconds(-20))&&!session.Pending.Values.Any(x=>x.Health))
        {
            var health=new Pending(new(Guid.NewGuid(),"GET","/api/shop",null,null,[]),true);
            if(session.Queue.Writer.TryWrite(health))session.Pending[health.Job.Id]=health;
        }
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            while(await session.Queue.Reader.WaitToReadAsync(timeout.Token))
                if(session.Queue.Reader.TryRead(out var p)&&session.Pending.ContainsKey(p.Job.Id))return p.Job;
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){}
        return null;
    }
    public async Task CompleteAsync(int id,Guid generation,AgentReply reply,CancellationToken ct)
    {
        if(reply.Body.Length>8*1024*1024||reply.Status is <100 or >599)throw new ShopRegistrationException("代理响应无效或超过 8 MB。",400);
        if(!_sessions.TryGetValue((id,generation),out var session)||!session.Pending.TryRemove(reply.Id,out var pending))
            throw new ShopRegistrationException("代理请求已过期。",409);
        if(pending.Health)
        {
            try
            {
                using var json=JsonDocument.Parse(reply.Body);
                var key=await repository.GetShopInstanceKeyAsync(id,ct);
                if(reply.Status!=200||json.RootElement.GetProperty("globalShopId").GetInt32()!=id||json.RootElement.GetProperty("shopInstanceKey").GetGuid()!=key)
                    throw new InvalidDataException();
                await repository.SetDeploymentAsync(id,generation,"Online",null,ct);
            }
            catch(Exception ex)when(ex is JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException or FormatException)
            {await repository.SetDeploymentAsync(id,generation,"Failed","本机服务身份核验失败，请确认安装包与数据库属于本店。",ct);}
        }
        pending.Result.TrySetResult(reply);
    }
    public async Task<AgentReply> ForwardAsync(int id,AgentJob request,CancellationToken ct)
    {
        if(!AllowedPath(request.Path.Split('?')[0])||request.Body.Length>5*1024*1024)
            throw new ShopRegistrationException("不支持的代理请求。",400);
        var status=await repository.GetDeploymentAsync(id,ct);
        if(status?.IsOnline!=true)throw new ShopRegistrationException("店铺主机代理未连接，请稍后重试。",503);
        var session=_sessions.GetOrAdd((id,status.Generation),_=>new());
        if(session.Pending.Count>=24)throw new ShopRegistrationException("店铺代理繁忙，请稍后重试。",503);
        var pending=new Pending(request);session.Pending[request.Id]=pending;
        if(!session.Queue.Writer.TryWrite(pending)){session.Pending.TryRemove(request.Id,out _);throw new ShopRegistrationException("店铺代理繁忙。",503);}
        try{return await pending.Result.Task.WaitAsync(TimeSpan.FromSeconds(35),ct);}
        catch(TimeoutException){throw new ShopRegistrationException("店铺代理响应超时。",504);}
        finally{session.Pending.TryRemove(request.Id,out _);}
    }
}
