using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;
using eShop.SelfHosting;
namespace eShop.PlatformAdmin.API;

public sealed record InstallationShop(int Id,Guid ShopInstanceKey,string Name,Guid OwnerGlobalPersonId,string OwnerUsername,int PlatformStoreId);
public sealed partial class PlatformAdminRepository
{
    public async Task<InstallationShop> RequireInstallationOwnerAsync(int id,string subject,CancellationToken ct)
    {
        await using var c=new NpgsqlConnection(_connectionString);
        return await c.QuerySingleOrDefaultAsync<InstallationShop>(new CommandDefinition("""
            SELECT s.Id,s.ShopInstanceKey,s.Name,p.PersonGuid AS OwnerGlobalPersonId,p.Username AS OwnerUsername,
                (SELECT Id FROM dbo.Store ORDER BY Id LIMIT 1) AS PlatformStoreId
            FROM dbo.Shop s JOIN dbo.ShopApplication a ON a.ShopId=s.Id JOIN dbo.Person p ON p.Id=s.OwnerId
            WHERE s.Id=@id AND a.ApplicantSubject=@subject AND a.Status=2 AND a.HostingMode='self'
                AND s.IsDisabled=false AND p.Active=true AND p.Deleted=false;
            """,new{id,subject},cancellationToken:ct))
            ??throw new ShopRegistrationException("只能下载本人已审核通过且未停用的自有主机店铺安装包。",403);
    }
    public async Task<DeploymentStatus?> GetDeploymentAsync(int id,CancellationToken ct)
    {
        await using var c=new NpgsqlConnection(_connectionString);
        return await c.QuerySingleOrDefaultAsync<DeploymentStatus>(new CommandDefinition(
            "SELECT Stage,LastSeenUtc,Error,Generation FROM dbo.ShopSelfHosting WHERE ShopId=@id",new{id},cancellationToken:ct));
    }
    public async Task IssueInstallationAsync(int id,Guid generation,string key,CancellationToken ct)
    {
        await using var c=new NpgsqlConnection(_connectionString);
        await c.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopSelfHosting(ShopId,Generation,KeyHash,Stage) VALUES(@id,@generation,@hash,'Issued')
            ON CONFLICT(ShopId) DO UPDATE SET Generation=EXCLUDED.Generation,KeyHash=EXCLUDED.KeyHash,Stage='Issued',LastSeenUtc=NULL,Error=NULL;
            """,new{id,generation,hash=SHA256.HashData(Encoding.UTF8.GetBytes(key))},cancellationToken:ct));
    }
    public async Task<bool> ValidateAgentAsync(int id,Guid generation,string key,CancellationToken ct)
    {
        if(key.Length is <32 or >128)return false;
        await using var c=new NpgsqlConnection(_connectionString);
        var hash=await c.QuerySingleOrDefaultAsync<byte[]>(new CommandDefinition("""
            SELECT d.KeyHash FROM dbo.ShopSelfHosting d JOIN dbo.Shop s ON s.Id=d.ShopId
            JOIN dbo.ShopApplication a ON a.ShopId=s.Id
            WHERE d.ShopId=@id AND d.Generation=@generation AND s.IsDisabled=false AND a.Status=2 AND a.HostingMode='self';
            """,new{id,generation},cancellationToken:ct));
        return hash is not null&&CryptographicOperations.FixedTimeEquals(hash,SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }
    public async Task SetDeploymentAsync(int id,Guid generation,string? stage,string? error,CancellationToken ct)
    {
        await using var c=new NpgsqlConnection(_connectionString);
        await c.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ShopSelfHosting SET Stage=COALESCE(@stage,Stage),Error=@error,LastSeenUtc=CURRENT_TIMESTAMP
            WHERE ShopId=@id AND Generation=@generation;
            """,new{id,generation,stage,error=error is null?null:error[..Math.Min(500,error.Length)]},cancellationToken:ct));
    }
    public async Task<Guid> GetShopInstanceKeyAsync(int id,CancellationToken ct)
    {
        await using var c=new NpgsqlConnection(_connectionString);
        return await c.ExecuteScalarAsync<Guid>(new CommandDefinition("SELECT ShopInstanceKey FROM dbo.Shop WHERE Id=@id",new{id},cancellationToken:ct));
    }
}
