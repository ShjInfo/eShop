using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopInventoryEndpoints
{
    private static readonly object RequestScopeKey = new();

    public static RouteGroupBuilder MapShopInventory(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop/inventory").RequireAuthorization();
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            if (context.User.Identity?.IsAuthenticated != true)
                return Results.Unauthorized();
            if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var personId) || personId == Guid.Empty)
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var ct = context.RequestAborted;
            var read = HttpMethods.IsGet(context.Request.Method);
            try
            {
                await using var db = await repository(context).OpenAsync(ct);
                if (!await ShopStaffAuthorization.HasRoleAsync(db, personId, read ? "Viewer" : "Owner", ct))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (read)
                {
                    if(context.Request.Path.Value!.TrimEnd('/').EndsWith("/warehouses",StringComparison.OrdinalIgnoreCase))
                        await ShopOperationGate.GetModeAsync(db, ct);
                    else await ShopOperationGate.EnsureInventoryReadableAsync(db, ct);
                }
                context.Items[RequestScopeKey] = new RequestScope(db, personId);
                try
                {
                    return await next(invocation);
                }
                finally
                {
                    context.Items.Remove(RequestScopeKey);
                }
            }
            catch (ShopOperationException error)
            {
                return Results.Problem(detail: error.Message, statusCode: error.StatusCode, type: error.Type);
            }
            catch (PostgresException error) when (error.SqlState is "22003" or "22023" or "23503" or "23505")
            {
                return error.SqlState switch
                {
                    "23505" => Results.Problem(detail: "请求与已有记录冲突。", statusCode: 409, type: "duplicate_request"),
                    "23503" => Results.Problem(detail: "商品或仓库不存在。", statusCode: 404, type: "not_found"),
                    _ => Results.Problem(detail: "调整数量或金额超出允许范围。", statusCode: 400, type: "validation_error")
                };
            }
            catch (NpgsqlException error) when (error.IsTransient && !ct.IsCancellationRequested)
            {
                return Results.Problem(detail: "暂时无法确认店铺状态。", statusCode: 503, type: "platform_unavailable");
            }
        });

        group.MapGet("/warehouses", (HttpContext context, CancellationToken ct) =>
            ShopInventory.GetWarehousesAsync(Scope(context).Connection, ct));
        group.MapGet("/balances", (HttpContext context, long? warehouseId, string? search, bool? lowStock,
            CancellationToken ct, int pageIndex = 0, int pageSize = 20) =>
            ShopInventory.GetBalancesAsync(Scope(context).Connection, warehouseId, search, lowStock, pageIndex, pageSize, ct));
        group.MapGet("/ledger", (HttpContext context, long productId, long? warehouseId, DateTimeOffset? from,
            DateTimeOffset? to, CancellationToken ct, int pageIndex = 0, int pageSize = 20) =>
            ShopInventory.GetLedgerAsync(Scope(context).Connection, productId, warehouseId, from, to, pageIndex, pageSize, ct));
        group.MapGet("/reservations", (HttpContext context, int? status, CancellationToken ct,
            int pageIndex = 0, int pageSize = 20) =>
            ShopInventory.GetReservationsAsync(Scope(context).Connection, status, pageIndex, pageSize, ct));
        group.MapPost("/adjustments", (HttpContext context, ShopInventoryAdjustmentRequest? request, CancellationToken ct) =>
            request is null
                ? throw new ShopOperationException("请输入库存调整请求。", 400)
                : ShopInventory.AdjustAsync(Scope(context).Connection, request, Scope(context).PersonId, ct));
        group.MapPost("/reservations/expire", (HttpContext context, CancellationToken ct) =>
            ShopInventory.ExpireAsync(Scope(context).Connection, context.Request.Headers["Idempotency-Key"],
                Scope(context).PersonId, ct));
        return group;
    }

    private static RequestScope Scope(HttpContext context) => (RequestScope)context.Items[RequestScopeKey]!;

    private sealed record RequestScope(NpgsqlConnection Connection, Guid PersonId);
}
