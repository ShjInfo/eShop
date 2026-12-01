using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record WitnessStorageMigrationResult(int Contracts,int Excerpts);
public sealed record WitnessStorageVerification(int Contracts,int Excerpts);

public sealed partial class PlatformAdminRepository
{
    private sealed record ProtectedExcerpt(string Data);
    private sealed record StoredWitnessFile(int Position,string Name,byte[] Content,short StorageVersion);
    private sealed record StoredExcerpt(Guid Id,Guid ContactId,string Digest,int Count,string Excerpt,short StorageVersion);

    private async Task RequireWitnessStorageAsync(NpgsqlConnection db,NpgsqlTransaction tx,CancellationToken ct)
    {
        await LockApplicationAsync(db,tx,"witness-storage-keyring-v1",ct);
        var probe=await db.QuerySingleOrDefaultAsync<byte[]>(new CommandDefinition(
            "SELECT Probe FROM dbo.PlatformWitnessStorageKeyring WHERE Id=1 FOR UPDATE",transaction:tx,cancellationToken:ct));
        if(probe is null)
        {
            var encrypted=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.PlatformChatExcerptWitness WHERE StorageVersion<>0)
                    OR EXISTS(SELECT 1 FROM dbo.PlatformContractWitnessFile WHERE StorageVersion<>0)
                """,transaction:tx,cancellationToken:ct));
            if(encrypted)throw new ShopRegistrationException("见证密钥登记缺失，请恢复原密钥登记，不能自动重新建密钥。",503);
            probe=WitnessStorage.Protect("probe",Guid.Empty,Guid.Empty,0,WitnessStorageProtection.ProbeText);
            await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.PlatformWitnessStorageKeyring(Id,Probe) VALUES(1,@probe)",new{probe},tx,cancellationToken:ct));
        }
        var clear=WitnessStorage.Unprotect("probe",Guid.Empty,Guid.Empty,0,probe);
        try{if(!CryptographicOperations.FixedTimeEquals(clear,WitnessStorageProtection.ProbeText))throw InvalidWitnessStorage();}
        finally{CryptographicOperations.ZeroMemory(clear);}
    }

    private static ShopRegistrationException InvalidWitnessStorage()=>new("见证内容完整性校验失败，原记录未被覆盖，请联系平台维护。",503);

    private string ProtectExcerpt(Guid contact,Guid id,ChatExcerptLine[] lines)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(lines);
        try{return JsonSerializer.Serialize(new ProtectedExcerpt(Convert.ToBase64String(WitnessStorage.Protect("excerpt",contact,id,0,bytes))));}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }

    private ChatExcerptLine[] ReadExcerpt(Guid contact,Guid id,string digest,int count,string value,short version)
    {
        byte[]? bytes=null;
        try
        {
            ChatExcerptLine[] lines;
            if(version==0)lines=JsonSerializer.Deserialize<ChatExcerptLine[]>(value)??throw InvalidWitnessStorage();
            else if(version==1)
            {
                var envelope=JsonSerializer.Deserialize<ProtectedExcerpt>(value)??throw InvalidWitnessStorage();
                bytes=WitnessStorage.Unprotect("excerpt",contact,id,0,Convert.FromBase64String(envelope.Data));
                lines=JsonSerializer.Deserialize<ChatExcerptLine[]>(bytes)??throw InvalidWitnessStorage();
            }
            else throw InvalidWitnessStorage();
            if(lines.Length!=count||ChatExcerptWitness.Digest(contact,id,lines)!=digest)throw InvalidWitnessStorage();
            return lines;
        }
        catch(Exception ex)when(ex is JsonException or FormatException or ArgumentException){throw InvalidWitnessStorage();}
        finally{if(bytes is not null)CryptographicOperations.ZeroMemory(bytes);}
    }

    private byte[] ProtectWitnessFile(Guid contact,Guid id,int position,WitnessFile file)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(file);
        try{return WitnessStorage.Protect("contract-file",contact,id,position,bytes);}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }

    private WitnessFile[] ReadWitnessFiles(Guid contact,Guid id,string digest,IEnumerable<StoredWitnessFile> stored)
    {
        var files=new List<WitnessFile>();
        try
        {
            foreach(var file in stored.OrderBy(f=>f.Position))
            {
                if(file.Position!=files.Count)throw InvalidWitnessStorage();
                if(file.StorageVersion==0)files.Add(new(file.Name,file.Content));
                else if(file.StorageVersion==1)
                {
                    var bytes=WitnessStorage.Unprotect("contract-file",contact,id,file.Position,file.Content);
                    try{files.Add(JsonSerializer.Deserialize<WitnessFile>(bytes)??throw InvalidWitnessStorage());}
                    finally{CryptographicOperations.ZeroMemory(bytes);}
                }
                else throw InvalidWitnessStorage();
            }
            if(WitnessDocument.Digest(files)!=digest)throw InvalidWitnessStorage();
            return files.ToArray();
        }
        catch(Exception ex)when(ex is JsonException or ArgumentException){throw InvalidWitnessStorage();}
    }

    /// <summary>Bounded transactions. No consent, digest, identity or timestamp is rewritten.</summary>
    public async Task<WitnessStorageMigrationResult> MigrateWitnessStorageBatchAsync(int batchSize,CancellationToken ct)
    {
        if(batchSize is <1 or >100)throw new ArgumentOutOfRangeException(nameof(batchSize));
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await LockApplicationAsync(db,tx,"witness-storage-migration-v1",ct);
        var excerpts=(await db.QueryAsync<StoredExcerpt>(new CommandDefinition("""
            SELECT Id,ContactId,Digest,Count,Excerpt::text Excerpt,StorageVersion
            FROM dbo.PlatformChatExcerptWitness WHERE State='Witnessed' AND StorageVersion=0
            ORDER BY Id LIMIT @batchSize FOR UPDATE
            """,new{batchSize},tx,cancellationToken:ct))).ToArray();
        var contracts=(await db.QueryAsync<MigrationContract>(new CommandDefinition("""
            SELECT Id,ContactId,Digest FROM dbo.PlatformContractWitness w
            WHERE w.State='Witnessed' AND EXISTS(SELECT 1 FROM dbo.PlatformContractWitnessFile f WHERE f.WitnessId=w.Id AND f.StorageVersion=0)
            ORDER BY Id LIMIT @batchSize FOR UPDATE
            """,new{batchSize},tx,cancellationToken:ct))).ToArray();
        await RequireWitnessStorageAsync(db,tx,ct);
        foreach(var row in excerpts)
        {
            var lines=ReadExcerpt(row.ContactId,row.Id,row.Digest,row.Count,row.Excerpt,0);
            var encrypted=ProtectExcerpt(row.ContactId,row.Id,lines);
            _=ReadExcerpt(row.ContactId,row.Id,row.Digest,row.Count,encrypted,1);
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.PlatformChatExcerptWitness SET Excerpt=CAST(@encrypted AS jsonb),StorageVersion=1 WHERE Id=@Id AND StorageVersion=0",new{row.Id,encrypted},tx,cancellationToken:ct));
            await AuditWitnessMigrationAsync(db,tx,"excerpt",row.Id,row.Digest,row.Count,ct);
        }
        foreach(var row in contracts)
        {
            var stored=(await db.QueryAsync<StoredWitnessFile>(new CommandDefinition("SELECT Position,Name,Content,StorageVersion FROM dbo.PlatformContractWitnessFile WHERE WitnessId=@Id ORDER BY Position FOR UPDATE",row,tx,cancellationToken:ct))).ToArray();
            var original=ReadWitnessFiles(row.ContactId,row.Id,row.Digest,stored);
            var converted=stored.Select((file,index)=>file.StorageVersion==1?file:new StoredWitnessFile(file.Position,"[encrypted]",ProtectWitnessFile(row.ContactId,row.Id,file.Position,original[index]),1)).ToArray();
            _=ReadWitnessFiles(row.ContactId,row.Id,row.Digest,converted);
            foreach(var file in converted.Where((_,index)=>stored[index].StorageVersion==0))
                await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.PlatformContractWitnessFile SET Name=@Name,Content=@Content,StorageVersion=1 WHERE WitnessId=@id AND Position=@Position AND StorageVersion=0",new{id=row.Id,file.Position,file.Name,file.Content},tx,cancellationToken:ct));
            await AuditWitnessMigrationAsync(db,tx,"contract",row.Id,row.Digest,stored.Length,ct);
        }
        await tx.CommitAsync(ct);return new(contracts.Length,excerpts.Length);
    }

    private sealed record MigrationContract(Guid Id,Guid ContactId,string Digest);
    public async Task<WitnessStorageVerification> VerifyWitnessStorageAsync(CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);
        await using(var tx=await db.BeginTransactionAsync(ct)){await RequireWitnessStorageAsync(db,tx,ct);await tx.CommitAsync(ct);}
        var unexpected=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.PlatformContractWitnessFile f JOIN dbo.PlatformContractWitness w ON w.Id=f.WitnessId WHERE w.State<>'Witnessed')
                OR EXISTS(SELECT 1 FROM dbo.PlatformChatExcerptWitness WHERE StorageVersion<>0 AND State<>'Witnessed')
            """,cancellationToken:ct));
        if(unexpected)throw InvalidWitnessStorage();
        var excerptCount=0;Guid? after=null;
        while(true)
        {
            var rows=(await db.QueryAsync<StoredExcerpt>(new CommandDefinition("""
                SELECT Id,ContactId,Digest,Count,Excerpt::text Excerpt,StorageVersion FROM dbo.PlatformChatExcerptWitness
                WHERE State='Witnessed' AND (CAST(@after AS uuid) IS NULL OR Id>@after) ORDER BY Id LIMIT 100
                """,new{after},cancellationToken:ct))).ToArray();
            foreach(var row in rows){if(row.StorageVersion!=1)throw InvalidWitnessStorage();_=ReadExcerpt(row.ContactId,row.Id,row.Digest,row.Count,row.Excerpt,row.StorageVersion);excerptCount++;}
            if(rows.Length<100)break;after=rows[^1].Id;
        }
        var contractCount=0;after=null;
        while(true)
        {
            var rows=(await db.QueryAsync<MigrationContract>(new CommandDefinition("""
                SELECT Id,ContactId,Digest FROM dbo.PlatformContractWitness
                WHERE State='Witnessed' AND (CAST(@after AS uuid) IS NULL OR Id>@after) ORDER BY Id LIMIT 100
                """,new{after},cancellationToken:ct))).ToArray();
            foreach(var row in rows)
            {
                var files=(await db.QueryAsync<StoredWitnessFile>(new CommandDefinition("SELECT Position,Name,Content,StorageVersion FROM dbo.PlatformContractWitnessFile WHERE WitnessId=@Id ORDER BY Position",row,cancellationToken:ct))).ToArray();
                if(files.Any(f=>f.StorageVersion!=1))throw InvalidWitnessStorage();_=ReadWitnessFiles(row.ContactId,row.Id,row.Digest,files);contractCount++;
            }
            if(rows.Length<100)break;after=rows[^1].Id;
        }
        return new(contractCount,excerptCount);
    }

    private static Task AuditWitnessMigrationAsync(NpgsqlConnection db,NpgsqlTransaction tx,string kind,Guid id,string digest,int count,CancellationToken ct)=>
        db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.PlatformWitnessStorageMigration(Kind,RecordId,Digest,ItemCount,StorageVersion)
            VALUES(@kind,@id,@digest,@count,1) ON CONFLICT(Kind,RecordId) DO NOTHING
            """,new{kind,id,digest,count},tx,cancellationToken:ct));
}
