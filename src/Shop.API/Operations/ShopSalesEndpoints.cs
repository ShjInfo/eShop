using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopSalesEndpoints
{
    private static readonly object ScopeKey = new();

    public static RouteGroupBuilder MapShopSales(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop").RequireAuthorization();
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            if (context.User.Identity?.IsAuthenticated != true)
                return Results.Unauthorized();
            if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) || actor == Guid.Empty)
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var ct = context.RequestAborted;
            var read = HttpMethods.IsGet(context.Request.Method);
            try
            {
                await using var db = await repository(context).OpenAsync(ct);
                if (!await ShopStaffAuthorization.HasRoleAsync(db, actor, read ? "Viewer" : "Owner", ct))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (read)
                    await ShopOperationGate.GetModeAsync(db, ct);
                context.Items[ScopeKey] = new RequestScope(db, actor);
                try
                {
                    return await next(invocation);
                }
                finally
                {
                    context.Items.Remove(ScopeKey);
                }
            }
            catch (ShopOperationException error)
            {
                return Results.Problem(detail: error.Message, statusCode: error.StatusCode, type: error.Type);
            }
            catch (PostgresException error) when (error.SqlState == "P0001" && error.MessageText == "invalid_state")
            {
                return Results.Problem(detail: "库存预留已改变，请刷新订单。", statusCode: 409, type: "invalid_state");
            }
            catch (PostgresException error) when (error.SqlState is "22003" or "22023" or "23503" or "23505")
            {
                return error.SqlState switch
                {
                    "23505" => Results.Problem(detail: "请求与已有记录冲突。", statusCode: 409, type: "duplicate_request"),
                    "23503" => Results.Problem(detail: "订单、商品或仓库不存在。", statusCode: 404, type: "not_found"),
                    _ => Results.Problem(detail: "履约数量或金额超出允许范围。", statusCode: 400, type: "validation_error")
                };
            }
            catch (NpgsqlException error) when (error.IsTransient && !ct.IsCancellationRequested)
            {
                return Results.Problem(detail: "暂时无法确认店铺状态。", statusCode: 503, type: "platform_unavailable");
            }
        });

        group.MapGet("/orders", (HttpContext context, int? status, int? paymentStatus, int? deliveryStatus,
            string? search, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct, int pageIndex = 0, int pageSize = 20) =>
            ShopSales.GetOrdersAsync(Scope(context).Connection, status, paymentStatus, deliveryStatus, search,
                from, to, pageIndex, pageSize, ct));
        group.MapGet("/orders/{id:long}", (HttpContext context, long id, CancellationToken ct) =>
            ShopSales.GetOrderAsync(Scope(context).Connection, id, ct));
        group.MapGet("/returns", (HttpContext context, CancellationToken ct, int pageIndex = 0, int pageSize = 20) =>
            ShopSales.GetReturnsAsync(Scope(context).Connection, pageIndex, pageSize, ct));

        group.MapPost("/orders/{id:long}/deliveries",
            (HttpContext context, long id, ShopSalesDeliveryRequest? request, CancellationToken ct) =>
                ShopSales.DeliverAsync(Scope(context).Connection, id, Key(context), request, Scope(context).Actor, ct));
        group.MapPost("/orders/{id:long}/returns",
            (HttpContext context, long id, ShopSalesReturnRequest? request, CancellationToken ct) =>
                ShopSales.ReturnAsync(Scope(context).Connection, id, Key(context), request, Scope(context).Actor, ct));
        group.MapPost("/orders/{id:long}/complete", (HttpContext context, long id, CancellationToken ct) =>
            ShopSales.CompleteAsync(Scope(context).Connection, id, Key(context), Scope(context).Actor, ct));
        return group;
    }

    private static string? Key(HttpContext context)
    {
        var keys = context.Request.Headers["Idempotency-Key"];
        return keys.Count == 1 ? keys[0] : null;
    }

    private static RequestScope Scope(HttpContext context) => (RequestScope)context.Items[ScopeKey]!;
    private sealed record RequestScope(NpgsqlConnection Connection, Guid Actor);
}
