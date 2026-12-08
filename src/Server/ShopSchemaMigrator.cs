using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public sealed record ShopMigrationResult(int Version, IReadOnlyList<int> AppliedVersions);

public static class ShopSchemaMigrator
{
    public const int LatestVersion = 101;
    // P4-02B1 owns 0020 and can arrive independently of P4-05A.
    // Payment and later expiry cards may land independently of the 0021 -> 0025 procurement path.
    private static bool IsDeferredVersion(int version) => version is 20 or 22 or 23 or 24;
    private const string ResourcePrefix = "Shop.Schema.";
    private static readonly ConcurrentDictionary<string, Lazy<Task<ShopMigrationResult>>> Cache = new();

    public static async Task<ShopMigrationResult> EnsureAsync(
        NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Shop schema migration requires an open connection.");

        var key = connection.ConnectionString;
        var candidate = new Lazy<Task<ShopMigrationResult>>(() => MigrateAsync(connection, cancellationToken));
        var entry = Cache.GetOrAdd(key, candidate);
        if (!ReferenceEquals(entry, candidate))
        {
            // A waiting caller can cancel without closing the connection used by the migration.
            var result = await entry.Value.WaitAsync(cancellationToken);
            return new ShopMigrationResult(result.Version, []);
        }

        try
        {
            return await entry.Value;
        }
        catch
        {
            Cache.TryRemove(new KeyValuePair<string, Lazy<Task<ShopMigrationResult>>>(key, entry));
            throw;
        }
    }

    public static void ResetCacheForTests() => Cache.Clear();

    public static void ValidateResources(Assembly assembly) => ReadScripts(assembly);

    private static MigrationScript[] ReadScripts(Assembly assembly)
    {
        var resources = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var versions = new HashSet<int>();
        foreach (var resource in resources)
        {
            var name = resource.AsSpan(ResourcePrefix.Length);
            if (name.Length <= 9 || name[4] != '_' ||
                !name.EndsWith(".sql", StringComparison.Ordinal) ||
                !int.TryParse(name[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
                version < 1 || version > LatestVersion)
                throw new InvalidDataException($"Invalid shop migration resource {resource}.");

            if (!versions.Add(version))
                throw new InvalidDataException($"Duplicate shop migration version {version} in {assembly.FullName}.");
        }

        foreach (var required in Enumerable.Range(1, LatestVersion).Where(version => !IsDeferredVersion(version)))
        {
            if (!versions.Contains(required))
                throw new InvalidDataException($"Missing shop migration version {required:D4} in {assembly.FullName}.");
        }

        if ((versions.Contains(23) && !versions.Contains(22)) ||
            (versions.Contains(24) && (!versions.Contains(22) || !versions.Contains(23))))
            throw new InvalidDataException("Shop expiry migrations 0022-0024 must be embedded in dependency order.");

        var scripts = new MigrationScript[resources.Length];
        for (var index = 0; index < resources.Length; index++)
        {
            var resource = resources[index];
            var name = resource[ResourcePrefix.Length..];
            var version = int.Parse(name.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture);
            var prefix = version.ToString("D4", CultureInfo.InvariantCulture) + "_";
            if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
                !name.EndsWith(".sql", StringComparison.Ordinal) || name.Length <= prefix.Length + 4)
                throw new InvalidDataException($"Invalid shop migration resource {resource}; expected version {prefix}.");

            using var input = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidDataException($"Cannot read shop migration resource {resource}.");
            using var bytes = new MemoryStream();
            input.CopyTo(bytes);
            var payload = bytes.ToArray();
            var sql = new UTF8Encoding(false, true).GetString(payload).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(sql))
                throw new InvalidDataException($"Shop migration resource {resource} is empty.");

            scripts[index] = new MigrationScript(version, name,
                Convert.ToHexStringLower(SHA256.HashData(payload)), sql);
        }

        return scripts;
    }

    private static async Task<ShopMigrationResult> MigrateAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var scripts = ReadScripts(typeof(ShopSchemaMigrator).Assembly);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028906)",
            transaction: tx, cancellationToken: ct));
        await connection.ExecuteAsync(new CommandDefinition("""
            CREATE SCHEMA IF NOT EXISTS dbo;
            CREATE TABLE IF NOT EXISTS dbo.SchemaMigration(
                Version int NOT NULL PRIMARY KEY,
                Name varchar(200) NOT NULL,
                Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
                AppliedBy varchar(200) NULL
            );
            """, transaction: tx, cancellationToken: ct));

        var applied = (await connection.QueryAsync<AppliedMigration>(new CommandDefinition(
            "SELECT Version, Name, Checksum FROM dbo.SchemaMigration ORDER BY Version",
            transaction: tx, cancellationToken: ct))).ToArray();
        var appliedVersions = applied.Select(row => row.Version).ToHashSet();
        var scriptsByVersion = scripts.ToDictionary(script => script.Version);
        foreach (var row in applied)
        {
            if (row.Version > LatestVersion)
                throw new InvalidDataException($"Shop migration version {row.Version} exceeds supported version {LatestVersion}.");
            if (!scriptsByVersion.TryGetValue(row.Version, out var script))
                throw new InvalidDataException($"No resource for applied shop migration {row.Version}.");
            if (scripts.Any(prior => prior.Version < row.Version &&
                    (!IsDeferredVersion(prior.Version) || row.Version is 22 or 23 or 24 && prior.Version >= 22) &&
                    !appliedVersions.Contains(prior.Version)))
                throw new InvalidDataException($"Shop migration {row.Version} has a missing prerequisite.");
            if (row.Name != script.Name || row.Checksum != script.Checksum)
                throw new InvalidDataException($"Shop migration version {row.Version} ({script.Name}) failed name or checksum verification.");
        }

        var appliedBy = Environment.MachineName + "|" + Environment.UserName;
        appliedBy = appliedBy[..Math.Min(appliedBy.Length, 200)];
        var added = new List<int>();
        foreach (var script in scripts.Where(script => !appliedVersions.Contains(script.Version)))
        {
            await connection.ExecuteAsync(new CommandDefinition(script.Sql, transaction: tx, commandTimeout: 300, cancellationToken: ct));
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.SchemaMigration(Version, Name, Checksum, AppliedBy)
                VALUES(@Version, @Name, @Checksum, @AppliedBy)
                """, new { script.Version, script.Name, script.Checksum, AppliedBy = appliedBy }, tx, cancellationToken: ct));
            added.Add(script.Version);
        }

        await tx.CommitAsync(ct);
        return new ShopMigrationResult(LatestVersion, added.AsReadOnly());
    }

    private sealed record MigrationScript(int Version, string Name, string Checksum, string Sql);
    private sealed record AppliedMigration(int Version, string Name, string Checksum);
}
