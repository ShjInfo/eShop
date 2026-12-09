using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace eShop.Shop.API;

internal static class ShopOpenItemEndpoints
{
    internal static void MapShopOpenItems(this RouteGroupBuilder accounting, Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = accounting.MapGroup("/open-items");
        group.MapGet("/{kind}", (HttpContext context, string kind) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, false, (db, _, ct) =>
            {
                var q = context.Request.Query;
                return ShopOpenItems.ListAsync(db, kind, Date(q), ShopProcurementEndpoints.QueryNumber<long>(q, "partyId"),
                    IncludeClosed(q), ShopProcurementEndpoints.QueryNumber<int>(q, "pageIndex") ?? 0,
                    ShopProcurementEndpoints.QueryNumber<int>(q, "pageSize") ?? 20, ct);
            }));
        group.MapGet("/{kind}/aging", (HttpContext context, string kind) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, false, (db, _, ct) =>
                ShopOpenItems.AgingAsync(db, kind, Date(context.Request.Query),
                    ShopProcurementEndpoints.QueryNumber<long>(context.Request.Query, "partyId"), ct)));
        group.MapGet("/{key:guid}/allocations", (HttpContext context, Guid key) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, false, (db, _, ct) => ShopOpenItems.AllocationsAsync(db, key, ct)));
        group.MapPost("/{kind}/allocations", (HttpContext context, string kind) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, true, async (db, actor, ct) =>
                await ShopOpenItems.AllocateAsync(db, actor, kind, ShopProcurementEndpoints.Key(context)
                    ?? throw ShopProcurement.Invalid("请提供 Idempotency-Key。"),
                    await ShopProcurementEndpoints.BodyAsync<ShopOpenItemAllocationRequest>(context, ct, "核销"), ct)));
    }

    private static DateOnly Date(IQueryCollection query)
    {
        if (!query.TryGetValue("asOf", out var value))
            return DateOnly.FromDateTime(DateTime.UtcNow);
        if (value.Count!=1 || !DateOnly.TryParseExact(value[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || date==DateOnly.MaxValue)
            throw ShopProcurement.Invalid("账龄日期无效。");
        return date;
    }

    private static bool IncludeClosed(IQueryCollection query)
    {
        if (!query.TryGetValue("includeClosed", out var value))
            return false;
        if (value.Count!=1 || !bool.TryParse(value[0], out var include))
            throw ShopProcurement.Invalid("includeClosed 参数无效。");
        return include;
    }
}
