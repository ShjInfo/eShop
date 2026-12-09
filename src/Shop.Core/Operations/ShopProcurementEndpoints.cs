using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopProcurementEndpoints
{
    internal static RouteGroupBuilder MapShopProcurement(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop/purchases").RequireAuthorization();

        group.MapGet("", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, (db, _, ct) =>
            {
                var query = context.Request.Query;
                return ShopProcurement.ListAsync(db, QueryNumber<int>(query, "status"),
                    QueryNumber<long>(query, "supplierId"), QueryNumber<long>(query, "warehouseId"),
                    query["search"].ToString(), QueryNumber<int>(query, "pageIndex") ?? 0,
                    QueryNumber<int>(query, "pageSize") ?? 20, ct);
            }));
        group.MapGet("/{id:long}", (HttpContext context, long id) =>
            ExecuteAsync(context, repository, (db, _, ct) => ShopProcurement.GetAsync(db, id, ct)));
        group.MapPost("", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, async (db, actor, ct) =>
                await ShopProcurement.CreateAsync(db, actor, await BodyAsync<ShopPurchaseOrderCreateRequest>(context, ct), ct), "Purchaser"));
        group.MapPut("/{id:long}", (HttpContext context, long id) =>
            ExecuteAsync(context, repository, async (db, actor, ct) =>
                await ShopProcurement.UpdateAsync(db, id, actor, Key(context),
                    await BodyAsync<ShopPurchaseOrderUpdateRequest>(context, ct), ct), "Purchaser"));

        MapTransition("Submit");
        MapTransition("Approve");
        MapTransition("Cancel");
        MapTransition("Close");
        return group;

        void MapTransition(string action) =>
            group.MapPost("/{id:long}/" + action.ToLowerInvariant(), (HttpContext context, long id) =>
                ExecuteAsync(context, repository, async (db, actor, ct) =>
                    await ShopProcurement.TransitionAsync(db, id, actor, action,
                        Key(context) ?? throw ShopProcurement.Invalid("请提供 Idempotency-Key。"),
                        await BodyAsync<ShopPurchaseOrderTransitionRequest>(context, ct), ct), action == "Submit" ? "Purchaser" : null));
    }

    internal static async Task<IResult> ExecuteAsync<T>(HttpContext context,
        Func<HttpContext, ShopOperationsRepository> repository,
        Func<NpgsqlConnection, Guid, CancellationToken, Task<T>> operation, string? writeRole = null,
        string[]? readRoles = null)
    {
        if (context.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();
        if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) || actor == Guid.Empty)
            return Forbidden();

        var ct = context.RequestAborted;
        try
        {
            await using var db = await repository(context).OpenAsync(ct);
            var role = await ShopStaffAuthorization.GetRoleAsync(db, actor, ct, exposeCashier: readRoles is not null);
            if (role is null || (HttpMethods.IsGet(context.Request.Method)
                    ? readRoles is not null && !readRoles.Contains(role)
                    : role != "Owner" && role != writeRole))
                return Forbidden();
            var result = await operation(db, actor, ct);
            return result is IResult response ? response : Results.Ok(result);
        }
        catch (ShopOperationException error)
        {
            return Results.Problem(detail: error.Message, statusCode: error.StatusCode, type: error.Type);
        }
        catch (NpgsqlException error) when (error.IsTransient && !ct.IsCancellationRequested)
        {
            return Results.Problem(detail: "采购服务暂时不可用。", statusCode: 503, type: "platform_unavailable");
        }
    }

    private static IResult Forbidden() =>
        Results.Problem(detail: "当前店铺角色无权执行此操作。", statusCode: 403, type: "forbidden");

    internal static T? QueryNumber<T>(IQueryCollection query, string name) where T : struct, IBinaryInteger<T>
    {
        if (!query.TryGetValue(name, out var values))
            return null;
        if (values.Count != 1 || !T.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            throw ShopProcurement.Invalid($"查询参数 {name} 无效。");
        return value;
    }

    internal static string? Key(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue("Idempotency-Key", out var keys))
            return null;
        var key = keys.Count == 1 ? keys[0]?.Trim() : null;
        if (string.IsNullOrWhiteSpace(key) || key.Length > 150)
            throw ShopProcurement.Invalid("Idempotency-Key 无效。");
        return key;
    }

    internal static async Task<T> BodyAsync<T>(HttpContext context, CancellationToken ct, string document = "采购单") where T : class
    {
        try
        {
            return await context.Request.ReadFromJsonAsync<T>(ct)
                ?? throw ShopProcurement.Invalid($"请提供{document}请求。");
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or BadHttpRequestException { StatusCode: 400 })
        {
            throw ShopProcurement.Invalid($"{document}请求格式无效或包含不支持的字段。");
        }
    }
}
