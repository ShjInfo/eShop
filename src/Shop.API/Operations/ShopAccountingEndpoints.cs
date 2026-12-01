using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopAccountingEndpoints
{
    internal static RouteGroupBuilder MapShopAccounting(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop/accounting").RequireAuthorization();
        group.MapGet("/opening-status", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, false, (db, _, ct) => ShopAccounting.OpeningHomeAsync(db, ct)));
        group.MapGet("/accounts", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, false, (db, _, ct) => ShopAccounting.AccountsAsync(db, ct)));
        group.MapGet("/accounts/tree", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, false, (db, _, ct) => ShopAccounting.TreeAsync(db, ct)));
        group.MapGet("/periods", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, false, (db, _, ct) => ShopAccounting.PeriodsAsync(db, ct)));
        group.MapGet("/periods/{year:int}/{month:int}", (HttpContext context, int year, int month) =>
            ExecuteAsync(context, repository, false, (db, _, ct) => ShopAccounting.PeriodAsync(db, year, month, ct)));
        group.MapGet("/mappings", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, false, (db, _, ct) => ShopAccounting.MappingsAsync(db,
                QueryMonthPart(context, "year"), QueryMonthPart(context, "month"), ct)));
        group.MapPut("/mappings", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, true, async (db, actor, ct) => await ShopAccounting.UpdateMappingAsync(db, actor,
                await ShopProcurementEndpoints.BodyAsync<ShopAccountMappingUpdate>(context, ct, "科目映射"), ct)));
        group.MapGet("/opening-balances", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, false, (db, _, ct) => ShopAccounting.OpeningBalancesAsync(db,
                QueryMonthPart(context, "year").GetValueOrDefault(), QueryMonthPart(context, "month").GetValueOrDefault(), ct)));
        group.MapPost("/opening-balances", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, true, async (db, actor, ct) => await ShopAccounting.ReplaceOpeningAsync(db, actor,
                await ShopProcurementEndpoints.BodyAsync<ShopAccountingOpeningUpdate>(context, ct, "期初余额"), ct)));
        group.MapShopVouchers(repository);
        group.MapShopOpenItems(repository);
        group.MapShopReports(repository);
        return group;
    }

    private static int? QueryMonthPart(HttpContext context, string name) =>
        ShopProcurementEndpoints.QueryNumber<int>(context.Request.Query, name);

    internal static async Task<IResult> ExecuteAsync<T>(HttpContext context, Func<HttpContext, ShopOperationsRepository> repository,
        bool write, Func<NpgsqlConnection, Guid, CancellationToken, Task<T>> operation, bool ownerOnly = false)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();
        if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) || actor == Guid.Empty)
            return Forbidden();

        var ct = context.RequestAborted;
        try
        {
            await using var db = await repository(context).OpenAsync(ct);
            var role = await ShopStaffAuthorization.GetRoleAsync(db, actor, ct, exposeCashier: true);
            if (ownerOnly ? role != "Owner" : role is not ("Owner" or "Accountant") && (write || role != "Viewer"))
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
            return Results.Problem(detail: "会计服务暂时不可用。", statusCode: 503, type: "platform_unavailable");
        }
    }

    private static IResult Forbidden() =>
        Results.Problem(detail: "当前店铺角色无权执行总账操作。", statusCode: 403, type: "forbidden");
}
