using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopProcurementReturnEndpoints
{
    internal static RouteGroupBuilder MapShopProcurementReturns(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop").RequireAuthorization();
        group.MapPost("/purchase-receipts/{id:long}/returns", (HttpContext context, long id) =>
            ShopProcurementEndpoints.ExecuteAsync(context, repository, async (db, actor, ct) =>
                await ShopProcurementReturns.CreateAsync(db, id, actor,
                    await ShopProcurementEndpoints.BodyAsync<ShopPurchaseReturnCreateRequest>(context, ct), ct), "Warehouse"));
        group.MapPost("/purchase-returns/{id:long}/post", (HttpContext context, long id) =>
            ShopProcurementEndpoints.ExecuteAsync(context, repository, async (db, actor, ct) =>
            {
                var key = ShopProcurementEndpoints.Key(context) ?? throw ShopProcurement.Invalid("请提供 Idempotency-Key。");
                try
                {
                    return await ShopProcurementReturns.PostAsync(db, id, actor, key, ct);
                }
                catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.NumericValueOutOfRange)
                {
                    throw new ShopOperationException("退货后库存金额超出允许范围。", 409, "inventory_value_conflict");
                }
                catch (PostgresException error) when (error.SqlState == "P0001" &&
                    error.MessageText is "duplicate_request" or "insufficient_stock" or "inventory_value_conflict")
                {
                    throw error.MessageText switch
                    {
                        "duplicate_request" => ShopProcurement.Duplicate(),
                        "insufficient_stock" => new ShopOperationException("可用库存不足，无法退货。", 409, "insufficient_stock"),
                        _ => new ShopOperationException("现有库存金额无法按原收货成本冲减。", 409, "inventory_value_conflict")
                    };
                }
            }, "Warehouse"));
        return group;
    }
}

