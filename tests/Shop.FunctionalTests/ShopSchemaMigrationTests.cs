using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

[TestClass]
public sealed class ShopSchemaMigrationTests
{
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken CancellationToken => TestContext.CancellationToken;
    internal static int[] ExpectedVersions => MigrationResourceNames(typeof(ShopSchemaMigrator).Assembly).Select(name => int.Parse(name.AsSpan("Shop.Schema.".Length, 4), System.Globalization.CultureInfo.InvariantCulture)).Order().ToArray();

    [TestMethod]
    [DataRow("Shop.API")]
    [DataRow("ShopAdmin.API")]
    [DataRow("ShopHost.Runtime")]
    [DataRow("PlatformAdmin.API")]
    public void HostArtifactContainsTheSameMigration(string host)
    {
        var loadContext = new AssemblyLoadContext(host, isCollectible: true);
        try
        {
            var assembly = LoadHost(loadContext, host);
            ShopSchemaMigrator.ValidateResources(assembly);
            var reference = typeof(ShopSchemaMigrator).Assembly;
            var resources = MigrationResourceNames(reference);
            CollectionAssert.AreEqual(resources, MigrationResourceNames(assembly), host);
            foreach (var name in resources)
                CollectionAssert.AreEqual(ReadResource(reference, name), ReadResource(assembly, name), $"{host}: {name}");
        }
        finally
        {
            loadContext.Unload();
        }
    }

