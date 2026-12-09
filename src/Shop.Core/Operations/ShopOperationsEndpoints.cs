using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.Shop.API;

public enum HostedShopOperation { Read, Write, Capability, Maintenance, Unknown }

public sealed record HostedShopOperationMetadata(HostedShopOperation Operation);

public static class ShopOperationsEndpoints
{
    public static void MapShopOperations(this WebApplication app)
    {
        var group = app.MapGroup("").RequireAuthorization();
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            try
            {
                // Preserve the direct host's local and configured platform shop-status checks.
                var catalog = context.RequestServices.GetRequiredService<ShopCatalogRepository>();
                if (await catalog.GetShopAsync(context.RequestAborted) is null)
                    return Results.Problem(detail: "暂时无法确认店铺状态。", statusCode: 503, type: "platform_unavailable");
                return await next(invocation);
            }
            catch (BadHttpRequestException error) when (error.StatusCode is 423 or 503)
            {
                return Results.Problem(detail: error.Message, statusCode: error.StatusCode,
                    type: error.StatusCode == 423 ? "shop_disabled" : "platform_unavailable");
            }
            catch (Npgsql.NpgsqlException error) when (error.IsTransient && !context.RequestAborted.IsCancellationRequested)
            {
                return Results.Problem(detail: "暂时无法确认店铺状态。", statusCode: 503, type: "platform_unavailable");
            }
        });

        ShopOperationsRepository Repository() => new(app.Configuration.GetConnectionString("shopdb")
            ?? throw new InvalidOperationException("Connection string 'shopdb' is required."));
        MapOperations(group, _ => Repository(), hosted: false);
        group.MapPosCustomerOrders(_ => Repository());
        app.MapShopRefundCallback(CallbackRepositoryAsync);
        app.MapStockPayment(CallbackRepositoryAsync);
        app.MapGroup("/api/shop").MapElectronicReceipts(CallbackRepositoryAsync);
        app.MapShopSettlementCallback(CallbackRepositoryAsync);
        async Task<ShopOperationsRepository> CallbackRepositoryAsync(HttpContext context, CancellationToken ct)
        {
            var catalog = context.RequestServices.GetRequiredService<ShopCatalogRepository>();
            if (await catalog.GetShopAsync(ct) is null)
                throw new ShopOperationException("暂时无法确认店铺状态。", 503, "platform_unavailable");
            return Repository();
        }
    }

    public static void MapHostedShopOperations(this RouteGroupBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository,
        Func<HttpContext, CancellationToken, Task<bool>>? verifyPlatformAdministrator = null,
        Func<HttpContext, CancellationToken, Task<bool>>? pickupOpen = null) =>
        MapOperations(routes, repository, hosted: true, verifyPlatformAdministrator,pickupOpen);

    private static void MapOperations(IEndpointRouteBuilder routes, Func<HttpContext, ShopOperationsRepository> repository,
        bool hosted, Func<HttpContext, CancellationToken, Task<bool>>? verifyPlatformAdministrator = null,
        Func<HttpContext, CancellationToken, Task<bool>>? pickupOpen = null)
    {
        var inventory = routes.MapShopInventory(repository);
        var opening = routes.MapShopOpeningStock(repository);
        var sales = routes.MapShopSales(repository);
        var procurement = routes.MapShopProcurement(repository);
        var receipts = routes.MapShopProcurementReceipts(repository);
        var purchaseReturns = routes.MapShopProcurementReturns(repository);
        var stockControl = routes.MapShopStockControl(repository);
        var purchasingWorkspace = routes.MapShopPurchasingWorkspace(repository);
        var funds = routes.MapShopFunds(repository);
        var accounting = routes.MapShopAccounting(repository);
        var refunds = routes.MapShopRefundRead(repository);
        var settlements = routes.MapShopSettlements(repository);
        var grossProfit = routes.MapShopGrossProfit(repository);
        var pos = routes.MapShopPos(repository, hosted,pickupOpen);
        var maintenance = routes.MapShopMaintenance(repository, verifyPlatformAdministrator);
        if (hosted)
        {
            AddHostedMetadata(inventory);
            AddHostedMetadata(opening);
            AddHostedMetadata(sales);
            AddHostedMetadata(procurement);
            AddHostedMetadata(receipts);
            AddHostedMetadata(purchaseReturns);
            AddHostedMetadata(stockControl);
            AddHostedMetadata(purchasingWorkspace);
            AddHostedMetadata(funds);
            AddHostedMetadata(pos);
            AddHostedMetadata(accounting);
            AddHostedMetadata(refunds);
            AddHostedMetadata(settlements);
            AddHostedMetadata(grossProfit);
            AddHostedMetadata(maintenance, maintenanceGroup: true);
        }
    }

    internal static void AddHostedMetadata(RouteGroupBuilder routes, bool maintenanceGroup = false)
    {
        ((IEndpointConventionBuilder)routes).Finally(endpoint =>
        {
            var methods = endpoint.Metadata.OfType<IHttpMethodMetadata>().LastOrDefault()?.HttpMethods;
            var operation = methods switch
            {
                [var method] when HttpMethods.IsGet(method) =>
                    maintenanceGroup ? HostedShopOperation.Capability : HostedShopOperation.Read,
                [var method] when HttpMethods.IsPost(method) =>
                    maintenanceGroup ? HostedShopOperation.Maintenance : HostedShopOperation.Write,
                [var method] when !maintenanceGroup && HttpMethods.IsPut(method) => HostedShopOperation.Write,
                _ => HostedShopOperation.Unknown
            };
            endpoint.Metadata.Add(new HostedShopOperationMetadata(operation));
        });
    }
}
