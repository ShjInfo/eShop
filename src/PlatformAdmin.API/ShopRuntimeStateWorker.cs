using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

// Registry state and its delivery instruction commit together. Failed runtime updates
// remain durable and retry after process restarts; the platform registry is authoritative.
public sealed class ShopRuntimeStateWorker(IConfiguration configuration,ILogger<ShopRuntimeStateWorker> logger):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while(!stoppingToken.IsCancellationRequested)
        {
            try { await SynchronizeAsync(configuration,stoppingToken); }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception ex){logger.LogWarning(ex,"Shop runtime state remains queued for retry");}
            try {await Task.Delay(TimeSpan.FromSeconds(2),stoppingToken);}catch(OperationCanceledException){break;}
        }
    }
    public static async Task SynchronizeAsync(IConfiguration configuration,CancellationToken ct)
    {
        await using var platform=new NpgsqlConnection(configuration.GetConnectionString("platformdb"));await platform.OpenAsync(ct);
        await using var transaction=await platform.BeginTransactionAsync(ct);
        var pending=await platform.QueryAsync<PendingState>(new CommandDefinition("""
            SELECT o.ShopId,o.DatabaseName,o.IsActive,o.Revision FROM dbo.ShopRuntimeStateOutbox o
            JOIN dbo.Shop s ON s.Id=o.ShopId AND s.DatabaseName=o.DatabaseName
            ORDER BY o.ShopId LIMIT 20 FOR UPDATE OF o SKIP LOCKED;
            """,transaction:transaction,cancellationToken:ct));
        foreach(var state in pending)
        {
            if(!System.Text.RegularExpressions.Regex.IsMatch(state.DatabaseName,"^[a-z][a-z0-9_]{0,62}$"))throw new InvalidOperationException("Invalid registry database name.");
            await using var runtime=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("platformdb")){Database=state.DatabaseName}.ConnectionString);
            var count=await runtime.ExecuteAsync(new CommandDefinition("UPDATE dbo.ShopInstance SET IsActive=@IsActive WHERE Id=1 AND GlobalShopId=@ShopId",state,cancellationToken:ct));
            if(count!=1)throw new InvalidOperationException("Shop runtime identity mismatch; pending state preserved.");
            await platform.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.ShopRuntimeStateOutbox WHERE ShopId=@ShopId AND Revision=@Revision",state,transaction,cancellationToken:ct));
        }
        await transaction.CommitAsync(ct);
    }
    private sealed record PendingState(int ShopId,string DatabaseName,bool IsActive,long Revision);
}
