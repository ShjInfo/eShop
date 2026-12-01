using System.Security.Cryptography;

namespace eShop.Identity.API.Services;

public sealed class ContactDiscoverySessions : BackgroundService
{
    public sealed record Target(string Subject,Guid Person,string Name,string Phone);
    public sealed class Session(string actor,int count,byte[] key,Dictionary<string,Target> targets)
    {
        public string Actor {get;}=actor;
        public int Count {get;}=count;
        public byte[] Key {get;}=key;
        public Dictionary<string,Target> Targets {get;}=targets;
        public DateTime Expires {get;}=DateTime.UtcNow.AddMinutes(2);
        public bool Evaluated {get;set;}
        public bool Resolved {get;set;}
        public SemaphoreSlim Gate {get;}=new(1);
    }
    private readonly Dictionary<Guid,Session> _sessions=[];
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){using var timer=new PeriodicTimer(TimeSpan.FromSeconds(15));try{while(await timer.WaitForNextTickAsync(stoppingToken)){lock(_sessions)Clean();}}catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){}finally{lock(_sessions){foreach(var id in _sessions.Keys.ToArray())Remove(id);}}}
    public Guid Add(Session session){lock(_sessions){Clean();if(_sessions.Count>=32)throw new PasswordResetException(429,"隐私匹配正在忙，请稍后再试。");var id=Guid.NewGuid();_sessions.Add(id,session);return id;}}
    public Session Require(Guid id,string actor){lock(_sessions){Clean();return _sessions.TryGetValue(id,out var s)&&s.Actor==actor?s:throw new PasswordResetException(409,"匹配已过期，请重新发起。");}}
    public void Clear(string actor){lock(_sessions){foreach(var id in _sessions.Where(p=>p.Value.Actor==actor).Select(p=>p.Key).ToArray())Remove(id);}}
    public void ClearTarget(string actor){lock(_sessions){foreach(var id in _sessions.Where(p=>p.Value.Targets.Values.Any(t=>t.Subject==actor)).Select(p=>p.Key).ToArray())Remove(id);}}
    private void Clean(){foreach(var id in _sessions.Where(p=>p.Value.Expires<=DateTime.UtcNow).Select(p=>p.Key).ToArray())Remove(id);}
    private void Remove(Guid id){CryptographicOperations.ZeroMemory(_sessions[id].Key);_sessions.Remove(id);}
}
