using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopGrossProfitEndpoints
{
    internal static RouteGroupBuilder MapShopGrossProfit(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop/reports/gross-profit").RequireAuthorization();
        group.MapGet("/daily", async Task<IResult> (HttpContext context) =>
            await ReadAsync(context, repository, (db, ct) =>
            {
                var today=DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow,"Asia/Shanghai"));
                DateOnly Date(string key,DateOnly fallback)
                {
                    if(!context.Request.Query.TryGetValue(key,out var values))return fallback;
                    if(values.Count!=1||!DateOnly.TryParseExact(values[0],"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var value))
                        throw new ShopOperationException("经营日报日期无效。",400,"validation_error");
                    return value;
                }
                var from=Date("from",new(today.Year,today.Month,1));
                var to=Date("to",today);
                if(from>to||to.DayNumber-from.DayNumber>365||from.Year<2000||to.Year>9998)
                    throw new ShopOperationException("请选择不超过366天的有效日期范围。",400,"validation_error");
                return ShopGrossProfit.DailyAsync(db,from,to,ct);
            }));        group.MapGet("/orders", async Task<IResult> (HttpContext context) =>
            await ReadAsync(context, repository, (db, ct) => ShopGrossProfit.OrdersAsync(db, Filter(context.Request.Query, true), ct)));
        group.MapGet("/products", async Task<IResult> (HttpContext context) =>
            await ReadAsync(context, repository, (db, ct) => ShopGrossProfit.ProductsAsync(db, Filter(context.Request.Query, false), ct)));
        group.MapGet("/customers", async Task<IResult> (HttpContext context) =>
            await ReadAsync(context, repository, (db, ct) => ShopGrossProfit.CustomersAsync(db, Filter(context.Request.Query, false), ct)));
        group.MapGet("/order/{id:long}", (HttpContext context, long id) =>
            ReadAsync(context, repository, (db, ct) => ShopGrossProfit.DetailAsync(db, id, ct)));
        return group;
    }

    private static async Task<IResult> ReadAsync<T>(HttpContext context,
        Func<HttpContext, ShopOperationsRepository> repository, Func<NpgsqlConnection, CancellationToken, Task<T>> operation)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) || actor == Guid.Empty)
            return Results.Problem(statusCode: 403, type: "forbidden");
        var ct = context.RequestAborted;
        try
        {
            await using var db = await repository(context).OpenAsync(ct);
            if (await ShopStaffAuthorization.GetRoleAsync(db, actor, ct, exposeCashier: true) is not ("Owner" or "Accountant" or "Viewer"))
                return Results.Problem(statusCode: 403, type: "forbidden");
            return Results.Ok(await operation(db, ct));
        }
        catch (ShopOperationException error)
        {
            return Results.Problem(detail: error.Message, statusCode: error.StatusCode, type: error.Type);
        }
        catch (NpgsqlException error) when (!ct.IsCancellationRequested && error.IsTransient)
        {
            return Results.Problem(detail: "毛利报表暂时不可用。", statusCode: 503, type: "platform_unavailable");
        }
    }

    private static ShopGrossProfit.Filter Filter(IQueryCollection query, bool orders)
    {
        var from = Timestamp(query, "from");
        var to = Timestamp(query, "to");
        var status = orders ? ShopProcurementEndpoints.QueryNumber<int>(query, "status") : null;
        var warehouse = orders ? null : ShopProcurementEndpoints.QueryNumber<long>(query, "warehouseId");
        var page = ShopProcurementEndpoints.QueryNumber<int>(query, "pageIndex") ?? 0;
        var size = ShopProcurementEndpoints.QueryNumber<int>(query, "pageSize") ?? 20;
        if (from >= to || status is < 0 or > 9 || warehouse is <= 0 || page < 0 || size is < 1 or > 100)
            throw new ShopOperationException("毛利报表筛选或分页参数无效。", 400);
        return new(from, to, status, warehouse, page, size, Channel(query));
    }

    internal static string? Channel(IQueryCollection query)
    {
        if (!query.TryGetValue("channel", out var values))
            return null;
        if (values.Count != 1 || values[0] is not ("Platform" or "InStore"))
            throw new ShopOperationException("渠道仅支持 Platform 或 InStore。", 400, "validation_error");
        return values[0];
    }

    private static DateTime? Timestamp(IQueryCollection query, string name)
    {
        if (!query.TryGetValue(name, out var values))
            return null;
        if (values.Count != 1 || !DateTimeOffset.TryParse(values[0], CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            || value == DateTimeOffset.MinValue || value == DateTimeOffset.MaxValue)
            throw new ShopOperationException($"查询参数 {name} 无效。", 400);
        return value.UtcDateTime;
    }
}
