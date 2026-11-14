using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopAuditWriter
{
    // Pass projected business fields only. Never pass a request, credentials, tokens or full addresses.
    public static Task WriteAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        string entityType, Guid entityId, string action, Guid? operatorId,
        object? before, object? after, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tx);
        if (tx.Connection != db)
            throw new InvalidOperationException("Document audit requires the active business transaction.");

        return db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.DocumentAudit(EntityType, EntityId, Action, OperatorId, BeforeJson, AfterJson)
            VALUES (@entityType, @entityId, @action, @operatorId, CAST(@beforeJson AS jsonb), CAST(@afterJson AS jsonb))
            """, new
        {
            entityType,
            entityId,
            action,
            operatorId,
            beforeJson = before is null ? null : JsonSerializer.Serialize(before),
            afterJson = after is null ? null : JsonSerializer.Serialize(after)
        }, tx, cancellationToken: ct));
    }
}
