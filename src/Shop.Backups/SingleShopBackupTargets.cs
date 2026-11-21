using Dapper;
using Microsoft.Extensions.Configuration;
using Npgsql;
using System.Text.Json;

namespace eShop.Shop.Backups;

// The cached identity remains available when the business database is corrupt.
// It never contains the database password and lives under the private recovery directory.
public sealed class SingleShopBackupTargets(IConfiguration configuration,ShopBackupOptions options):IBackupTargetProvider
{
    public async Task<IReadOnlyList<BackupTarget>> ListAsync(CancellationToken ct)
    {
        var connection=configuration.GetConnectionString("shopdb")??throw new InvalidOperationException("Shop database is not configured.");
        var cache=Path.Combine(Path.GetFullPath(options.Root),"identity.json");
        Identity? identity=null;
        try
        {
            await using var db=new NpgsqlConnection(connection);await db.OpenAsync(ct);
            identity=await db.QuerySingleOrDefaultAsync<Identity>(new CommandDefinition(
                "SELECT GlobalShopId AS ShopId,ShopInstanceKey AS ShopKey,OwnerGlobalPersonId AS OwnerId,Name FROM dbo.ShopInstance WHERE Id=1",cancellationToken:ct));
            if(identity is null)return [];
            var privateStore=new BackupStore(options);
            privateStore.ShopDirectory(new(identity.ShopId,identity.ShopKey,identity.OwnerId,identity.Name,connection,""));
            await File.WriteAllTextAsync(cache,JsonSerializer.Serialize(identity),ct);
        }
        catch(NpgsqlException)when(File.Exists(cache))
        {identity=JsonSerializer.Deserialize<Identity>(await File.ReadAllTextAsync(cache,ct));}
        if(identity is null)return [];
        return [new(identity.ShopId,identity.ShopKey,identity.OwnerId,identity.Name,connection,
            Path.GetFullPath(configuration["ShopStorage:Root"]??Path.Combine(AppContext.BaseDirectory,"storage")))];
    }
    private sealed record Identity(int ShopId,Guid ShopKey,Guid OwnerId,string Name);
}
