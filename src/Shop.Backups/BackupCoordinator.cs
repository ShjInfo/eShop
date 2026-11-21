using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace eShop.Shop.Backups;

public interface IBackupTargetProvider
{
    Task<IReadOnlyList<BackupTarget>> ListAsync(CancellationToken ct);
    async Task<BackupTarget?> FindAsync(int id,CancellationToken ct)=>(await ListAsync(ct)).SingleOrDefault(t=>t.ShopId==id);
}
public sealed class BackupCoordinator(ShopBackupEngine engine,BackupTools tools,IBackupTargetProvider targets,ILogger<BackupCoordinator> logger,ShopBackupOptions options):BackgroundService
{
    private readonly ConcurrentDictionary<Guid,string> _running=new();
    private CancellationToken _stopping;
    public ShopBackupStatus Status(BackupTarget target,bool admin)=>
        engine.Status(target,admin) with {IsBusy=_running.ContainsKey(target.ShopKey),ActiveOperation=_running.GetValueOrDefault(target.ShopKey)};
    public void Queue(BackupTarget target,string name,Func<CancellationToken,Task> action)
    {
        if(!_running.TryAdd(target.ShopKey,name))throw new InvalidOperationException("本店已有备份或恢复任务正在执行。");
        _=Task.Run(async()=>
        {
            try{await action(_stopping);}
            catch(Exception error)
            {
                logger.LogWarning("Shop recovery task failed: shop {Shop}, task {Task}, error type {Error}",target.ShopId,name,error.GetType().Name);
                try{await engine.RecordFailureAsync(target,CancellationToken.None);}
                catch(Exception controlError){logger.LogWarning("Cannot persist recovery failure: shop {Shop}, error type {Error}",target.ShopId,controlError.GetType().Name);}
            }
            finally{_running.TryRemove(target.ShopKey,out _);}
        },CancellationToken.None);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stopping=stoppingToken;
        while(!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach(var target in tools.Ready?await targets.ListAsync(stoppingToken):[])
                    if((options.AutomaticShopIds is null||options.AutomaticShopIds.Contains(target.ShopId))&&!_running.ContainsKey(target.ShopKey))
                        Queue(target,"自动备份／外部副本同步",ct=>engine.TickAsync(target,ct));
            }
            catch(Exception error)when(!stoppingToken.IsCancellationRequested)
            {logger.LogWarning("Cannot enumerate shop backup targets: {Error}",error.GetType().Name);}
            try{await Task.Delay(TimeSpan.FromMinutes(1),stoppingToken);}catch(OperationCanceledException){break;}
        }
    }
}
