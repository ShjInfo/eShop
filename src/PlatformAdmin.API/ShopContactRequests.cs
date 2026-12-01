using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    public async Task<ShopContactTarget> ShopContactTargetAsync(int shop,string actor,Guid person,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireContactPersonAsync(db,tx,person,ct);
        var owner=await ResolveMessageCardContactAsync(db,tx,shop,null,ct);
        var row=await db.QuerySingleOrDefaultAsync<ContactRequestRow>(new CommandDefinition(
            $"SELECT {ContactRequestColumns} FROM dbo.PlatformContactRequest WHERE (Sender=@actor AND Recipient=@owner) OR (Sender=@owner AND Recipient=@actor)",
            new{actor,owner=owner.Subject},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return new(shop,owner.DisplayName,owner.PersonId,row is null?null:ToContactEntry(row,actor),owner.Subject==actor);
    }

    public async Task<ContactEntry> RequestShopContactAsync(int shop,ShopContactRequest input,string actor,Guid person,string name,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireContactPersonAsync(db,tx,person,ct);
        var owner=await ResolveMessageCardContactAsync(db,tx,shop,null,ct);
        if(owner.PersonId!=input.OwnerPerson)throw new ShopRegistrationException("店主已变更，请重新打开名片核对。",409);
        if(owner.Subject==actor)throw new ShopRegistrationException("这是你经营的店铺，请从通讯录回复客户。",409);
        return await RecordContactRequestAsync(db,tx,actor,person,name,owner.Subject!,owner.PersonId,owner.DisplayName,ct);
    }
}