    [TestMethod]
    public void ResourceValidationRejectsInvalidManifests()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => ShopSchemaMigrator.ValidateResources(new ResourceFixture([])));
        var duplicate = Assert.ThrowsExactly<InvalidDataException>(() => ShopSchemaMigrator.ValidateResources(
            new ResourceFixture(["Shop.Schema.0001_Base.sql", "Shop.Schema.0001_Duplicate.sql"])));
        Assert.IsTrue(duplicate.Message.Contains("Duplicate shop migration version 1", StringComparison.Ordinal), duplicate.Message);
        Assert.ThrowsExactly<InvalidDataException>(() => ShopSchemaMigrator.ValidateResources(
            new ResourceFixture(ExpectedVersions.Select(version => $"Shop.Schema.{version + 1:D4}_Gap.sql").ToArray())));
        Assert.ThrowsExactly<InvalidDataException>(() => ShopSchemaMigrator.ValidateResources(
            new ResourceFixture(MigrationResourceNames(typeof(ShopSchemaMigrator).Assembly), readable: false)));
    }

    [TestMethod]
    public Task FreshBaseMigratesOnceAndLeavesBaseVersionUnchanged() => WithDatabaseAsync(async connection =>
    {
        var first = await ShopSchemaMigrator.EnsureAsync(connection, CancellationToken);
        Assert.AreEqual(ShopSchemaMigrator.LatestVersion, first.Version);
        CollectionAssert.AreEqual(ExpectedVersions, first.AppliedVersions.ToArray());

        var timer = Stopwatch.StartNew();
        var second = await ShopSchemaMigrator.EnsureAsync(connection, CancellationToken);
        Assert.IsLessThan(TimeSpan.FromMilliseconds(100), timer.Elapsed);
        Assert.AreEqual(first.Version, second.Version);
        Assert.IsEmpty(second.AppliedVersions);

        ShopSchemaMigrator.ResetCacheForTests();
        var coldRetry = await ShopSchemaMigrator.EnsureAsync(connection, CancellationToken);
        Assert.IsEmpty(coldRetry.AppliedVersions);
        Assert.AreEqual(ExpectedVersions.Length, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SchemaMigration"));
        Assert.AreEqual(1, await connection.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
    });

    [TestMethod]
    public Task ExistingBusinessRowsArePreserved() => WithDatabaseAsync(async connection =>
    {
        await connection.ExecuteAsync("INSERT INTO dbo.Product(Name, Price, StockQuantity) VALUES ('Existing item', 12.34, 7)");
        using var upgrade = typeof(ShopSchemaMigrator).Assembly.GetManifestResourceStream("Shop.Schema.0001_Base.sql")!;
        // This store already received the old unversioned upgrade.
        await connection.ExecuteAsync(ReadSql(upgrade));
        var result = await ShopSchemaMigrator.EnsureAsync(connection, CancellationToken);
        CollectionAssert.AreEqual(ExpectedVersions, result.AppliedVersions.ToArray());
        Assert.AreEqual(7m, await connection.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Name='Existing item'"));
        Assert.AreEqual(12.34m, await connection.ExecuteScalarAsync<decimal>("SELECT Price FROM dbo.Product WHERE Name='Existing item'"));
        Assert.AreEqual(ExpectedVersions.Length, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SchemaMigration"));
    });

    [TestMethod]
    [DataRow(15)]
    [DataRow(16)]
    [DataRow(17)]
    [DataRow(18)]
    [DataRow(19)]
    [DataRow(25)]
    [DataRow(26)]
    [DataRow(27)]
    [DataRow(28)]
    [DataRow(68)]
    public Task PosUpgradePreservesPlatformOrders(int startingVersion) => WithDatabaseAsync(async connection =>
    {
        var assembly = typeof(ShopSchemaMigrator).Assembly;
        await connection.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(
                Version int PRIMARY KEY, Name varchar(200) NOT NULL, Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP, AppliedBy varchar(200));
            """);
        var resources = MigrationResourceNames(assembly);
        foreach (var resource in resources.Where((_, index) => ExpectedVersions[index] <= startingVersion))
        {
            var payload = ReadResource(assembly, resource);
            await connection.ExecuteAsync(new CommandDefinition(Encoding.UTF8.GetString(payload).TrimStart('\uFEFF'),
                commandTimeout: 300, cancellationToken: CancellationToken));
            await connection.ExecuteAsync("INSERT INTO dbo.SchemaMigration(Version,Name,Checksum) VALUES(@version,@name,@checksum)",
                new { version = int.Parse(resource.AsSpan("Shop.Schema.".Length, 4), System.Globalization.CultureInfo.InvariantCulture),
                    name = resource["Shop.Schema.".Length..],
                    checksum = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload)) });
        }
        var platformKey = Guid.NewGuid();
        await connection.ExecuteAsync("""
            INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey,PlatformShopOrderKey,OrderNumber,CurrencyCode,Subtotal,PayableAmount)
            VALUES(gen_random_uuid(),@platformKey,'legacy-order','CNY',20,20)
            """, new { platformKey });
        if (startingVersion == 17)
            await connection.ExecuteAsync("""
                WITH terminal AS (
                    INSERT INTO dbo.PosTerminal(TerminalKey,Name,Mode,WarehouseId,TaxRate,CreatedBy)
                    SELECT gen_random_uuid(),'Legacy POS','local',Id,0,gen_random_uuid() FROM dbo.Warehouse WHERE IsDefault RETURNING Id
                ), shift AS (
                    INSERT INTO dbo.PosShift(ShiftKey,TerminalId,OpenedBy,OpeningCash)
                    SELECT gen_random_uuid(),Id,gen_random_uuid(),0 FROM terminal RETURNING Id,TerminalId
                ), sale AS (
                    INSERT INTO dbo.ShopOrder(OrderNumber,CurrencyCode,Subtotal,PayableAmount,Channel,PosTerminalId,PosShiftId,ReceiptNumber)
                    SELECT 'legacy-pos','CNY',20,20,'InStore',TerminalId,Id,'legacy-pos' FROM shift RETURNING Id
                )
                INSERT INTO dbo.PosPayment(PaymentKey,ShopOrderId,Provider,Amount,RefundedAmount)
                SELECT gen_random_uuid(),Id,'Manual',20,5 FROM sale
                """);
        if (startingVersion == 68)
            await connection.ExecuteAsync("""
                INSERT INTO dbo.ShopListingDraft(DraftKey,TemplateCode,TemplateVersion,Title,FieldValues,Revision)
                VALUES(gen_random_uuid(),'S05',1,'Legacy service','{"workers":"2"}',4),
                      (gen_random_uuid(),'G01',1,'Legacy goods','{}',1)
                """);
        var result = await ShopSchemaMigrator.EnsureAsync(connection, CancellationToken);
        CollectionAssert.AreEqual(ExpectedVersions.Where(version => version > startingVersion).ToArray(), result.AppliedVersions.ToArray());
        Assert.AreEqual("Platform", await connection.ExecuteScalarAsync<string>(
            "SELECT Channel FROM dbo.ShopOrder WHERE PlatformShopOrderKey=@platformKey", new { platformKey }));
        if (startingVersion == 17)
        {
            Assert.AreEqual("PartiallyRefunded", await connection.ExecuteScalarAsync<string>(
                "SELECT Status FROM dbo.PosPayment WHERE Provider='Manual' AND Amount=20 AND RefundedAmount=5"));
            Assert.AreEqual(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosPaymentAttempt"));
        }
        if (startingVersion == 68)
        {
            Assert.AreEqual(1,await connection.ExecuteScalarAsync<int>("""
                SELECT count(*)::int FROM dbo.ShopListingDraft
                WHERE TemplateCode='S05' AND TemplateVersion=2 AND Revision=4 AND FieldValues->>'workers'='2'
                """));
            Assert.AreEqual(1,await connection.ExecuteScalarAsync<int>("""
                SELECT count(*)::int FROM dbo.ShopListingDraft WHERE TemplateCode='G01' AND TemplateVersion=1
                """));
        }
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(connection, CancellationToken)).AppliedVersions);
    });

    [TestMethod]
    public Task TamperedChecksumIsRejected() => WithDatabaseAsync(async connection =>
    {
        await ShopSchemaMigrator.EnsureAsync(connection, CancellationToken);
        await connection.ExecuteAsync("UPDATE dbo.SchemaMigration SET Checksum=repeat('0',64)");
        ShopSchemaMigrator.ResetCacheForTests();
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => ShopSchemaMigrator.EnsureAsync(connection, CancellationToken));
        Assert.IsTrue(error.Message.Contains("0001_Base.sql", StringComparison.Ordinal), error.Message);
    });

    [TestMethod]
    public Task FutureVersionIsRejected() => WithDatabaseAsync(async connection =>
    {
        await ShopSchemaMigrator.EnsureAsync(connection, CancellationToken);
        await connection.ExecuteAsync("""
            INSERT INTO dbo.SchemaMigration(Version,Name,Checksum)
            VALUES (@Version,'Future.sql',repeat('0',64))
            """, new { Version = ShopSchemaMigrator.LatestVersion + 1 });
        ShopSchemaMigrator.ResetCacheForTests();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ShopSchemaMigrator.EnsureAsync(connection, CancellationToken));
    });

    [TestMethod]
    public Task ConcurrentConnectionsApplyOnlyOnce() => WithDatabaseAsync(async connection =>
    {
        var connectionString = connection.ConnectionString;
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var worker = new NpgsqlConnection(connectionString);
            await worker.OpenAsync(CancellationToken);
            return await ShopSchemaMigrator.EnsureAsync(worker, CancellationToken);
        }));
        Assert.IsTrue(results.All(result => result.Version == ShopSchemaMigrator.LatestVersion));
        CollectionAssert.AreEqual(ExpectedVersions, results.SelectMany(result => result.AppliedVersions).ToArray());
        Assert.AreEqual(ExpectedVersions.Length, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SchemaMigration"));
    });

    [TestMethod]
    public Task FailedMigrationRollsBackAndCanBeRetried() => WithDatabaseAsync(async connection =>
    {
        await connection.ExecuteAsync("ALTER TABLE dbo.ImageAsset RENAME TO MissingImageAsset");
        await Assert.ThrowsExactlyAsync<PostgresException>(() => ShopSchemaMigrator.EnsureAsync(connection, CancellationToken));
        Assert.IsFalse(await connection.ExecuteScalarAsync<bool>("SELECT to_regclass('dbo.schemamigration') IS NOT NULL"));
        Assert.IsFalse(await connection.ExecuteScalarAsync<bool>("SELECT to_regclass('dbo.hostedattributedefinition') IS NOT NULL"));

        await connection.ExecuteAsync("ALTER TABLE dbo.MissingImageAsset RENAME TO ImageAsset");
        var retry = await ShopSchemaMigrator.EnsureAsync(connection, CancellationToken);
        CollectionAssert.AreEqual(ExpectedVersions, retry.AppliedVersions.ToArray());
    });

    [TestMethod]
    public Task RuntimeInitializeAppliesMigrationAndCanBeRepeated() => WithDatabaseAsync(async connection =>
    {
        var configPath = Path.GetTempFileName();
        try
        {
            var installation = new
            {
                ShopId = 1,
                ShopInstanceKey = Guid.NewGuid(),
                Name = "Migration test",
                OwnerGlobalPersonId = Guid.NewGuid(),
                OwnerUsername = "migration-test",
                PlatformStoreId = 1,
                PlatformUrl = "https://platform.test",
                IdentityUrl = "https://identity.test",
                Generation = Guid.NewGuid(),
                AgentKey = "migration-test"
            };
            var config = System.Text.Json.JsonSerializer.Serialize(new { Installation = installation, connection.ConnectionString });
            await File.WriteAllTextAsync(configPath, config, CancellationToken);

            var first = await RunInitializeAsync(configPath);
            Assert.IsTrue(first.Contains($"version {ShopSchemaMigrator.LatestVersion}; applied versions [{string.Join(", ", ExpectedVersions)}]", StringComparison.Ordinal), first);
            var second = await RunInitializeAsync(configPath);
            Assert.IsTrue(second.Contains($"version {ShopSchemaMigrator.LatestVersion}; applied versions []", StringComparison.Ordinal), second);
            Assert.AreEqual(ExpectedVersions.Length, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SchemaMigration"));
            Assert.AreEqual(1, await connection.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
        }
        finally
        {
            File.Delete(configPath);
        }
    }, initializeBase: false);

    private async Task<string> RunInitializeAsync(string configPath)
    {
        var command = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        command.ArgumentList.Add(GetHostPath("ShopHost.Runtime"));
        command.ArgumentList.Add("--initialize");
        command.ArgumentList.Add(configPath);
        using var process = Process.Start(command) ?? throw new InvalidOperationException("Could not start shop runtime.");
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken);
        await process.WaitForExitAsync(CancellationToken);
        Assert.AreEqual(0, process.ExitCode, await stderr);
        return await stdout;
    }


    private async Task WithDatabaseAsync(Func<NpgsqlConnection, Task> test, bool initializeBase = true)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated PostgreSQL migration tests.");

        var database = "eshop_p001_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = "postgres",
            Pooling = false,
            PersistSecurityInfo = true
        };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync(CancellationToken);
        await admin.ExecuteAsync(new CommandDefinition($"CREATE DATABASE \"{database}\"", cancellationToken: CancellationToken));
        try
        {
            settings.Database = database;
            await using var connection = new NpgsqlConnection(settings.ConnectionString);
            await connection.OpenAsync(CancellationToken);
            if (initializeBase)
            {
                await connection.ExecuteAsync(new CommandDefinition(ReadBaseSchema(), cancellationToken: CancellationToken));
                await connection.ExecuteAsync("INSERT INTO dbo.DatabaseVersion(Version, Description) VALUES (1, 'Test base schema')");
            }
            await test(connection);
        }
        finally
        {
            ShopSchemaMigrator.ResetCacheForTests();
            await admin.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }

    private static string[] MigrationResourceNames(Assembly assembly) => assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith("Shop.Schema.", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal)
        .ToArray();

    private static byte[] ReadResource(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static Assembly LoadHost(AssemblyLoadContext context, string host) =>
        context.LoadFromAssemblyPath(GetHostPath(host));

    private static string GetHostPath(string host)
    {
        var testDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        var binDirectory = testDirectory.Parent!.Parent!;
        var path = Path.Combine(binDirectory.FullName, host, testDirectory.Name, host + ".dll");
        Assert.IsTrue(File.Exists(path), $"Build {host} using the same --artifacts-path before running this test. Missing {path}");
        return path;
    }

    private static string ReadBaseSchema()
    {
        var context = new AssemblyLoadContext("Shop base schema", isCollectible: true);
        try
        {
            var assembly = LoadHost(context, "ShopHost.Runtime");
            using var stream = assembly.GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;
            return ReadSql(stream);
        }
        finally
        {
            context.Unload();
        }
    }

    private static string ReadSql(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        return reader.ReadToEnd();
    }

    private sealed class ResourceFixture(string[] names, bool readable = true) : Assembly
    {
        public override string FullName => nameof(ResourceFixture);
        public override string[] GetManifestResourceNames() => names;
        public override Stream? GetManifestResourceStream(string name) =>
            readable ? new MemoryStream("SELECT 1;"u8.ToArray()) : null;
    }
}


