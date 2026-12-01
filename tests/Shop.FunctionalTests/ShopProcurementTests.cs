using System.Net;
using System.Net.Http.Json;
using System.Runtime.Loader;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dapper;
using eShop.ServiceDefaults;
using eShop.Shop.API;
using eShop.Suppliers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

[TestClass]
public sealed partial class ShopProcurementTests
{
    private const string Root = "/api/shop/purchases";
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Viewer = Guid.NewGuid();
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;

    [TestMethod]
    public Task MigratesVersionFourAndPreservesOldSupplierWrites() => WithDatabaseAsync(async db =>
    {
        var reference = typeof(ShopSchemaMigrator).Assembly;
        var scripts = reference.GetManifestResourceNames().Where(name => name.StartsWith("Shop.Schema.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();
        await db.ExecuteAsync("""
            CREATE TABLE dbo.SchemaMigration(Version int PRIMARY KEY,Name varchar(200) NOT NULL,Checksum char(64) NOT NULL,
                AppliedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,AppliedBy varchar(200));
            """);
        for (var i = 0; i < 4; i++)
        {
            using var stream = reference.GetManifestResourceStream(scripts[i])!;
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, Ct);
            var script = bytes.ToArray();
            await db.ExecuteAsync(Encoding.UTF8.GetString(script).TrimStart('\uFEFF'));
            await db.ExecuteAsync("INSERT INTO dbo.SchemaMigration(Version,Name,Checksum) VALUES(@Version,@Name,@Checksum)",
                new { Version = i + 1, Name = scripts[i]["Shop.Schema.".Length..], Checksum = Convert.ToHexStringLower(SHA256.HashData(script)) });
        }

        var id = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.CatalogSupplier(Name,Contact,Phone) VALUES('Legacy','Test','000') RETURNING Id");
        var before = await db.QueryAsync<int>("SELECT Version FROM dbo.SchemaMigration ORDER BY Version");
        var result = await ShopSchemaMigrator.EnsureAsync(db, Ct);
        CollectionAssert.AreEqual(ShopSchemaMigrationTests.ExpectedVersions.Where(version => version >= 5).ToArray(), result.AppliedVersions.ToArray());
        ShopSchemaMigrator.ResetCacheForTests();
        Assert.IsEmpty((await ShopSchemaMigrator.EnsureAsync(db, Ct)).AppliedVersions);
        var history = (await db.QueryAsync<string>("SELECT Version || ':' || Name || ':' || Checksum FROM dbo.SchemaMigration ORDER BY Version")).ToArray();
        Assert.HasCount(ShopSchemaMigrationTests.ExpectedVersions.Length, history);
        TestContext.WriteLine($"Before: {string.Join(", ", before)}. After: {string.Join(" | ", history)}");

        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration["ConnectionStrings:shopdb"] = db.ConnectionString;
        var catalog = new ShopCatalogRepository(builder.Configuration, builder.Environment, Options.Create(new ShopStorageOptions()));
        var initial = await catalog.GetSupplierAsync(id, Ct);
        Assert.IsNotNull(initial);
        Assert.AreEqual(0, initial.PaymentTermsDays);
        Assert.AreEqual(0m, initial.CreditLimit);
        Assert.IsTrue(initial.IsActive);
        Assert.IsNull(initial.TaxId);
        await db.ExecuteAsync("""
            UPDATE dbo.CatalogSupplier SET TaxId='TEST',BankName='Fixture Bank',BankAccount='SYNTHETIC',
                PaymentTermsDays=30,CreditLimit=99.1250,Address='Fixture address',Email='fixture@example.invalid',
                IsActive=false WHERE Id=@id
            """, new { id });
        var saved = await catalog.SaveSupplierAsync(id, new SaveSupplier("Legacy edited", "Test", "000",
            "", "", "", "", "", [], initial.Revision), Ct);
        Assert.AreEqual("Legacy edited", saved.Name);
        Assert.AreEqual("TEST", saved.TaxId);
        Assert.AreEqual("Fixture Bank", saved.BankName);
        Assert.AreEqual("SYNTHETIC", saved.BankAccount);
        Assert.AreEqual(30, saved.PaymentTermsDays);
        Assert.AreEqual(99.1250m, saved.CreditLimit);
        Assert.AreEqual("Fixture address", saved.Address);
        Assert.AreEqual("fixture@example.invalid", saved.Email);
        Assert.IsFalse(saved.IsActive);
    });

    [TestMethod]
    public Task DraftTotalsStateMachineReplayAndAuditHaveNoInventoryEffects() => WithApiAsync(async (db, client, input) =>
    {
        var requests = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input)));
        var draft = requests[0];
        Assert.AreEqual(1, requests.Select(row => row.Id).Distinct().Count());
        Assert.AreEqual("PO2026110001", draft.OrderNumber);
        Assert.AreEqual(0, draft.Status);
        Assert.AreEqual(1L, draft.RowVersion);
        Assert.AreEqual("CNY", draft.CurrencyCode);
        Assert.AreEqual("A100", draft.Lines[0].Sku);
        Assert.AreEqual("Fixture A", draft.Lines[0].ProductName);
        Assert.AreEqual(1.4667m, draft.Lines[0].TaxAmount);
        Assert.AreEqual(12.7487m, draft.Lines[0].LineAmount);
        Assert.AreEqual(0m, draft.Lines[1].TaxAmount);
        Assert.AreEqual(13.2820m, draft.Subtotal);
        Assert.AreEqual(1.4667m, draft.TaxAmount);
        Assert.AreEqual(14.7487m, draft.TotalAmount);
        Assert.AreEqual(input.ExpectedDate, draft.ExpectedDate);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PurchaseOrder"));
        await ErrorAsync(client, HttpMethod.Post, Root, 409, "duplicate_request", input with { Remark = "Different" });

