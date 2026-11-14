using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopSettlementEndpoints
{
    public static void MapShopSettlementCallback(this IEndpointRouteBuilder routes,
        Func<HttpContext, CancellationToken, Task<ShopOperationsRepository>> repository)
    {
        routes.MapPost("/api/shop/settlements/callback", async Task<IResult> (HttpContext context) =>
        {
            var ct = context.RequestAborted;
            var config = context.RequestServices.GetRequiredService<IConfiguration>();
            var (trusted, push) = await ShopSettlementSignature.ReadAsync(context.Request,
                config["SettlementCallbacks:ShopSecret"], ct);
            if (!trusted)
                return Problem("结算推送签名无效。", 401, "untrusted_settlement");
            if (push is null || !push.IsValid())
                return Problem("结算期间、金额或到账确认无效。", 400, "validation_error");
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                await using var db = await (await repository(context, ct)).OpenAsync(ct);
                return Results.Ok(await ShopSettlement.ApplyAsync(db, push, ct));
            }
            catch (ShopOperationException error)
            {
                return Problem(error.Message, error.StatusCode, error.Type);
            }
            catch (BadHttpRequestException error) when (error.StatusCode is 423 or 503)
            {
                return Problem(error.Message, error.StatusCode, "shop_unavailable");
            }
            catch (NpgsqlException error) when (!ct.IsCancellationRequested && error.IsTransient)
            {
                return Problem("结算服务暂时不可用，请重试。", 503, "platform_unavailable");
            }
        }).AllowAnonymous();
    }

    internal static RouteGroupBuilder MapShopSettlements(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop/settlements").RequireAuthorization();
        group.MapGet("", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, (db, _, ct) =>
            {
                var query = context.Request.Query;
                return ShopSettlement.ListAsync(db, ShopProcurementEndpoints.QueryNumber<long>(query, "orderId"),
                    ShopProcurementEndpoints.QueryNumber<int>(query, "differenceStatus"),
                    ShopProcurementEndpoints.QueryNumber<int>(query, "pageIndex") ?? 0,
                    ShopProcurementEndpoints.QueryNumber<int>(query, "pageSize") ?? 20, ct);
            }));
        group.MapGet("/{key:guid}", (HttpContext context, Guid key) =>
            ExecuteAsync(context, repository, (db, _, ct) => ShopSettlement.DetailAsync(db, key, ct)));
        group.MapGet("/orders/{orderId:long}/cash-collections", (HttpContext context, long orderId) =>
            ExecuteAsync(context, repository, (db, _, ct) => ShopSettlement.CollectionsAsync(db, orderId, ct)));
        group.MapPost("/{key:guid}/difference/resolve", (HttpContext context, Guid key) =>
            ExecuteAsync(context, repository, async (db, actor, ct) => await ShopSettlement.ResolveAsync(db, actor, key,
                await ShopProcurementEndpoints.BodyAsync<ShopSettlementResolution>(context, ct, "结算差异确认"), ct)));
        group.MapPost("/cash-collections/{key:guid}/reconcile", (HttpContext context, Guid key) =>
            ExecuteAsync(context, repository, async (db, actor, ct) => await ShopSettlement.ResolveCollectionAsync(db, actor, key,
                await ShopProcurementEndpoints.BodyAsync<ShopSettlementCollectionResolution>(context, ct, "线下收款对账"), ct)));
        return group;
    }

    private static async Task<IResult> ExecuteAsync<T>(HttpContext context,
        Func<HttpContext, ShopOperationsRepository> repository,
        Func<NpgsqlConnection, Guid, CancellationToken, Task<T>> operation)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) || actor == Guid.Empty)
            return Problem("当前用户无权对账。", 403, "forbidden");
        var ct = context.RequestAborted;
        try
        {
            await using var db = await repository(context).OpenAsync(ct);
            var role = await ShopStaffAuthorization.GetRoleAsync(db, actor, ct, exposeCashier: true);
            if (role is not ("Owner" or "Accountant") && !(role == "Cashier" && HttpMethods.IsGet(context.Request.Method)))
                return Problem("当前店铺角色无权执行此对账操作。", 403, "forbidden");
            return Results.Ok(await operation(db, actor, ct));
        }
        catch (ShopOperationException error)
        {
            return Problem(error.Message, error.StatusCode, error.Type);
        }
        catch (NpgsqlException error) when (!ct.IsCancellationRequested && error.IsTransient)
        {
            return Problem("结算服务暂时不可用，请重试。", 503, "platform_unavailable");
        }
    }

    private static IResult Problem(string detail, int status, string type) =>
        Results.Problem(detail: detail, statusCode: status, type: type);
}
