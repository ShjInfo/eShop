using System.Net;
using System.Net.Http.Json;
using System.Runtime.Loader;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

[TestClass]
public sealed partial class ShopSalesApiTests
{
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Viewer = Guid.NewGuid();
    private const string Root = "/api/shop";

    [TestMethod]
    public Task PartialDeliveryReturnAndCompletionKeepIndependentQuantities() => WithShopAsync(async (db, client, warehouse) =>
    {
        var order = await OrderAsync(db);
        await db.ExecuteAsync("""
            INSERT INTO dbo.PaymentAllocationMirror(AllocationKey,PlatformPaymentKey,PlatformOrderGroupKey,
                PlatformShopOrderKey,PaymentMethod,Amount,CurrencyCode,PaymentStatus,PlatformCreatedOnUtc)
            SELECT gen_random_uuid(),gen_random_uuid(),PlatformOrderGroupKey,PlatformShopOrderKey,
                'Fixture',8,'CNY',30,now() FROM dbo.ShopOrder WHERE Id=@order
            """, new { order });
        var product = await ProductAsync(db, warehouse, 3, 5);
        var item = await ItemAsync(db, order, product, 3, true);
        await ReserveAsync(db, order, product, warehouse, 3);
        await ErrorAsync(client, $"{Orders(order)}/deliveries", "too-many", Delivery(warehouse, item, 4), 409, "invalid_quantity");
        await ErrorAsync(client, $"{Orders(order)}/complete", "early", null, 409, "invalid_state");
        await ErrorAsync(client, $"{Orders(order)}/deliveries", "fraction", Delivery(warehouse, item, 1.5m), 400, "validation_error");
        var firstRequest = Delivery(warehouse, item, 2);
        var first = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "d1", firstRequest);
        Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(first.DeliveryNumber, "^DEL[0-9]{6}0001$"));
        Assert.AreEqual(1, first.DeliveryStatus);
        Assert.AreEqual(10m, first.Items.Single().CostAmount);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT a.Amount=6.6667 AND a.ProjectedSettledAmount=6.6667 AND a.SettledAmount=0 AND o.PrepaidAmount=1.3333
            FROM dbo.AccountsReceivable a JOIN dbo.ShopOrder o ON o.Id=a.ShopOrderId WHERE o.Id=@order
            """, new { order }));
        Assert.AreEqual(1m, await db.ExecuteScalarAsync<decimal>("SELECT Quantity FROM dbo.InventoryReservation"));
        var replay = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "d1", firstRequest);
        Assert.AreEqual(first.Id, replay.Id);
        await ErrorAsync(client, $"{Orders(order)}/deliveries", "d1", Delivery(warehouse, item, 1), 409, "duplicate_request");

        await ErrorAsync(client, $"{Orders(order)}/returns", "fraction-return", Return(first.Items.Single().Id, 0.5m), 400, "validation_error");
        var returned = await PostAsync<ShopSalesReturn>(client, $"{Orders(order)}/returns", "r1", Return(first.Items.Single().Id, 1));
        Assert.AreEqual(1, returned.RefundStatus);
        Assert.AreEqual(5m, returned.CostAmount);
        await ErrorAsync(client, $"{Orders(order)}/returns", "excess-return", Return(first.Items.Single().Id, 2), 409, "invalid_quantity");
        var detail = await GetAsync<ShopSalesOrderDetail>(client, Orders(order), Viewer);
        Assert.AreEqual(1m, detail.Items.Single().AvailableToDeliver);
        Assert.AreEqual(1m, detail.Items.Single().AvailableToReturn);
        Assert.AreEqual(1m, detail.Deliveries.Single().AvailableToReturn);

        var last = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "d2", Delivery(warehouse, item, 1));
        Assert.AreEqual(2, last.DeliveryStatus);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT a.Amount=10 AND a.ProjectedSettledAmount=8 AND a.SettledAmount=0 AND o.PrepaidAmount=0
            FROM dbo.AccountsReceivable a JOIN dbo.ShopOrder o ON o.Id=a.ShopOrderId WHERE o.Id=@order
            """, new { order }));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT Status=1 AND Quantity=0 FROM dbo.InventoryReservation"));
        var completed = await PostAsync<ShopSalesCompletionResult>(client, $"{Orders(order)}/complete", "done", null);
        Assert.AreEqual(6, completed.OrderStatus);
        for (var index = 0; index < 2; index++)
            Assert.AreEqual(completed, await PostAsync<ShopSalesCompletionResult>(client, $"{Orders(order)}/complete", "done", null));
        var final = await GetAsync<ShopSalesOrderDetail>(client, Orders(order), Owner);
        Assert.AreEqual(2m, final.Items.Single().AvailableToReturn);
        Assert.AreEqual(15m, final.Items.Single().CostAmount);
        var completedOrders = await GetAsync<ShopSalesPage<ShopSalesOrder>>(client, "/orders?status=6&deliveryStatus=2", Viewer);
        Assert.AreEqual(order, completedOrders.Data.Single().Id);
        var returns = await GetAsync<ShopSalesPage<ShopSalesReturn>>(client, "/returns", Viewer);
        Assert.AreEqual(returned, returns.Data.Single());
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE Action='Complete'"));
        Assert.AreEqual(4, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='SalesDelivery'"));
        var trace = await db.QuerySingleAsync<string>("""
            SELECT jsonb_build_object(
                'returnLines', (SELECT jsonb_agg(jsonb_build_object(
                    'deliveryLineId', SalesDeliveryLineId, 'quantity', Quantity, 'costAmount', CostAmount))
                    FROM dbo.SalesReturnLine WHERE SalesReturnId=@returnId),
                'reservations', (SELECT jsonb_agg(jsonb_build_object('status', Status, 'quantity', Quantity))
                    FROM dbo.InventoryReservation WHERE ShopOrderId=@order),
                'ledger', (SELECT jsonb_agg(jsonb_build_object(
                    'type', SourceType, 'quantity', Quantity, 'amount', Amount) ORDER BY Id)
                    FROM dbo.InventoryLedger WHERE ProductId=@product),
                'audit', (SELECT jsonb_agg(jsonb_build_object('type', EntityType, 'action', Action) ORDER BY Id)
                    FROM dbo.DocumentAudit))::text
            """, new { returnId = returned.Id, order, product });
        TestContext.WriteLine($"Synthetic order {final.Order.OrderNumber}: {first.DeliveryNumber} shipped 2, "
            + $"{returned.ReturnNumber} returned {returned.Quantity} (refund status {returned.RefundStatus}), "
            + $"{last.DeliveryNumber} shipped 1, final order status {completed.OrderStatus}.");
        TestContext.WriteLine(trace);
    });

    [TestMethod]
    public Task ReturnUsesOriginalPostingAmountAndClosesTailExactly() => WithShopAsync(async (db, client, warehouse) =>
    {
        var order = await OrderAsync(db);
        var product = await ProductAsync(db, warehouse, 1, 1);
        await StockAsync(db, product, warehouse, 2, 2);
        var item = await ItemAsync(db, order, product, 3, true);
        await db.ExecuteAsync("""
            UPDATE dbo.ShopOrder SET Subtotal=30,DiscountAmount=20 WHERE Id=@order;
            UPDATE dbo.ShopOrderItem SET LineTotal=10,DiscountAmount=20 WHERE Id=@item;
            """, new { order, item });
        await ReserveAsync(db, order, product, warehouse, 3);
        var delivery = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "all", Delivery(warehouse, item, 3));
        Assert.AreEqual(5m, delivery.Items.Single().CostAmount);
        var lineId = delivery.Items.Single().Id;
        foreach (var (key, amount) in new[] { ("r1", 1.6667m), ("r2", 1.6666m), ("r3", 1.6667m) })
        {
            var result = await PostAsync<ShopSalesReturn>(client, $"{Orders(order)}/returns", key, Return(lineId, 1));
            Assert.AreEqual(amount, result.CostAmount);
            Assert.AreEqual(result, await PostAsync<ShopSalesReturn>(client, $"{Orders(order)}/returns", key, Return(lineId, 1)));
        }
        Assert.AreEqual(5m, await db.ExecuteScalarAsync<decimal>("SELECT sum(CostAmount) FROM dbo.SalesReturnLine"));
        Assert.AreEqual(5m, await db.ExecuteScalarAsync<decimal>("SELECT sum(Amount) FROM dbo.InventoryLedger WHERE SourceType='SalesReturn'"));
        Assert.AreEqual(5m, await db.ExecuteScalarAsync<decimal>("SELECT InventoryAmount FROM dbo.InventoryBalance"));
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SalesReturn"));
        var profit = await GetAsync<ShopGrossProfitDetail>(client, $"{GrossProfitRoot}/order/{order}", Viewer);
        CollectionAssert.AreEqual(new[] { -3.3333m, -3.3334m, -3.3333m },
            profit.Events.Where(row => row.EventKind == "Return").OrderBy(row => row.EventItemId).Select(row => row.Revenue).ToArray());
        Assert.AreEqual(0m, profit.Order.NetRevenue);
        Assert.AreEqual(0m, profit.Order.NetCost);
        Assert.AreEqual(0m, profit.Order.GrossProfit);
    });

    [TestMethod]
    public Task BundlesUseFrozenComponentsAndNonTrackedLinesStayBusinessOnly() => WithShopAsync(async (db, client, warehouse) =>
    {
        var order = await OrderAsync(db);
        var product = await ProductAsync(db, warehouse, 3, 2);
        var ignored = await ProductAsync(db, warehouse, 0, 0, track: false);
        var snapshot = JsonSerializer.Serialize(new[]
        {
            new { ProductId = product, Quantity = 2, TrackInventory = true },
            new { ProductId = ignored, Quantity = 7, TrackInventory = false }
        });
        var bundle = await ItemAsync(db, order, null, 1, true, snapshot);
        var direct = await ItemAsync(db, order, product, 1, true);
        var untracked = await ItemAsync(db, order, ignored, 1, false);
        await ReserveAsync(db, order, product, warehouse, 3);
        var bundleId = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.ShopBundle(Name,TotalPrice) VALUES('Now changed',1) RETURNING Id");
        await db.ExecuteAsync("INSERT INTO dbo.ShopBundleLine(BundleId,ProductId,Quantity) VALUES(@bundleId,@product,99)",
            new { bundleId, product });
        await ErrorAsync(client, $"{Orders(order)}/deliveries", "fraction", Delivery(warehouse, bundle, 0.5m), 400, "validation_error");
        var result = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "d1",
            new ShopSalesDeliveryRequest(warehouse, null, null, [new(bundle, 1), new(direct, 1), new(untracked, 1)]));
        Assert.AreEqual(2, result.DeliveryStatus);
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SalesDeliveryLine"));
        Assert.AreEqual(0m, result.Items.Single(row => row.ShopOrderItemId == untracked).CostAmount);
        var bundleDelivery = result.Items.Single(row => row.ShopOrderItemId == bundle).Id;
        var returned = await PostAsync<ShopSalesReturn>(client, $"{Orders(order)}/returns", "bundle", Return(bundleDelivery, 1));
        Assert.AreEqual(4m, returned.CostAmount);
        var untrackedDelivery = result.Items.Single(row => row.ShopOrderItemId == untracked).Id;
        var untrackedReturn = await PostAsync<ShopSalesReturn>(client, $"{Orders(order)}/returns", "business-only", Return(untrackedDelivery, 1));
        Assert.AreEqual(0m, untrackedReturn.CostAmount);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SalesReturnLine"));
        Assert.AreEqual(2m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance"));
        var profit = await GetAsync<ShopGrossProfitDetail>(client, $"{GrossProfitRoot}/order/{order}", Viewer);
        Assert.AreEqual(0m, profit.Lines.Single(line => line.OrderItemId == bundle).NetCost);
        Assert.AreEqual(0m, profit.Lines.Single(line => line.OrderItemId == bundle).GrossProfit);
        Assert.IsNull(profit.Lines.Single(line => line.OrderItemId == untracked).GrossProfit);
        Assert.AreEqual(2L, profit.Order.MissingCostEvents);
        var bundleCost = profit.Components.Single(component => component.EventKind == "Delivery" && component.EventItemId == bundleDelivery);
        Assert.AreEqual(4m, bundleCost.CostAmount);
        Assert.AreEqual(-4m, profit.Components.Single(component => component.EventKind == "Return").CostAmount);
    });

    [TestMethod]
    public Task ConcurrentReturnsAndChangedAverageCostUseSpecificDelivery() => WithShopAsync(async (db, client, warehouse) =>
    {
        var order = await OrderAsync(db);
        var product = await ProductAsync(db, warehouse, 2, 2);
        var item = await ItemAsync(db, order, product, 2, true);
        await ReserveAsync(db, order, product, warehouse, 2);
        var first = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "old", Delivery(warehouse, item, 1));
        await StockAsync(db, product, warehouse, 1, 8);
        var second = await PostAsync<ShopSalesDeliveryResult>(client, $"{Orders(order)}/deliveries", "new", Delivery(warehouse, item, 1));
        Assert.AreEqual(2m, first.Items.Single().CostAmount);
        Assert.AreEqual(5m, second.Items.Single().CostAmount);
        var responses = await Task.WhenAll(SendAsync(client, HttpMethod.Post, $"{Orders(order)}/returns", Owner, "a", Return(first.Items.Single().Id, 1)),
            SendAsync(client, HttpMethod.Post, $"{Orders(order)}/returns", Owner, "b", Return(first.Items.Single().Id, 1)));
        try
        {
            CollectionAssert.AreEquivalent(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).ToArray());
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }
        Assert.AreEqual(2m, await db.ExecuteScalarAsync<decimal>("SELECT CostAmount FROM dbo.SalesReturnLine"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SalesReturn"));
    });

    [TestMethod]
    public Task GatesAndPermissionsRejectWritesWithoutSideEffects() => WithShopAsync(async (db, client, warehouse) =>
    {
        var order = await OrderAsync(db);
        var product = await ProductAsync(db, warehouse, 1, 2);
        var item = await ItemAsync(db, order, product, 1, true);
        var route = $"{Orders(order)}/deliveries";
        var request = Delivery(warehouse, item, 1);
        using (var response = await SendAsync(client, HttpMethod.Post, route, Viewer, "viewer", request))
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await SendAsync(client, HttpMethod.Get, Orders(order), Guid.NewGuid()))
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        await ErrorAsync(client, $"{Orders(order + 1000)}/deliveries", "unknown", request, 404, "not_found");
        await ErrorAsync(client, route, "missing", request, 409, "invalid_state");
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2");
        await ErrorAsync(client, route, "paused", request, 423, "shop_write_paused");
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0,InventoryEnabled=false");
        await ErrorAsync(client, route, "legacy", request, 409, "inventory_not_enabled");
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=true; UPDATE dbo.ShopOrder SET OrderStatus=4");
        await ErrorAsync(client, route, "cancelled", request, 409, "invalid_state");
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SalesDelivery"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOperationRequest"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit"));
    });

    private async Task WithShopAsync(Func<NpgsqlConnection, HttpClient, long, Task> run)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated sales tests.");
        var database = "eshop_p005_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false, PersistSecurityInfo = true };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync(Ct);
        await admin.ExecuteAsync($"CREATE DATABASE \"{database}\"");
        try
        {
            settings.Database = database;
            var repository = new ShopOperationsRepository(settings.ConnectionString);
            await using (var initial = new NpgsqlConnection(settings.ConnectionString))
                await initial.ExecuteAsync(ReadBaseSchema());
            await using var db = await repository.OpenAsync(Ct);
            await db.ExecuteAsync("""
                INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,
                    OwnerUsername,Name,PlatformBaseUrl,InventoryEnabled)
                VALUES(1,gen_random_uuid(),1,1,@owner,'owner','Test shop','https://platform.test',true);
                INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@viewer,'Viewer');
                """, new { owner = Owner, viewer = Viewer });
            var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("Fixture", null);
            builder.Services.AddAuthorization();
            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapGroup("").MapHostedShopOperations(_ => repository);
            await app.StartAsync(Ct);
            using var client = app.GetTestClient();
            await run(db, client, warehouse);
        }
        finally
        {
            ShopSchemaMigrator.ResetCacheForTests();
            await admin.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }

    private static string ReadBaseSchema()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        var path = Path.Combine(output.Parent!.Parent!.FullName, "ShopHost.Runtime", output.Name, "ShopHost.Runtime.dll");
        var context = new AssemblyLoadContext("Sales base schema", isCollectible: true);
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

    private static string Orders(long order) => $"/orders/{order}";
    private static ShopSalesDeliveryRequest Delivery(long warehouse, long item, decimal quantity) =>
        new(warehouse, "Carrier", "TRACK", [new(item, quantity)]);
    private static ShopSalesReturnRequest Return(long item, decimal quantity) => new([new(item, quantity)], "Test return");

    private async Task<T> PostAsync<T>(HttpClient client, string route, string key, object? body)
    {
        using var response = await SendAsync(client, HttpMethod.Post, route, Owner, key, body);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private async Task<T> GetAsync<T>(HttpClient client, string route, Guid actor)
    {
        using var response = await SendAsync(client, HttpMethod.Get, route, actor);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private async Task ErrorAsync(HttpClient client, string route, string key, object? body, int status, string type)
    {
        using var response = await SendAsync(client, HttpMethod.Post, route, Owner, key, body);
        var payload = await response.Content.ReadAsStringAsync(Ct);
        Assert.AreEqual(status, (int)response.StatusCode, payload);
        using var document = JsonDocument.Parse(payload);
        Assert.AreEqual(type, document.RootElement.GetProperty("type").GetString());
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string route, Guid actor,
        string? key = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, Root + route);
        request.Headers.Add("X-Test-Person", actor.ToString());
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await client.SendAsync(request, Ct);
    }

    private static Task<long> OrderAsync(NpgsqlConnection db) => db.ExecuteScalarAsync<long>("""
        INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey,PlatformShopOrderKey,OrderNumber,CurrencyCode,Subtotal,PayableAmount,OrderStatus)
        VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid()::text,'CNY',10,10,1) RETURNING Id
        """);

    private static async Task<long> ProductAsync(NpgsqlConnection db, long warehouse, decimal quantity, decimal cost, bool track = true)
    {
        var product = await db.ExecuteScalarAsync<long>(
            "INSERT INTO dbo.Product(Name,Price,TrackInventory) VALUES('Product',1,@track) RETURNING Id", new { track });
        if (quantity > 0)
            await StockAsync(db, product, warehouse, quantity, cost);
        return product;
    }

    private static Task StockAsync(NpgsqlConnection db, long product, long warehouse, decimal quantity, decimal cost) =>
        db.ExecuteAsync("""
            SELECT * FROM dbo.inventory_post(@product,@warehouse,@quantity,@cost,'Initial',
                gen_random_uuid(),NULL,gen_random_uuid()::text,NULL,NULL)
            """, new { product, warehouse, quantity, cost });

    private static Task<long> ItemAsync(NpgsqlConnection db, long order, long? product, decimal quantity, bool track, string? snapshot = null) =>
        db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal,
                TrackInventorySnapshot,IsBundle,BundleSnapshotJson)
            VALUES(@order,@product,gen_random_uuid(),'Product',10,@quantity,10*@quantity,@track,@isBundle,@snapshot)
            RETURNING Id
            """, new { order, product, quantity, track, isBundle = snapshot is not null, snapshot });

    private static Task ReserveAsync(NpgsqlConnection db, long order, long product, long warehouse, decimal quantity) =>
        db.ExecuteAsync("SELECT * FROM dbo.inventory_reserve(@order,NULL,@product,@warehouse,@quantity,NULL)",
            new { order, product, warehouse, quantity });

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Test-Person"], out var person))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim("global_person_id", person.ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