        var path = $"{Root}/{draft.Id}";
        await ErrorAsync(client, HttpMethod.Post, path + "/approve", 409, "invalid_status", new ShopPurchaseOrderTransitionRequest(1), "early");
        var update = new ShopPurchaseOrderUpdateRequest(1, input.SupplierId, input.WarehouseId, input.OrderDate,
            input.ExpectedDate, "Edited", input.Lines);
        var edited = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Put, path, update);
        Assert.AreEqual(2L, edited.RowVersion);
        Assert.AreEqual(2L, (await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Put, path, update)).RowVersion);
        await ErrorAsync(client, HttpMethod.Put, path, 409, "row_version_conflict", update with { Remark = "Conflicting edit" });
        var submit = new ShopPurchaseOrderTransitionRequest(2);
        var submitted = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, path + "/submit", submit, "submit");
        Assert.AreEqual(1, submitted.Status);
        await ErrorAsync(client, HttpMethod.Put, path, 409, "invalid_status", update with { RowVersion = 3 });
        var approve = new ShopPurchaseOrderTransitionRequest(3);
        await ErrorAsync(client, HttpMethod.Post, path + "/approve", 403, "forbidden", approve, "approve", Viewer);
        var approved = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, path + "/approve", approve, "approve");
        Assert.AreEqual(2, approved.Status);
        Assert.IsNotNull(approved.ApprovedOnUtc);
        Assert.AreEqual(Owner, await db.ExecuteScalarAsync<Guid>("SELECT ApprovedBy FROM dbo.PurchaseOrder WHERE Id=@Id", new { draft.Id }));
        Assert.AreEqual(2, (await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Get, path, actor: Viewer)).Status);

        var list = await ReadAsync<ShopPurchaseOrderPage>(client, HttpMethod.Get,
            $"{Root}?status=2&supplierId={input.SupplierId}&warehouseId={input.WarehouseId}&search=fixture&pageSize=1", actor: Viewer);
        Assert.AreEqual(draft.Id, list.Data.Single().Id);
        Assert.AreEqual(1L, list.Count);
        var secondPage = await ReadAsync<ShopPurchaseOrderPage>(client, HttpMethod.Get, $"{Root}?pageIndex=1&pageSize=1", actor: Viewer);
        Assert.IsEmpty(secondPage.Data);
        Assert.AreEqual(1L, secondPage.Count);
        Assert.IsEmpty((await ReadAsync<ShopPurchaseOrderPage>(client, HttpMethod.Get, $"{Root}?status=6")).Data);

        var closed = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, path + "/close", new ShopPurchaseOrderTransitionRequest(4), "close");
        Assert.AreEqual(5, closed.Status);
        Assert.AreEqual(2, (await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, path + "/approve", approve, "approve")).Status);
        await ErrorAsync(client, HttpMethod.Post, path + "/approve", 409, "duplicate_request", approve with { Reason = "Changed" }, "approve");
        Assert.AreEqual(0, (await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input)).Status);
        var other = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input with { PurchaseOrderKey = Guid.NewGuid() });
        var cancelled = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, $"{Root}/{other.Id}/cancel",
            new ShopPurchaseOrderTransitionRequest(1, "Fixture cancellation"), "cancel");
        Assert.AreEqual(6, cancelled.Status);
        await db.ExecuteAsync("DELETE FROM dbo.ShopOperationRequest WHERE Operation='PurchaseOrderCreate' AND RequestKey=@key",
            new { key = input.PurchaseOrderKey.ToString("D") });
        await ErrorAsync(client, HttpMethod.Post, Root, 409, "duplicate_request", input);

        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryBalance"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.AccountsPayable"));
        var audit = (await db.QueryAsync<Audit>("""
            SELECT Action,OperatorId,(BeforeJson->>'Status')::int BeforeStatus,(AfterJson->>'Status')::int AfterStatus,
                AfterJson->>'OrderNumber' OrderNumber FROM dbo.DocumentAudit WHERE EntityType='PurchaseOrder' ORDER BY Id
            """)).ToArray();
        CollectionAssert.AreEqual(new[] { "Create", "Update", "Submit", "Approve", "Close", "Create", "Cancel" },
            audit.Select(row => row.Action).ToArray());
        Assert.IsTrue(audit.All(row => row.OperatorId == Owner));
        CollectionAssert.AreEqual(new int?[] { null, 0, 0, 1, 2, null, 0 }, audit.Select(row => row.BeforeStatus).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 0, 1, 2, 5, 0, 6 }, audit.Select(row => row.AfterStatus).ToArray());
        TestContext.WriteLine("Draft API: " + JsonSerializer.Serialize(draft));
        TestContext.WriteLine("Approved API: " + JsonSerializer.Serialize(approved));
        TestContext.WriteLine("Audit: " + JsonSerializer.Serialize(audit));
    });

    [TestMethod]
    public Task InvalidInputsShopModesAndCrossShopRolesAreRejected() => WithApiAsync(async (db, client, input) =>
    {
        await ErrorAsync(client, HttpMethod.Post, Root, 400, "validation_error", input with { PurchaseOrderKey = Guid.Empty });
        await ErrorAsync(client, HttpMethod.Post, Root, 400, "validation_error", input with { Lines = [] });
        await ErrorAsync(client, HttpMethod.Post, Root, 400, "validation_error", input with { Lines = [input.Lines[0], input.Lines[0]] });
        await ErrorAsync(client, HttpMethod.Post, Root, 400, "validation_error", input with { Lines = [input.Lines[0] with { ProductId = long.MaxValue }] });
        await ErrorAsync(client, HttpMethod.Post, Root, 400, "validation_error", input with { Lines = [input.Lines[0] with { Quantity = 0.00001m }] });
        await ErrorAsync(client, HttpMethod.Get, Root + "?pageSize=bad", 400, "validation_error");
        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(input));
        var spoofed = serialized.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
        spoofed.Add("TotalAmount", 0.01m);
        await ErrorAsync(client, HttpMethod.Post, Root, 400, "validation_error", spoofed);
        await db.ExecuteAsync("UPDATE dbo.Product SET Deleted=true WHERE Id=@id", new { id = input.Lines[0].ProductId });
        await ErrorAsync(client, HttpMethod.Post, Root, 400, "validation_error", input);
        await db.ExecuteAsync("UPDATE dbo.Product SET Deleted=false; UPDATE dbo.CatalogSupplier SET IsActive=false");
        await ErrorAsync(client, HttpMethod.Post, Root, 409, "supplier_inactive", input);
        await db.ExecuteAsync("UPDATE dbo.CatalogSupplier SET IsActive=true; UPDATE dbo.Warehouse SET IsActive=false");
        await ErrorAsync(client, HttpMethod.Post, Root, 409, "warehouse_inactive", input);
        await db.ExecuteAsync("UPDATE dbo.Warehouse SET IsActive=true; UPDATE dbo.ShopInstance SET InventoryEnabled=false");
        await ErrorAsync(client, HttpMethod.Post, Root, 409, "inventory_not_enabled", input);
        using(var history=await SendAsync(client,HttpMethod.Get,Root,null,null,Viewer))Assert.AreEqual(HttpStatusCode.OK,history.StatusCode);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=true");
        var draft = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input);
        var path = $"{Root}/{draft.Id}";
        await ErrorAsync(client, HttpMethod.Post, path + "/submit", 400, "validation_error", new ShopPurchaseOrderTransitionRequest(1));
        foreach (var mode in new[] { 1, 2 })
        {
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=@mode", new { mode });
            await ErrorAsync(client, HttpMethod.Post, Root, 423, "shop_write_paused", input);
            await ErrorAsync(client, HttpMethod.Post, path + "/submit", 423, "shop_write_paused",
                new ShopPurchaseOrderTransitionRequest(1), "blocked");
        }
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0");
        await ErrorAsync(client, HttpMethod.Get, path, 403, "forbidden", actor: Guid.NewGuid());
        await ErrorAsync(client, HttpMethod.Post, Root, 403, "forbidden", input, actor: Viewer);
        await ErrorAsync(client, HttpMethod.Get, Root + "/999", 404, "not_found", actor: Viewer);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PurchaseOrder"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOperationRequest"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit"));
    });

    [TestMethod]
    public Task ViewersCanReadPurchasesInBothMaintenanceModes() => WithApiAsync(async (db, client, input) =>
    {
        var draft = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input);
        var path = $"{Root}/{draft.Id}";
        var update = new ShopPurchaseOrderUpdateRequest(draft.RowVersion, input.SupplierId, input.WarehouseId,
            input.OrderDate, input.ExpectedDate, "Blocked edit", input.Lines);
        foreach (var mode in new[] { 1, 2 })
        {
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=@mode", new { mode });
            var page = await ReadAsync<ShopPurchaseOrderPage>(client, HttpMethod.Get, Root, actor: Viewer);
            Assert.AreEqual(draft.Id, page.Data.Single().Id);
            var detail = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Get, path, actor: Viewer);
            Assert.HasCount(draft.Lines.Length, detail.Lines);
            await ErrorAsync(client, HttpMethod.Post, Root, 423, "shop_write_paused", input with { PurchaseOrderKey = Guid.NewGuid() });
            await ErrorAsync(client, HttpMethod.Put, path, 423, "shop_write_paused", update);
        }
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false");
        await ErrorAsync(client, HttpMethod.Get, Root, 409, "inventory_not_enabled", actor: Viewer);
        await ErrorAsync(client, HttpMethod.Get, path, 409, "inventory_not_enabled", actor: Viewer);
        Assert.AreEqual(draft.RowVersion, await db.ExecuteScalarAsync<long>("SELECT RowVersion FROM dbo.PurchaseOrder"));
    });

    [TestMethod]
    public Task ReferencedSupplierDeleteReturnsConflictAndPreservesRelatedRows() => WithApiAsync(async (db, client, input) =>
    {
        var draft = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input);
        await db.ExecuteAsync("""
            INSERT INTO dbo.CatalogSupplierProduct(SupplierId,ProductId) VALUES(@SupplierId,@ProductId);
            INSERT INTO dbo.CatalogSupplierDocument(SupplierId,Kind,FileName,ContentType,Data)
            VALUES(@SupplierId,'business-license','fixture.pdf','application/pdf',decode('00','hex'));
            """, new { input.SupplierId, input.Lines[0].ProductId });
        await ErrorAsync(client, HttpMethod.Delete, $"/api/catalog/suppliers/{input.SupplierId}?revision=1",
            409, "supplier_in_use");
        Assert.AreEqual(input.SupplierId, await db.ExecuteScalarAsync<long>(
            "SELECT SupplierId FROM dbo.PurchaseOrder WHERE Id=@Id", new { draft.Id }));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT EXISTS(SELECT 1 FROM dbo.CatalogSupplier WHERE Id=@SupplierId)
               AND EXISTS(SELECT 1 FROM dbo.CatalogSupplierProduct WHERE SupplierId=@SupplierId)
               AND EXISTS(SELECT 1 FROM dbo.CatalogSupplierDocument WHERE SupplierId=@SupplierId)
            """, new { input.SupplierId }));
        var unused = await db.ExecuteScalarAsync<long>(
            "INSERT INTO dbo.CatalogSupplier(Name,Contact,Phone) VALUES('Unused','Test','000') RETURNING Id");
        using var deleted = await SendAsync(client, HttpMethod.Delete, $"/api/catalog/suppliers/{unused}?revision=1",
            null, null, Owner);
        Assert.AreEqual(HttpStatusCode.NoContent, deleted.StatusCode);
    });

    [TestMethod]
    public Task InactiveReferencesBlockProgressButAllowCancelAndClose() => WithApiAsync(async (db, client, input) =>
    {
        var first = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input);
        var second = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input with { PurchaseOrderKey = Guid.NewGuid() });
        var firstPath = $"{Root}/{first.Id}";
        var secondPath = $"{Root}/{second.Id}";
        var submit = new ShopPurchaseOrderTransitionRequest(first.RowVersion);
        await db.ExecuteAsync("UPDATE dbo.CatalogSupplier SET IsActive=false");
        await ErrorAsync(client, HttpMethod.Post, firstPath + "/submit", 409, "supplier_inactive", submit, "first-submit");
        Assert.AreEqual(6, (await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, firstPath + "/cancel",
            submit, "cancel-inactive")).Status);

        await db.ExecuteAsync("UPDATE dbo.CatalogSupplier SET IsActive=true");
        var submitted = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, secondPath + "/submit",
            new ShopPurchaseOrderTransitionRequest(second.RowVersion), "second-submit");
        var approve = new ShopPurchaseOrderTransitionRequest(submitted.RowVersion);
        await db.ExecuteAsync("UPDATE dbo.Warehouse SET IsActive=false");
        await ErrorAsync(client, HttpMethod.Post, secondPath + "/approve", 409, "warehouse_inactive", approve, "approve");
        await db.ExecuteAsync("UPDATE dbo.Warehouse SET IsActive=true");
        var approved = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, secondPath + "/approve", approve, "approve");
        Assert.AreEqual(2, approved.Status);

        await db.ExecuteAsync("UPDATE dbo.CatalogSupplier SET IsActive=false; UPDATE dbo.Warehouse SET IsActive=false");
        Assert.AreEqual(5, (await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, secondPath + "/close",
            new ShopPurchaseOrderTransitionRequest(approved.RowVersion), "close-inactive")).Status);
    });

    [TestMethod]
    public Task SubmittedDraftCanCancelAndReceivedOrdersCanClose() => WithApiAsync(async (db, client, input) =>
    {
        foreach (var (source, action, target) in new[] { (1, "cancel", 6), (3, "close", 5), (4, "close", 5) })
        {
            var draft = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, Root, input with { PurchaseOrderKey = Guid.NewGuid() });
            if (source == 1)
                await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, $"{Root}/{draft.Id}/submit",
                    new ShopPurchaseOrderTransitionRequest(draft.RowVersion), "submit-before-cancel");
            else
                // P1-02 owns the transitions into partial and full receipt states.
                await db.ExecuteAsync("UPDATE dbo.PurchaseOrder SET Status=@source,RowVersion=RowVersion+1 WHERE Id=@Id",
                    new { source, draft.Id });

            var path = $"{Root}/{draft.Id}/{action}";
            await ErrorAsync(client, HttpMethod.Post, path, 409, "row_version_conflict",
                new ShopPurchaseOrderTransitionRequest(1), $"stale-{source}");
            var result = await ReadAsync<ShopPurchaseOrder>(client, HttpMethod.Post, path,
                new ShopPurchaseOrderTransitionRequest(2), $"valid-{source}");
            Assert.AreEqual(target, result.Status);
            await ErrorAsync(client, HttpMethod.Post, path, 409, "invalid_status",
                new ShopPurchaseOrderTransitionRequest(result.RowVersion), $"terminal-{source}");
        }
    });

    [TestMethod]
    public Task AllHostsMountProcurementAndHostedPutChecksTheTargetShop() => WithDatabaseAsync(async db =>
    {
        await ShopSchemaMigrator.EnsureAsync(db, Ct);
        var shopKey = Guid.NewGuid();
        await SeedShopAsync(db, 1, shopKey, Owner);
        var cashier = Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@cashier,'Cashier')", new { cashier });
        var input = await SeedPurchaseAsync(db);
        ShopCapabilitiesDto? baseline = null;
        foreach (var host in new[] { "Shop.API", "ShopAdmin.API", "ShopHost.Runtime" })
        {
            var assembly = HostAssembly(host);
            var marker = assembly.GetType("eShop.Shop.API.ShopCatalogRepository", throwOnError: true)!;
            var deps = Path.Combine(AppContext.BaseDirectory, host + ".deps.json");
            if (!File.Exists(deps))
                File.Copy(Path.ChangeExtension(HostPath(host), ".deps.json"), deps);
            var variable = "ASPNETCORE_TEST_CONTENTROOT_" + host.ToUpperInvariant().Replace('.', '_');
            var previous = Environment.GetEnvironmentVariable(variable);
            Environment.SetEnvironmentVariable(variable, Path.GetDirectoryName(HostPath(host)));
            try
            {
                using var factory = (IProcurementHost)Activator.CreateInstance(
                    typeof(ProcurementHost<>).MakeGenericType(marker), db.ConnectionString)!;
                using var client = factory.CreateClient();
                AssertRoutes(factory.Services, "", hosted: false);
                baseline ??= await ReadAsync<ShopCapabilitiesDto>(client, HttpMethod.Get, "/api/shop/capabilities");
                Assert.AreEqual(baseline, await ReadAsync<ShopCapabilitiesDto>(client, HttpMethod.Get, "/api/shop/capabilities"), host);
                Assert.IsEmpty((await ReadAsync<ShopPurchaseOrderPage>(client, HttpMethod.Get, Root, actor: Viewer)).Data);
                await AssertFundsHostAsync(client, "", cashier);
                Assert.IsEmpty((await ReadAsync<ShopGrossProfitPage<ShopGrossProfitOrder>>(client, HttpMethod.Get,
                    "/api/shop/reports/gross-profit/orders", actor: Viewer)).Items);
                var refundOrder = await SeedRefundOrderAsync(db);
                await ReadRefundAsync(client, Refund(shopKey, refundOrder.Key, 1));
                var settlement = SettlementPush(shopKey, refundOrder.Key);
                await ReadSettlementAsync(client, settlement);
                Assert.AreEqual(settlement.SettlementKey, (await ReadAsync<ShopSettlementDetail>(client, HttpMethod.Get,
                    $"{SettlementRoot}/{settlement.SettlementKey}", actor: cashier)).Settlement.SettlementKey);
            }
            finally { Environment.SetEnvironmentVariable(variable, previous); }
        }

        var database = db.Database;
        var prefix = database[..^"_0000000001".Length];
        var otherName = prefix + "_0000000002";
        var platformName = prefix + "_platform";
        var storage = Path.Combine(Path.GetTempPath(), database);
        var otherOwner = Guid.NewGuid();
        var otherKey = Guid.NewGuid();
        string Connection(string name) => new NpgsqlConnectionStringBuilder(db.ConnectionString) { Database = name }.ConnectionString;
        await using var admin = new NpgsqlConnection(Connection("postgres"));
        await admin.OpenAsync(Ct);
        try
        {
            await admin.ExecuteAsync($"""CREATE DATABASE "{otherName}" """);
            await admin.ExecuteAsync($"""CREATE DATABASE "{platformName}" """);
            await using (var other = new NpgsqlConnection(Connection(otherName)))
            {
                await other.OpenAsync(Ct);
                await other.ExecuteAsync(ReadBaseSchema());
                await ShopSchemaMigrator.EnsureAsync(other, Ct);
                await SeedShopAsync(other, 2, otherKey, otherOwner);
            }
            var assembly = HostAssembly("PlatformAdmin.API");
            assembly.GetType("eShop.PlatformAdmin.API.PlatformDatabase")!.GetMethod("ConfigureMappings")!.Invoke(null, null);
            using (var stream = assembly.GetManifestResourceStream("PlatformAdmin.API.Schema.sql")!)
            using (var reader = new StreamReader(stream))
            await using (var platform = new NpgsqlConnection(Connection(platformName)))
            {
                await platform.ExecuteAsync(await reader.ReadToEndAsync(Ct));
                await platform.ExecuteAsync("""
                    INSERT INTO dbo.Person(PersonGuid,Username,PasswordFormatId,IsTaxExempt,Active,Deleted,
                        Star,IsSystemAccount,CreatedOnUtc,LastActivityDateUtc)
                    SELECT id,id::text,1,false,true,false,0,false,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP
                    FROM unnest(ARRAY[@owner,@otherOwner]::uuid[]) id;
                    INSERT INTO dbo.Shop(Id,Name,State,OwnerId,ShopCategoryId,StorageId,Url,SslEnabled,AddressId,
                        ShopInstanceKey,DatabaseName,DatabaseProvisioningStatus)
                    SELECT shop.Id,'Fixture',1,p.Id,1,1,'https://shop.test/' || shop.Id,false,1,shop.Key,shop.Db,2
                    FROM (VALUES (1,@owner,@shopKey,@database),(2,@otherOwner,@otherKey,@otherName)) shop(Id,Owner,Key,Db)
                    JOIN dbo.Person p ON p.PersonGuid=shop.Owner;
                    """, new { owner = Owner, otherOwner, shopKey, otherKey, database, otherName });
            }

            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:platformdb"] = Connection(platformName), ["Identity:Url"] = "https://identity.test",
                ["ShopProvisioning:DatabasePrefix"] = prefix, ["ShopProvisioning:StorageRoot"] = storage,
                ["RefundCallbacks:ShopSecret"] = RefundTestSecret,
                ["SettlementCallbacks:ShopSecret"] = SettlementTestSecret
            });
            builder.Services.AddSingleton(assembly.GetType("eShop.PlatformAdmin.API.PlatformAdminRepository")!);
            builder.Services.AddSingleton(assembly.GetType("eShop.PlatformAdmin.API.HostedShopRuntime")!);
            builder.Services.AddOwnedResourceAuthorization();
            builder.Services.AddHttpClient("PlatformMessageAccess").ConfigurePrimaryHttpMessageHandler(() => new ActiveSession());
            AddAuthentication(builder.Services);
            builder.Services.AddAuthorizationBuilder().AddPolicy("PlatformAdmin", SystemAdministrator.ConfigurePolicy)
                .AddPolicy("ShopApplicant", policy => policy.RequireAuthenticatedUser().RequireClaim("scope", "shops")
                    .RequireAssertion(context => context.User.IsInRole("Registered") && !context.User.IsInRole("Guests")));
            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            assembly.GetType("eShop.PlatformAdmin.API.HostedShopEndpoints")!.GetMethod("MapHostedShops")!.Invoke(null, [app]);
            await app.StartAsync(Ct);

            AssertRoutes(app.Services, "/api/hosted-shops/{shopId:int}", hosted: true);
            using var hosted = app.GetTestClient();
            const string first = "/api/hosted-shops/1";
            const string second = "/api/hosted-shops/2";
            await AssertFundsHostAsync(hosted, first, cashier);
            const string profitOrders = "/api/shop/reports/gross-profit/orders";
            Assert.IsEmpty((await ReadAsync<ShopGrossProfitPage<ShopGrossProfitOrder>>(hosted, HttpMethod.Get,
                first + profitOrders, actor: Viewer)).Items);
            await ErrorAsync(hosted, HttpMethod.Get, second + profitOrders, 403, "forbidden", actor: Viewer);
            var hostedRefundOrder = await SeedRefundOrderAsync(db);
            var hostedRefund = Refund(shopKey, hostedRefundOrder.Key, 1);
            await ReadRefundAsync(hosted, hostedRefund, first + RefundPath);
            using (var wrongShop = await SendRefundAsync(hosted, hostedRefund, second + RefundPath))
                Assert.AreEqual(HttpStatusCode.Conflict, wrongShop.StatusCode);
            var hostedSettlement = SettlementPush(shopKey, hostedRefundOrder.Key);
            await ReadSettlementAsync(hosted, hostedSettlement, first + SettlementCallback);
            using (var wrongShop = await SendSettlementAsync(hosted, hostedSettlement, second + SettlementCallback))
                Assert.AreEqual(HttpStatusCode.Conflict, wrongShop.StatusCode);
            await ErrorAsync(hosted, HttpMethod.Get, second + SettlementRoot, 403, "forbidden", actor: cashier);
            await ErrorAsync(hosted, HttpMethod.Get, second + Funds + "/accounts", 403, "forbidden");
            Assert.AreEqual(baseline, await ReadAsync<ShopCapabilitiesDto>(hosted, HttpMethod.Get, first + "/api/shop/capabilities"));
            var draft = await ReadAsync<ShopPurchaseOrder>(hosted, HttpMethod.Post, first + Root, input);
            var update = new ShopPurchaseOrderUpdateRequest(draft.RowVersion, input.SupplierId, input.WarehouseId,
                input.OrderDate, input.ExpectedDate, "Hosted edit", input.Lines);
            var path = first + Root + "/" + draft.Id;
            Assert.AreEqual(2L, (await ReadAsync<ShopPurchaseOrder>(hosted, HttpMethod.Put, path, update)).RowVersion);
            Assert.AreEqual("Hosted edit", (await ReadAsync<ShopPurchaseOrder>(hosted, HttpMethod.Get, path, actor: Viewer)).Remark);
            await ErrorAsync(hosted, HttpMethod.Put, path, 403, "forbidden", update, actor: Viewer);
            await ErrorAsync(hosted, HttpMethod.Get, second + Root, 403, "forbidden");
            await ErrorAsync(hosted, HttpMethod.Get, path, 403, "forbidden", actor: otherOwner);
            Assert.IsEmpty((await ReadAsync<ShopPurchaseOrderPage>(hosted, HttpMethod.Get, second + Root, actor: otherOwner)).Data);
            var submitted = await ReadAsync<ShopPurchaseOrder>(hosted, HttpMethod.Post, path + "/submit",
                new ShopPurchaseOrderTransitionRequest(2), "hosted-submit");
            var approved = await ReadAsync<ShopPurchaseOrder>(hosted, HttpMethod.Post, path + "/approve",
                new ShopPurchaseOrderTransitionRequest(submitted.RowVersion), "hosted-approve");
            var receiptInput = new ShopGoodsReceiptCreateRequest(Guid.NewGuid(),
                [new(approved.Lines[0].Id, approved.Lines[0].Quantity)]);
            await ErrorAsync(hosted, HttpMethod.Post, first + ReceiptCreatePath(draft.Id), 403, "forbidden",
                receiptInput, actor: Viewer);
            var receipt = await ReadAsync<ShopGoodsReceipt>(hosted, HttpMethod.Post,
                first + ReceiptCreatePath(draft.Id), receiptInput);
            await ErrorAsync(hosted, HttpMethod.Post, second + ReceiptPostPath(receipt.Id), 403, "forbidden",
                key: "hosted-post");
            var posted = await ReadAsync<ShopGoodsReceipt>(hosted, HttpMethod.Post,
                first + ReceiptPostPath(receipt.Id), key: "hosted-post");
            Assert.IsNotNull(posted.Payable);
            Assert.AreEqual(3, posted.PurchaseOrderStatus);
            var returnInput = new ShopPurchaseReturnCreateRequest(Guid.NewGuid(),
                [new(posted.Lines[0].Id, posted.Lines[0].Quantity)]);
            await ErrorAsync(hosted, HttpMethod.Post, first + ReturnCreatePath(posted.Id), 403, "forbidden",
                returnInput, actor: Viewer);
            var returnDraft = await ReadAsync<ShopPurchaseReturn>(hosted, HttpMethod.Post,
                first + ReturnCreatePath(posted.Id), returnInput);
            await ErrorAsync(hosted, HttpMethod.Post, second + ReturnPostPath(returnDraft.Id), 403, "forbidden", key: "hosted-return");
            var returned = await ReadAsync<ShopPurchaseReturn>(hosted, HttpMethod.Post,
                first + ReturnPostPath(returnDraft.Id), key: "hosted-return");
            Assert.AreEqual(-posted.TotalAmount, returned.Payable?.Amount);
            await db.ExecuteAsync("UPDATE dbo.Product SET TrackInventory=true");
            var target = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Warehouse(Code,Name) VALUES('HOSTED-DEST','Destination') RETURNING Id");
            var countInput = new ShopStocktakeCreateRequest(Guid.NewGuid(), input.WarehouseId,
                [new(returned.Lines[0].ProductId, 2, 5)]);
            await ErrorAsync(hosted, HttpMethod.Post, first + Stocktakes, 403, "forbidden", countInput, actor: Viewer);
            var count = await ReadAsync<ShopStocktakeDocument>(hosted, HttpMethod.Post, first + Stocktakes, countInput);
            await ReadAsync<ShopStocktakeDocument>(hosted, HttpMethod.Post, $"{first}{Stocktakes}/{count.Id}/post", key: "hosted-count");
            var transfer = await ReadAsync<ShopStockTransferDocument>(hosted, HttpMethod.Post, first + Transfers,
                new ShopStockTransferCreateRequest(Guid.NewGuid(), input.WarehouseId, target, [new(returned.Lines[0].ProductId, 1)]));
            await ErrorAsync(hosted, HttpMethod.Post, $"{second}{Transfers}/{transfer.Id}/post", 403, "forbidden", key: "hosted-transfer");
            await ReadAsync<ShopStockTransferDocument>(hosted, HttpMethod.Post, $"{first}{Transfers}/{transfer.Id}/post", key: "hosted-transfer");
            var summary = await ReadAsync<ShopInventoryReportPage<ShopStockSummaryRow>>(hosted, HttpMethod.Get,
                first + Reports + "/stock-summary", actor: Viewer);
            Assert.AreEqual(2m, summary.Data.Sum(row => row.ClosingQuantity));
            Assert.AreEqual(4, await db.ExecuteScalarAsync<int>("""
                SELECT count(*) FROM dbo.Voucher WHERE SourceType IN ('GoodsReceipt','PurchaseReturn','Stocktake','StockTransfer')
                    AND Status=1 AND TotalDebit=TotalCredit
                """));
            var payables = await ReadAsync<ShopInventoryReportPage<ShopPayableRow>>(hosted, HttpMethod.Get,
                first + "/api/shop/payables", actor: Viewer);
            Assert.HasCount(2, payables.Data);
            Assert.AreEqual(0m, payables.Data.Sum(row => row.Amount));
            using var discovery = await SendAsync(hosted, HttpMethod.Get, "/api/shops/directory?operations=true", null, null, Viewer);
            Assert.AreEqual(HttpStatusCode.OK, discovery.StatusCode, await discovery.Content.ReadAsStringAsync(Ct));
            using var directory = JsonDocument.Parse(await discovery.Content.ReadAsStringAsync(Ct));
            Assert.AreEqual(1, directory.RootElement.GetArrayLength());
            Assert.AreEqual(1, directory.RootElement[0].GetProperty("id").GetInt32());
            TestContext.WriteLine("Four hosts matched; hosted G9 chain produced positive/negative payables, reports and role-filtered shop discovery.");
        }
        finally
        {
            await admin.ExecuteAsync($"""DROP DATABASE IF EXISTS "{platformName}" WITH (FORCE)""");
            await admin.ExecuteAsync($"""DROP DATABASE IF EXISTS "{otherName}" WITH (FORCE)""");
            if (Directory.Exists(storage))
                Directory.Delete(storage, recursive: true);
        }
    });

    private static void AssertRoutes(IServiceProvider services, string prefix, bool hosted)
    {
        var endpoints = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.StartsWith(prefix + Root, StringComparison.Ordinal)
                || endpoint.RoutePattern.RawText.StartsWith(prefix + "/api/shop/purchase-receipts/", StringComparison.Ordinal)
                || endpoint.RoutePattern.RawText.StartsWith(prefix + "/api/shop/purchase-returns/", StringComparison.Ordinal)
                || endpoint.RoutePattern.RawText.StartsWith(prefix + Stocktakes, StringComparison.Ordinal)
                || endpoint.RoutePattern.RawText.StartsWith(prefix + Transfers, StringComparison.Ordinal)
                || endpoint.RoutePattern.RawText.StartsWith(prefix + Reports, StringComparison.Ordinal)
                || endpoint.RoutePattern.RawText.StartsWith(prefix + "/api/shop/payables", StringComparison.Ordinal)
                || endpoint.RoutePattern.RawText.StartsWith(prefix + "/api/shop/purchasing/", StringComparison.Ordinal)).ToArray();
        var path = prefix + Root;
        CollectionAssert.AreEquivalent(new[]
        {
            "GET " + path, "POST " + path, "GET " + path + "/{id:long}", "PUT " + path + "/{id:long}",
            "POST " + path + "/{id:long}/submit", "POST " + path + "/{id:long}/approve",
            "POST " + path + "/{id:long}/cancel", "POST " + path + "/{id:long}/close",
            "POST " + path + "/{id:long}/receipts", "POST " + prefix + "/api/shop/purchase-receipts/{id:long}/post",
            "POST " + prefix + "/api/shop/purchase-receipts/{id:long}/returns",
            "POST " + prefix + "/api/shop/purchase-returns/{id:long}/post",
            "POST " + prefix + Stocktakes, "POST " + prefix + Stocktakes + "/{id:long}/post",
            "POST " + prefix + Transfers, "POST " + prefix + Transfers + "/{id:long}/post",
            "GET " + prefix + Reports + "/stock-summary", "GET " + prefix + Reports + "/movement",
            "GET " + prefix + Reports + "/low-stock", "GET " + prefix + Reports + "/age",
            "GET " + path + "/{parentId:long}/receipts",
            "GET " + prefix + "/api/shop/purchase-receipts/{id:long}",
            "GET " + prefix + "/api/shop/purchase-receipts/{parentId:long}/returns",
            "GET " + prefix + "/api/shop/purchase-returns/{id:long}",
            "GET " + prefix + Stocktakes, "GET " + prefix + Stocktakes + "/{id:long}",
            "GET " + prefix + Transfers, "GET " + prefix + Transfers + "/{id:long}",
            "GET " + prefix + "/api/shop/payables", "GET " + prefix + "/api/shop/purchasing/suppliers",
            "GET " + prefix + "/api/shop/purchasing/products"
        }, endpoints.Select(endpoint => endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Single()
            + " " + endpoint.RoutePattern.RawText!.TrimEnd('/')).ToArray());
        foreach (var endpoint in endpoints)
        {
            Assert.IsNotEmpty(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
            if (!hosted)
                continue;
            var metadata = endpoint.Metadata.Single(item => item.GetType().Name == nameof(HostedShopOperationMetadata));
            Assert.AreEqual(endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Single() == "GET" ? "Read" : "Write",
                metadata.GetType().GetProperty("Operation")!.GetValue(metadata)!.ToString());
        }
    }

    private static Task SeedShopAsync(NpgsqlConnection db, int shop, Guid key, Guid owner) =>
        db.ExecuteAsync("""
            INSERT INTO dbo.DatabaseVersion(Version,Description) VALUES(1,'Fixture');
            INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,
                OwnerUsername,Name,PlatformBaseUrl,InventoryEnabled)
            VALUES(1,@key,@shop,1,@owner,'owner','Fixture shop','https://platform.test',true);
            INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@viewer,'Viewer');
            """, new { key, shop, owner, viewer = shop == 1 ? Viewer : Guid.NewGuid() });

    private static async Task<ShopPurchaseOrderCreateRequest> SeedPurchaseAsync(NpgsqlConnection db)
    {
        var supplier = await db.ExecuteScalarAsync<long>(
            "INSERT INTO dbo.CatalogSupplier(Name,Contact,Phone) VALUES('Fixture supplier','Test','000') RETURNING Id");
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var products = (await db.QueryAsync<long>("""
            INSERT INTO dbo.Product(Name,Price,StockQuantity,Gtin)
            VALUES ('Fixture A',1,0,'A100'),('Fixture B',1,0,'B100') RETURNING Id
            """)).ToArray();
        return new ShopPurchaseOrderCreateRequest(Guid.NewGuid(), supplier, warehouse,
            new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 20), "Fixture",
            [new(products[0], 1.125m, 11.3323m, 0.13m, 0.0001m), new(products[1], 2, 1, 0)]);
    }

    private static string HostPath(string host)
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        return Path.Combine(output.Parent!.Parent!.FullName, host, output.Name, host + ".dll");
    }

    private static System.Reflection.Assembly HostAssembly(string host) => host == "Shop.API"
        ? typeof(ShopCatalogRepository).Assembly : AssemblyLoadContext.Default.LoadFromAssemblyPath(HostPath(host));

    private static void AddAuthentication(IServiceCollection services) =>
        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = "Fixture";
            options.DefaultChallengeScheme = "Fixture";
            options.DefaultForbidScheme = "Fixture";
        }).AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("Fixture", null);

    private interface IProcurementHost : IDisposable
    {
        IServiceProvider Services { get; }
        HttpClient CreateClient();
    }

    private sealed class ProcurementHost<T>(string connection) : WebApplicationFactory<T>, IProcurementHost where T : class
    {
        HttpClient IProcurementHost.CreateClient() => CreateClient();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:shopdb", connection);
            builder.UseSetting("Identity:IntrospectionSecret", "unused-test-secret");
            builder.UseSetting("Identity:Audience", "shops");
            builder.UseSetting("Identity:Url", "https://identity.test");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:shopdb"] = connection, ["Identity:IntrospectionSecret"] = "unused-test-secret",
                ["Identity:Audience"] = "shops", ["Identity:Url"] = "https://identity.test", ["PlatformRegistry:Url"] = "",
                ["RefundCallbacks:ShopSecret"] = RefundTestSecret,
                ["SettlementCallbacks:ShopSecret"] = SettlementTestSecret
            }));
            builder.ConfigureServices(AddAuthentication);
        }
    }

    private sealed class ActiveSession : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    }

    private Task WithApiAsync(Func<NpgsqlConnection, HttpClient, ShopPurchaseOrderCreateRequest, Task> run,bool sandboxEnabled=false) =>
        WithDatabaseAsync(async db =>
        {
            var repository = new ShopOperationsRepository(db.ConnectionString);
            await ShopSchemaMigrator.EnsureAsync(db, Ct);
            await SeedShopAsync(db, 1, Guid.NewGuid(), Owner);
            var input = await SeedPurchaseAsync(db);

            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            AddAuthentication(builder.Services);
            builder.Services.AddAuthorization();
            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapGroup("").MapHostedShopOperations(_ => repository);
            builder.Configuration["ConnectionStrings:shopdb"] = db.ConnectionString;
            builder.Configuration["Pos:SandboxEnabled"] = sandboxEnabled.ToString();
            var catalog = new ShopCatalogRepository(builder.Configuration, builder.Environment, Options.Create(new ShopStorageOptions()));
            app.MapGroup("/api/catalog/suppliers").RequireAuthorization().MapSupplierOperations(_ => catalog);
            await app.StartAsync(Ct);
            using var client = app.GetTestClient();
            await run(db, client, input);
        });

    private async Task WithDatabaseAsync(Func<NpgsqlConnection, Task> run)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated procurement tests.");
        var name = "eshop_p101_" + Guid.NewGuid().ToString("N")[..12] + "_0000000001";
        var settings = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false, PersistSecurityInfo = true };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync(Ct);
        await admin.ExecuteAsync($"CREATE DATABASE \"{name}\"");
        try
        {
            settings.Database = name;
            await using var db = new NpgsqlConnection(settings.ConnectionString);
            await db.OpenAsync(Ct);
            await db.ExecuteAsync(ReadBaseSchema());
            await run(db);
        }
        finally
        {
            await admin.ExecuteAsync($"DROP DATABASE \"{name}\" WITH (FORCE)");
        }
    }

    private static string ReadBaseSchema()
    {
        var path = HostPath("ShopHost.Runtime");
        var context = new AssemblyLoadContext("Procurement base schema", isCollectible: true);
        try
        {
            using var stream = context.LoadFromAssemblyPath(path).GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        finally { context.Unload(); }
    }

    private async Task<T> ReadAsync<T>(HttpClient client, HttpMethod method, string path, object? body = null,
        string? key = null, Guid? actor = null)
    {
        using var response = await SendAsync(client, method, path, body, key, actor ?? Owner);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private async Task ErrorAsync(HttpClient client, HttpMethod method, string path, int status, string type,
        object? body = null, string? key = null, Guid? actor = null)
    {
        using var response = await SendAsync(client, method, path, body, key, actor ?? Owner);
        Assert.AreEqual(status, (int)response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.AreEqual(type, problem.GetProperty("type").GetString());
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, object? body,
        string? key, Guid actor)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Test-Person", actor.ToString());
        request.Headers.Authorization = new("Bearer", "active");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request, Ct);
    }

    private sealed record Audit(string Action, Guid OperatorId, int? BeforeStatus, int AfterStatus, string OrderNumber);

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Test-Person"], out var person))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity(
                [new("global_person_id", person.ToString()), new("sub", person.ToString()),
                 new("scope", "shops"), new(ClaimTypes.Role, "Registered"), new(ClaimTypes.Role, "ShopAdministrator")],
                Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
