using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

if (args.Length is < 2 or > 3 || (args.Length == 3 && args[2] != "--shop-categories-only"))
    throw new ArgumentException("Usage: AdminPostgresMigration export.json Schema.sql [--shop-categories-only]; set ADMIN_POSTGRES_CONNECTION.");
var categoriesOnly = args.Length == 3;
var target = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("ADMIN_POSTGRES_CONNECTION")
    ?? throw new InvalidOperationException("ADMIN_POSTGRES_CONNECTION is required."));
if (target.Database is null || !System.Text.RegularExpressions.Regex.IsMatch(target.Database, "^[a-z][a-z0-9_]{0,62}$")) throw new InvalidOperationException("Invalid target database.");
var database = target.Database;
var masterSettings = new NpgsqlConnectionStringBuilder(target.ConnectionString) { Database = "postgres", Pooling = false };
await using (var master = new NpgsqlConnection(masterSettings.ConnectionString))
{
    await master.OpenAsync();
    await using var exists = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM pg_database WHERE datname=@name)", master);
    exists.Parameters.AddWithValue("name", database);
    if (!(bool)(await exists.ExecuteScalarAsync())!)
    {
        await using var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", master);
        await create.ExecuteNonQueryAsync();
    }
}
await using var connection = new NpgsqlConnection(target.ConnectionString);
await connection.OpenAsync();
await using var transaction = await connection.BeginTransactionAsync();
await Execute("SELECT pg_advisory_xact_lock(751028903)");
if (!categoriesOnly) await Execute(await File.ReadAllTextAsync(args[1]));
using var document = JsonDocument.Parse(await File.ReadAllTextAsync(args[0]));
var tables = document.RootElement.GetProperty("Tables").EnumerateArray()
    .Where(t => !categoriesOnly || t.GetProperty("Name").GetString()!.Equals("ShopCategory", StringComparison.OrdinalIgnoreCase)).ToArray();
if (categoriesOnly && tables.Length != 1) throw new InvalidDataException("Export must contain exactly one ShopCategory table.");
foreach (var table in tables)
{
    var name = table.GetProperty("Name").GetString()!.ToLowerInvariant();
    if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z][a-z0-9_]+$")) throw new InvalidDataException("Invalid table name.");
    if (!categoriesOnly)
    {
        await using var count = new NpgsqlCommand($"SELECT count(*) FROM dbo.{name}", connection, transaction);
        if ((long)(await count.ExecuteScalarAsync())! != 0) throw new InvalidOperationException($"Target {name} is not empty. Existing data was preserved; import rolled back.");
    }
    var columns = table.GetProperty("Columns").EnumerateArray().ToArray();
    var targetTypes = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    await using(var types = new NpgsqlCommand("SELECT column_name,udt_name FROM information_schema.columns WHERE table_schema='dbo' AND table_name=@name",connection,transaction))
    {
        types.Parameters.AddWithValue("name",name);
        await using var reader=await types.ExecuteReaderAsync();
        while(await reader.ReadAsync())targetTypes[reader.GetString(0)]=reader.GetString(1);
    }
    var columnNames = string.Join(',', columns.Select(c => '"' + c.GetProperty("Name").GetString()!.ToLowerInvariant() + '"'));
    var rows = table.GetProperty("Rows").EnumerateArray().ToArray();
    var destination = $"dbo.{name}";
    if (categoriesOnly)
    {
        await Execute("CREATE TEMP TABLE category_import (LIKE dbo.shopcategory) ON COMMIT DROP");
        destination = "category_import";
    }
    await using (var copy = await connection.BeginBinaryImportAsync($"COPY {destination}({columnNames}) FROM STDIN (FORMAT BINARY)"))
    {
        foreach (var row in rows)
        {
            await copy.StartRowAsync();
            var values = row.EnumerateArray().ToArray();
            for (var i = 0; i < columns.Length; i++)
            {
                if (values[i].ValueKind == JsonValueKind.Null) { await copy.WriteNullAsync(); continue; }
                var type = targetTypes[columns[i].GetProperty("Name").GetString()!];
                var value = values[i];
                switch (type)
                {
                    case "bool": await copy.WriteAsync(value.GetBoolean(), NpgsqlDbType.Boolean); break;
                    case "int4": await copy.WriteAsync(value.GetInt32(), NpgsqlDbType.Integer); break;
                    case "int2": await copy.WriteAsync(value.GetInt16(), NpgsqlDbType.Smallint); break;
                    case "int8": await copy.WriteAsync(value.ValueKind==JsonValueKind.String ? System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(Convert.FromBase64String(value.GetString()!)) : value.GetInt64(), NpgsqlDbType.Bigint); break;
                    case "uuid": await copy.WriteAsync(value.GetGuid(), NpgsqlDbType.Uuid); break;
                    case "float8": await copy.WriteAsync(value.GetDouble(), NpgsqlDbType.Double); break;
                    case "float4": await copy.WriteAsync(value.GetSingle(), NpgsqlDbType.Real); break;
                    case "numeric": await copy.WriteAsync(value.GetDecimal(), NpgsqlDbType.Numeric); break;
                    case "timestamptz":
                        await copy.WriteAsync(DateTime.SpecifyKind(DateTime.Parse(value.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), DateTimeKind.Utc), NpgsqlDbType.TimestampTz); break;
                    case "bytea":
                        await copy.WriteAsync(Convert.FromBase64String(value.GetString()!), NpgsqlDbType.Bytea); break;
                    default: await copy.WriteAsync(value.GetString()!, NpgsqlDbType.Text); break;
                }
            }
        }
        await copy.CompleteAsync();
    }
    if (categoriesOnly)
    {
        await using var insert = new NpgsqlCommand($"INSERT INTO dbo.shopcategory({columnNames}) SELECT {columnNames} FROM category_import ON CONFLICT(id) DO NOTHING", connection, transaction);
        var inserted = await insert.ExecuteNonQueryAsync();
        await using var missing = new NpgsqlCommand("SELECT count(*) FROM category_import s WHERE NOT EXISTS(SELECT 1 FROM dbo.shopcategory t WHERE t.id=s.id)", connection, transaction);
        if ((long)(await missing.ExecuteScalarAsync())! != 0) throw new InvalidDataException("Some category IDs were not imported.");
        Console.WriteLine($"ShopCategory: source {rows.Length}, inserted {inserted}, existing IDs preserved {rows.Length - inserted}.");
    }
    foreach (var column in columns.Where(c => c.GetProperty("IdentityColumn").GetBoolean()))
    {
        var col = column.GetProperty("Name").GetString()!.ToLowerInvariant();
        await Execute($"SELECT setval(pg_get_serial_sequence('dbo.{name}','{col}'),COALESCE(MAX({col}),1),MAX({col}) IS NOT NULL) FROM dbo.{name}");
    }
    await using var verify = new NpgsqlCommand($"SELECT count(*) FROM dbo.{name}", connection, transaction);
    var verifiedCount = (long)(await verify.ExecuteScalarAsync())!;
    if (!categoriesOnly && verifiedCount != rows.LongLength) throw new InvalidDataException($"Row count mismatch: {name}");
    Console.WriteLine($"Verified {name}: {verifiedCount} rows");
}
await transaction.CommitAsync();
Console.WriteLine("PostgreSQL import committed. Source database unchanged.");
async Task Execute(string sql) { await using var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 120 }; await command.ExecuteNonQueryAsync(); }
