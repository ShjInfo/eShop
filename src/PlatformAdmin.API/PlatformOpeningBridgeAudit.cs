using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed class PlatformOpeningBridgeAudit(IConfiguration config):IShopOpeningBridgeAudit
{
    public async Task RecordAsync(NpgsqlConnection db,NpgsqlTransaction? tx,Guid actor,string action,long revision,
        ShopOpeningBridgeConfirmation confirmation,string phase,CancellationToken ct)
    {
        var shop=await db.ExecuteScalarAsync<int>(new CommandDefinition("SELECT GlobalShopId FROM dbo.ShopInstance WHERE Id=1",transaction:tx,cancellationToken:ct));
        await using var platform=new NpgsqlConnection(config.GetConnectionString("platformdb"));await platform.OpenAsync(ct);
        await platform.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OpeningBridgeAudit(ShopId,ConfirmationKey,DraftRevision,ActorId,Action,Phase,Payload)
            VALUES(@shop,@ConfirmationKey,@revision,@actor,@action,@phase,CAST(@json AS jsonb))
            ON CONFLICT(ShopId,ConfirmationKey,Action,Phase) DO NOTHING
            """,new{shop,confirmation.ConfirmationKey,revision,actor,action,phase,json=JsonSerializer.Serialize(confirmation)},cancellationToken:ct));
    }
}
