using Npgsql;

namespace eShop.Shop.API;

public sealed class ShopOperationsRepository(string connectionString)
{
    public string ConnectionString { get; } = connectionString;

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await ShopSchemaMigrator.EnsureAsync(connection, ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}

public class ShopOperationException(string message, int statusCode, string type = "validation_error") : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public string Type { get; } = type;
}
