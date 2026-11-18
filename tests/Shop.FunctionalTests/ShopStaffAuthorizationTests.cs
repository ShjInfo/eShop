using System.Net;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

[TestClass]
public sealed class ShopStaffAuthorizationTests
{
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid ShopKey = Guid.NewGuid();
    private const string OriginalName = "Original shop";
    private const string Renamed = "Renamed shop";

    [TestMethod]
    public Task VersionTwoUpgradesWithoutRewritingEarlierMigrationsOrInventory() => WithDatabaseAsync(async db =>
    {
        var before = await MigrationRowsAsync(db);
        await db.ExecuteAsync("""
            INSERT INTO dbo.Product(Name, Price) VALUES ('Existing product', 1);
            SELECT * FROM dbo.inventory_post(
                (SELECT Id FROM dbo.Product WHERE Name='Existing product'),
                (SELECT Id FROM dbo.Warehouse WHERE Code='MAIN'),
                2, 3, 'Initial', gen_random_uuid(), NULL, 'existing-stock', NULL, NULL);
            """);

        var result = await ShopSchemaMigrator.EnsureAsync(db, Ct);
        Assert.AreEqual(ShopSchemaMigrator.LatestVersion, result.Version);
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 3).ToArray(),
            result.AppliedVersions.ToArray());
        CollectionAssert.AreEqual(before, (await MigrationRowsAsync(db)).Take(2).ToArray());
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT max(Version) FROM dbo.DatabaseVersion"));
        Assert.AreEqual(6m, await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopStaff"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit"));
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
    }, startAtVersionTwo: true);

    [TestMethod]
    public Task ShopRolesRestrictTheTestHostsReadAndWriteOperations() => WithDatabaseAsync(async db =>
    {
        var viewer = Guid.NewGuid();
        var inactive = Guid.NewGuid();
        var fakeOwner = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var foreignOwner = Guid.NewGuid();
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopStaff(GlobalPersonId, Role, IsActive)
            VALUES(@viewer, 'Viewer', true), (@inactive, 'Viewer', false), (@fakeOwner, 'Owner', true)
            """, new { viewer, inactive, fakeOwner });
        var staff = new[] { "Accountant", "Warehouse", "Purchaser", "Cashier" }
            .Select(role => new { personId = Guid.NewGuid(), role }).ToArray();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId, Role) VALUES(@personId, @role)", staff);
        await db.ExecuteAsync("INSERT INTO dbo.Customer(GlobalPersonId) VALUES(@customer)", new { customer });

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        var connectionString = db.ConnectionString;
        app.MapMethods("/fixture/shop", ["GET", "POST"], async Task<IResult> (HttpContext context) =>
        {
            // This header identifies fixture actors only. No application endpoints use it.
            if (!Guid.TryParse(context.Request.Headers["X-Test-Person"], out var personId))
                return Results.Unauthorized();

            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(context.RequestAborted);
            var write = HttpMethods.IsPost(context.Request.Method);
            if (!await ShopStaffAuthorization.HasRoleAsync(connection, personId, write ? "Owner" : "Viewer",
                    context.RequestAborted))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            if (write)
            {
                await using var tx = await connection.BeginTransactionAsync(context.RequestAborted);
                await RenameAndAuditAsync(connection, tx, context.RequestAborted);
                await tx.CommitAsync(context.RequestAborted);
            }
            return Results.Ok();
        });
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();

        foreach (var person in new[] { customer, foreignOwner, inactive, fakeOwner })
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, await CallAsync(HttpMethod.Get, person));
            Assert.AreEqual(HttpStatusCode.Forbidden, await CallAsync(HttpMethod.Post, person));
        }
        foreach (var person in staff.Select(row => row.personId).Append(viewer))
        {
            Assert.AreEqual(HttpStatusCode.OK, await CallAsync(HttpMethod.Get, person));
            Assert.AreEqual(HttpStatusCode.Forbidden, await CallAsync(HttpMethod.Post, person));
        }
        Assert.IsFalse(await ShopStaffAuthorization.HasRoleAsync(db, staff[0].personId, staff[0].role, Ct));
        Assert.AreEqual(OriginalName, await NameAsync(db));
        Assert.AreEqual(0, await AuditCountAsync(db));

        Assert.AreEqual(HttpStatusCode.OK, await CallAsync(HttpMethod.Get, Owner));
        Assert.AreEqual(HttpStatusCode.OK, await CallAsync(HttpMethod.Post, Owner));
        Assert.AreEqual(Renamed, await NameAsync(db));
        Assert.AreEqual(1, await AuditCountAsync(db));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT EXISTS (
                SELECT 1 FROM dbo.DocumentAudit WHERE EntityType='Shop' AND EntityId=@shopKey
                    AND Action='Rename' AND OperatorId=@owner AND OccurredOnUtc IS NOT NULL
                    AND jsonb_typeof(BeforeJson)='object' AND BeforeJson->>'Name'=@before
                    AND jsonb_typeof(AfterJson)='object' AND AfterJson->>'Name'=@after
            )
            """, new { shopKey = ShopKey, owner = Owner, before = OriginalName, after = Renamed }));

        async Task<HttpStatusCode> CallAsync(HttpMethod method, Guid person)
        {
            using var request = new HttpRequestMessage(method, "/fixture/shop");
            request.Headers.Add("X-Test-Person", person.ToString());
            using var response = await client.SendAsync(request, Ct);
            return response.StatusCode;
        }
    });

    [TestMethod]
    public Task RollbackDiscardsBusinessChangeAndAuditTogether() => WithDatabaseAsync(async db =>
    {
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            await RenameAndAuditAsync(db, tx, Ct);
            Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit", transaction: tx));
            await tx.RollbackAsync(Ct);
        }

        Assert.AreEqual(OriginalName, await NameAsync(db));
        Assert.AreEqual(0, await AuditCountAsync(db));
    });

    [TestMethod]
    public Task AuditFailureDoesNotCommitBusinessChange() => WithDatabaseAsync(async db =>
    {
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET Name='Uncommitted' WHERE Id=1", transaction: tx);
            var error = await Assert.ThrowsExactlyAsync<PostgresException>(() =>
                ShopAuditWriter.WriteAsync(db, tx, "Shop", ShopKey, new string('x', 31), Owner, null, null, Ct));
            Assert.AreEqual("22001", error.SqlState);
            await tx.RollbackAsync(Ct);
        }

        Assert.AreEqual(OriginalName, await NameAsync(db));
        Assert.AreEqual(0, await AuditCountAsync(db));
    });

    [TestMethod]
    public Task AuditSupportsMissingSnapshotsAndSystemOperator() => WithDatabaseAsync(async db =>
    {
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            await ShopAuditWriter.WriteAsync(db, tx, "Shop", ShopKey, "SystemAction", null, null, null, Ct);
            await tx.CommitAsync(Ct);
        }
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT OperatorId IS NULL AND BeforeJson IS NULL AND AfterJson IS NULL FROM dbo.DocumentAudit
            """));
    });

    private static async Task RenameAndAuditAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct)
    {
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.ShopInstance SET Name=@name WHERE Id=1",
            new { name = Renamed }, tx, cancellationToken: ct));
        await ShopAuditWriter.WriteAsync(db, tx, "Shop", ShopKey, "Rename", Owner,
            new { Name = OriginalName }, new { Name = Renamed }, ct);
    }

    private static Task<string> NameAsync(NpgsqlConnection db) =>
        db.ExecuteScalarAsync<string>("SELECT Name FROM dbo.ShopInstance WHERE Id=1")!;

    private static Task<int> AuditCountAsync(NpgsqlConnection db) =>
        db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit");

    private static async Task<MigrationRow[]> MigrationRowsAsync(NpgsqlConnection db) =>
        (await db.QueryAsync<MigrationRow>("SELECT Version, Name, Checksum, AppliedOnUtc FROM dbo.SchemaMigration ORDER BY Version")).ToArray();

    private async Task WithDatabaseAsync(Func<NpgsqlConnection, Task> test, bool startAtVersionTwo = false)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated PostgreSQL audit tests.");

        var database = "eshop_p007_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = "postgres", Pooling = false, PersistSecurityInfo = true
        };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync(Ct);
        await admin.ExecuteAsync(new CommandDefinition($"CREATE DATABASE \"{database}\"", cancellationToken: Ct));
        try
        {
            settings.Database = database;
            await using var db = new NpgsqlConnection(settings.ConnectionString);
            await db.OpenAsync(Ct);
            await db.ExecuteAsync(new CommandDefinition(ReadBaseSchema(), cancellationToken: Ct));
            await db.ExecuteAsync("""
                INSERT INTO dbo.DatabaseVersion(Version, Description) VALUES (1, 'Test base schema');
                INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,
                    OwnerUsername,Name,PlatformBaseUrl)
                VALUES(1,@shopKey,1,1,@owner,'owner',@name,'https://platform.test');
                """, new { shopKey = ShopKey, owner = Owner, name = OriginalName });
            if (startAtVersionTwo)
                await ApplyPreviousMigrationsAsync(db);
            else
                await ShopSchemaMigrator.EnsureAsync(db, Ct);
            await test(db);
        }
        finally
        {
            ShopSchemaMigrator.ResetCacheForTests();
            await admin.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }

    private static string ReadBaseSchema()
    {
        var testDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        var path = Path.Combine(testDirectory.Parent!.Parent!.FullName, "ShopHost.Runtime", testDirectory.Name, "ShopHost.Runtime.dll");
        var context = new AssemblyLoadContext("Staff audit base schema", isCollectible: true);
        try
        {
            using var stream = context.LoadFromAssemblyPath(path).GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        finally
        {
            context.Unload();
        }
    }

    private async Task ApplyPreviousMigrationsAsync(NpgsqlConnection db)
    {
        await using var tx = await db.BeginTransactionAsync(Ct);
        await db.ExecuteAsync(new CommandDefinition("""
            CREATE TABLE dbo.SchemaMigration(
                Version int PRIMARY KEY, Name varchar(200) NOT NULL, Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP, AppliedBy varchar(200));
            """, transaction: tx, cancellationToken: Ct));
        var scripts = new[] { "0001_Base.sql", "0002_Inventory.sql" };
        for (var index = 0; index < scripts.Length; index++)
        {
            var name = scripts[index];
            using var resource = typeof(ShopSchemaMigrator).Assembly.GetManifestResourceStream("Shop.Schema." + name)!;
            using var buffer = new MemoryStream();
            await resource.CopyToAsync(buffer, Ct);
            var bytes = buffer.ToArray();
            await db.ExecuteAsync(new CommandDefinition(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'),
                transaction: tx, cancellationToken: Ct));
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.SchemaMigration(Version, Name, Checksum) VALUES(@version, @name, @checksum)
                """, new { version = index + 1, name, checksum = Convert.ToHexStringLower(SHA256.HashData(bytes)) },
                tx, cancellationToken: Ct));
        }
        await tx.CommitAsync(Ct);
    }

    private sealed record MigrationRow(int Version, string Name, string Checksum, DateTime AppliedOnUtc);
}
