using System.Reflection;
using System.Text.Json;
using Dapper;
using Npgsql;
using eShop.SelfHosting;
using eShop.Shop.API;
namespace eShop.ShopHost.Runtime;

public static class DatabaseBootstrap
{
    public const int SupportedVersion=1;
    public static async Task InitializeAsync(string configPath,CancellationToken ct)
    {
        var settings=JsonSerializer.Deserialize<LocalSettings>(await File.ReadAllTextAsync(configPath,ct))??throw new InvalidDataException("Missing configuration.");
        await InitializeAsync(settings,ct);
    }
    public static async Task InitializeAsync(LocalSettings settings,CancellationToken ct)
    {
        var manifest=settings.Installation;
        await using var connection=new NpgsqlConnection(settings.ConnectionString);
        await connection.OpenAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028902)",transaction:transaction,cancellationToken:ct));
        var exists=await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT to_regclass('dbo.databaseversion') IS NOT NULL",transaction:transaction,cancellationToken:ct));
        if(!exists)
        {
            var dirty=await connection.ExecuteScalarAsync<long>(new CommandDefinition("SELECT count(*) FROM information_schema.tables WHERE table_schema='dbo'",transaction:transaction,cancellationToken:ct));
            if(dirty!=0)throw new InvalidDataException("Existing database has no recognized version. It will not be overwritten.");
            await using var input=Assembly.GetExecutingAssembly().GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;
            using var reader=new StreamReader(input);
            await connection.ExecuteAsync(new CommandDefinition(await reader.ReadToEndAsync(ct),transaction:transaction,cancellationToken:ct));
            {
                await connection.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,OwnerUsername,Name,PlatformBaseUrl)
                    VALUES(1,@ShopInstanceKey,@ShopId,@PlatformStoreId,@OwnerGlobalPersonId,@OwnerUsername,@Name,@PlatformUrl);
                    INSERT INTO dbo.DatabaseVersion(Version,Description) VALUES(1,'PostgreSQL isolated shop schema');
                    """,manifest,transaction,cancellationToken:ct));
            }
            await connection.ExecuteAsync(new CommandDefinition("""
                CREATE OR REPLACE FUNCTION dbo.bump_rowversion() RETURNS trigger LANGUAGE plpgsql AS $body$
                BEGIN NEW.rowversion=OLD.rowversion+1; RETURN NEW; END $body$;
                DO $body$ DECLARE t record; BEGIN
                    FOR t IN SELECT table_name FROM information_schema.columns WHERE table_schema='dbo' AND column_name='rowversion'
                    LOOP EXECUTE format('CREATE TRIGGER bump_rowversion BEFORE UPDATE ON dbo.%I FOR EACH ROW EXECUTE FUNCTION dbo.bump_rowversion()',t.table_name); END LOOP;
                END $body$;
                """,transaction:transaction,cancellationToken:ct));
        }
        var version=await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT MAX(Version) FROM dbo.DatabaseVersion",transaction:transaction,cancellationToken:ct));
        if(version!=SupportedVersion)throw new InvalidDataException("Unsupported database version. Restore a compatible application; data has been preserved.");
        var identity=await connection.QuerySingleAsync<ShopIdentity>(new CommandDefinition("SELECT GlobalShopId,ShopInstanceKey,OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1",transaction:transaction,cancellationToken:ct));
        if(identity.GlobalShopId!=manifest.ShopId||identity.ShopInstanceKey!=manifest.ShopInstanceKey||identity.OwnerGlobalPersonId!=manifest.OwnerGlobalPersonId)
            throw new InvalidDataException("The PostgreSQL data belongs to a different shop or owner. Nothing was overwritten.");
        await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.ShopInstance SET PlatformBaseUrl=@PlatformUrl WHERE Id=1",manifest,transaction,cancellationToken:ct));
        await transaction.CommitAsync(ct);
        var migration = await ShopSchemaMigrator.EnsureAsync(connection, ct);
        Console.WriteLine($"Shop feature schema version {migration.Version}; applied versions [{string.Join(", ", migration.AppliedVersions)}].");
        Console.WriteLine("PostgreSQL shop schema verified. Existing business data preserved.");
    }
    private sealed record ShopIdentity(int GlobalShopId,Guid ShopInstanceKey,Guid OwnerGlobalPersonId);
}
