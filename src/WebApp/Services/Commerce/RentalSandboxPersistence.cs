using System.Security.Cryptography;
using System.Text.Json;
using eShop.Storage;
using Npgsql;
using NpgsqlTypes;

namespace eShop.WebApp.Services.Commerce;

internal sealed class RentalSandboxPersistence(string connectionString,DurableAttachmentProtection protection,
    bool ledgerEnabled=false,bool accountingEnabled=false)
{
    public async Task<RentalSimulationOrder?> ReadAsync(Guid key,JsonSerializerOptions json,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var command=new NpgsqlCommand("SELECT payload::text FROM rental_sandbox_order WHERE id=$1",db);
        command.Parameters.AddWithValue(key);
        return await command.ExecuteScalarAsync(ct) is string payload?JsonSerializer.Deserialize<RentalSimulationOrder>(payload,json):null;
    }

    public async Task<bool> WriteAsync(RentalSimulationOrder order,RentalEvidence? attachment,JsonSerializerOptions json,CancellationToken ct)
    {
        var next=order.PersistenceVersion+1;
        await using var db=new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var sql=order.PersistenceVersion==0
            ?"INSERT INTO rental_sandbox_order(id,version,payload) VALUES($1,$2,$3) ON CONFLICT DO NOTHING"
            :"UPDATE rental_sandbox_order SET version=$2,payload=$3 WHERE id=$1 AND version=$4";
        await using var update=new NpgsqlCommand(sql,db,tx);
        update.Parameters.AddWithValue(order.Key);
        update.Parameters.AddWithValue(next);
        update.Parameters.AddWithValue(NpgsqlDbType.Jsonb,JsonSerializer.Serialize(order with {PersistenceVersion=next},json));
        if(order.PersistenceVersion>0)update.Parameters.AddWithValue(order.PersistenceVersion);
        if(await update.ExecuteNonQueryAsync(ct)!=1)return false;
        if(attachment is not null)
        {
            var cipher=protection.Protect("rental-file",order.Key,attachment.Id,0,attachment.Bytes);
            await using var insert=new NpgsqlCommand("INSERT INTO rental_sandbox_attachment(order_id,id,content) VALUES($1,$2,$3)",db,tx);
            insert.Parameters.AddWithValue(order.Key);
            insert.Parameters.AddWithValue(attachment.Id);
            insert.Parameters.AddWithValue(cipher);
            await insert.ExecuteNonQueryAsync(ct);
        }
        if(ledgerEnabled)await RentalLedger.AppendAsync(db,tx,order,json,ct);
        if(accountingEnabled)await RentalAccounting.PostAsync(db,tx,order,ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<byte[]> ReadAttachmentAsync(Guid key,RentalEvidence evidence,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var command=new NpgsqlCommand("SELECT content FROM rental_sandbox_attachment WHERE order_id=$1 AND id=$2",db);
        command.Parameters.AddWithValue(key);
        command.Parameters.AddWithValue(evidence.Id);
        if(await command.ExecuteScalarAsync(ct) is not byte[] cipher)
            throw new IOException("Rental evidence record has no persisted attachment.");
        var bytes=protection.Unprotect("rental-file",key,evidence.Id,0,cipher);
        if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes),Convert.FromHexString(evidence.Sha256)))
            throw new CryptographicException("Rental evidence hash mismatch.");
        return bytes;
    }
}
