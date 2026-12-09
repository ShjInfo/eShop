using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopProcurementReceiptEndpoints
{
    internal static RouteGroupBuilder MapShopProcurementReceipts(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop").RequireAuthorization();
        group.MapPost("/purchases/{id:long}/receipts", (HttpContext context, long id) =>
            ShopProcurementEndpoints.ExecuteAsync(context, repository, async (db, actor, ct) =>
                await ShopProcurementReceipts.CreateAsync(db, id, actor,
                    await ShopProcurementEndpoints.BodyAsync<ShopGoodsReceiptCreateRequest>(context, ct), ct), "Warehouse"));
        group.MapPost("/purchase-receipts/{id:long}/post", (HttpContext context, long id) =>
            ShopProcurementEndpoints.ExecuteAsync(context, repository, async (db, actor, ct) =>
            {
                var key = ShopProcurementEndpoints.Key(context) ?? throw ShopProcurement.Invalid("请提供 Idempotency-Key。");
                try
                {
                    return await ShopProcurementReceipts.PostAsync(db, id, actor, key, ct);
                }
                catch (PostgresException error) when (error.SqlState == "P0001" && error.MessageText == "duplicate_request")
                {
                    throw ShopProcurement.Duplicate();
                }
                catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.NumericValueOutOfRange)
                {
                    throw new ShopOperationException("收货后库存数量或金额超出允许范围。", 409, "inventory_conflict");
                }
            }, "Warehouse"));
        return group;
    }
}

