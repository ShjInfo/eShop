using System.Text.Json;
using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private sealed record OrderWitnessParties(Guid FirstPerson,Guid SecondPerson,string FirstSubject,string SecondSubject);

    private static string? WriteOrderWitnessScope(OrderWitnessScope? scope)
    {
        if(scope is not null&&!scope.IsValid())
            throw new ShopRegistrationException("订单见证范围无效。",400);
        return scope is null?null:JsonSerializer.Serialize(scope);
    }

    private static OrderWitnessScope? ReadOrderWitnessScope(string? storage) =>
        storage is null?null:JsonSerializer.Deserialize<OrderWitnessScope>(storage);

    internal async Task<ContactEntry> OrderWitnessContactAsync(string actor,Guid person,CancellationToken ct,
        Guid? peerPerson=null,string? peerSubject=null)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        return await db.QuerySingleOrDefaultAsync<ContactEntry>(new CommandDefinition("""
            SELECT Id, CASE WHEN Sender=@actor THEN RecipientName ELSE SenderName END AS Name,
                Recipient=@actor AS Incoming,State
            FROM dbo.PlatformContactRequest WHERE State='Accepted' AND
              ((Sender=@actor AND SenderPerson=@person AND (@peerPerson::uuid IS NULL OR RecipientPerson=@peerPerson)
                  AND (@peerSubject::text IS NULL OR Recipient=@peerSubject)) OR
               (Recipient=@actor AND RecipientPerson=@person AND (@peerPerson::uuid IS NULL OR SenderPerson=@peerPerson)
                  AND (@peerSubject::text IS NULL OR Sender=@peerSubject)))
            ORDER BY UpdatedOnUtc DESC LIMIT 1
            """,new{actor,person,peerPerson,peerSubject},cancellationToken:ct))
            ??throw new ShopRegistrationException("本单双方尚未建立可用的私信联系人关系。",404);
    }

    internal async Task<ChatExcerptCase[]> OrderWitnessExcerptsAsync(Guid contact,string actor,Guid person,
        OrderWitnessScope scope,CancellationToken ct)
    {
        var stored=WriteOrderWitnessScope(scope);
        if(stored is null)throw new ShopRegistrationException("订单见证范围无效。",400);
        await using var db=new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireAcceptedContactAsync(db,tx,contact,actor,person,ct);
        var rows=await db.QueryAsync<ExcerptRow>(new CommandDefinition($"""
            SELECT {ExcerptColumns} FROM dbo.PlatformChatExcerptWitness WHERE ContactId=@contact AND
                State='Witnessed' AND OrderScope=CAST(@stored AS jsonb) ORDER BY ConfirmedOnUtc DESC LIMIT 30
            """,new{contact,stored},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return rows.Select(row=>ExcerptView(row,actor)).ToArray();
    }

    internal async Task<Guid> ReadOrderWitnessMerchantAsync(int shopId,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        return await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT p.PersonGuid FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId
            WHERE s.Id=@shopId AND NOT s.IsDisabled AND p.Active AND NOT p.Deleted
            """,new{shopId},cancellationToken:ct))
            ??throw new ShopRegistrationException("当前店铺没有可核验的见证签署人。",409);
    }

    public async Task<OrderWitnessProof> VerifyOrderWitnessAsync(Guid contact,string actor,Guid person,
        OrderWitnessQuery query,CancellationToken ct)
    {
        if(query.Order is not { } scope||!scope.IsValid()||query.ExcerptId==Guid.Empty||query.ContractId==Guid.Empty)
            throw new ShopRegistrationException("请提供有效的订单见证编号与版本。",400);
        await using var db=new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireAcceptedContactAsync(db,tx,contact,actor,person,ct);
        var parties=await db.QuerySingleOrDefaultAsync<OrderWitnessParties>(new CommandDefinition("""
            SELECT SenderPerson AS FirstPerson,RecipientPerson AS SecondPerson,Sender AS FirstSubject,Recipient AS SecondSubject
            FROM dbo.PlatformContactRequest WHERE Id=@contact AND State='Accepted' AND RecipientPerson IS NOT NULL
                AND ((Sender=@actor AND SenderPerson=@person) OR (Recipient=@actor AND RecipientPerson=@person))
            FOR SHARE
            """,new{contact,actor,person},tx,cancellationToken:ct))
            ??throw new ShopRegistrationException("未找到本次见证的双方。",404);
        var excerpt=await FindExcerptAsync(db,tx,contact,query.ExcerptId,ct);
        if(ReadOrderWitnessScope(excerpt.OrderScope)!=scope||excerpt.State!="Witnessed")
            throw new ShopRegistrationException("片段须经双方确认，且与本单及版本一致。",409);
        string? contractDigest=null;
        if(query.ContractId is {} contractId)
        {
            var contract=await FindWitnessAsync(db,tx,contact,contractId,ct);
            if(ReadOrderWitnessScope(contract.OrderScope)!=scope||contract.State!="Witnessed")
                throw new ShopRegistrationException("合约须经双方确认，且与本单及版本一致。",409);
            contractDigest=contract.Digest;
        }
        await tx.CommitAsync(ct);
        return new(scope,contact,excerpt.Id,excerpt.Digest,query.ContractId,contractDigest,
            parties.FirstPerson,parties.SecondPerson,parties.FirstSubject,parties.SecondSubject);
    }
}
