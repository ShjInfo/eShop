using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    public async Task EnsureSystemAdministratorAsync(Guid personGuid, CancellationToken ct)
    {
        if (personGuid == Guid.Empty) throw new ArgumentException("系统管理员人员标识不能为空。", nameof(personGuid));
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = (NpgsqlTransaction)await connection.BeginTransactionAsync(ct);
        await LockApplicationAsync(connection, transaction, "system-administrator", ct);
        var conflict=await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.Person WHERE (LOWER(Username)='admin' AND PersonGuid<>@personGuid)
                OR (PersonGuid=@personGuid AND COALESCE(LOWER(Username),'')<>'admin'));
            """,new{personGuid},transaction,cancellationToken:ct));
        if(conflict)throw new InvalidOperationException("系统管理员人员标识冲突，请核对 SystemAdministrator:PersonGuid。");
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.Person(PersonGuid,Username,PasswordFormatId,IsTaxExempt,Active,Deleted,Star,IsSystemAccount,CreatedOnUtc,LastActivityDateUtc)
            VALUES(@personGuid,'admin',1,false,true,false,0,true,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP) ON CONFLICT(PersonGuid) DO NOTHING;
            UPDATE dbo.Person SET Active=true,Deleted=false,IsSystemAccount=true WHERE PersonGuid=@personGuid AND LOWER(Username)='admin';
            INSERT INTO dbo.PersonRoles(Person_Id,CustomerRole_Id)
            SELECT p.Id,r.Id FROM dbo.Person p CROSS JOIN LATERAL
                (SELECT Id FROM dbo.CustomerRole WHERE Active AND SystemName IN ('Administrators','PlatformAdministrators') ORDER BY Id LIMIT 1) r
            WHERE p.PersonGuid=@personGuid ON CONFLICT DO NOTHING;
            """, new { personGuid }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
    }
}
