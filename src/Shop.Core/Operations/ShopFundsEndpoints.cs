using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopFundsEndpoints
{
    private enum Access { Read, ManageAccounts, PostFunds }

    internal static RouteGroupBuilder MapShopFunds(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop/funds").RequireAuthorization();
        group.MapGet("/access", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, Access.Read, async (db, actor, ct) =>
                new ShopFinanceRole((await ShopStaffAuthorization.GetRoleAsync(db, actor, ct, exposeCashier: true))!)));
        group.MapGet("/accounts", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, Access.Read, (db, _, ct) => ShopFunds.AccountsAsync(db, ct)));
        group.MapPost("/accounts", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, Access.ManageAccounts, async (db, actor, ct) => await ShopFunds.CreateAccountAsync(db, actor,
                await ShopProcurementEndpoints.BodyAsync<ShopFundAccountCreate>(context, ct, "资金账户"), ct)));
        group.MapPut("/accounts", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, Access.ManageAccounts, async (db, actor, ct) => await ShopFunds.UpdateAccountAsync(db, actor,
                await ShopProcurementEndpoints.BodyAsync<ShopFundAccountUpdate>(context, ct, "资金账户"), ct)));
        group.MapPost("/accounts/{id:long}/toggle", (HttpContext context, long id) =>
            ExecuteAsync(context, repository, Access.ManageAccounts, async (db, actor, ct) => await ShopFunds.ToggleAccountAsync(db, actor, id,
                await ShopProcurementEndpoints.BodyAsync<ShopFundAccountToggle>(context, ct, "资金账户"), ct)));
        group.MapGet("/transactions", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, Access.Read, (db, _, ct) =>
            {
                var query = context.Request.Query;
                return ShopFunds.TransactionsAsync(db, AccountId(query), Date(query, "from"), Date(query, "to"),
                    query.TryGetValue("sourceType", out var source) ? source.ToString() : null,
                    ShopProcurementEndpoints.QueryNumber<int>(query, "pageIndex") ?? 0,
                    ShopProcurementEndpoints.QueryNumber<int>(query, "pageSize") ?? 20, ct, ShopGrossProfitEndpoints.Channel(query));
            }));
        group.MapGet("/balances", async Task<IResult> (HttpContext context) =>
            await ExecuteAsync(context, repository, Access.Read, (db, _, ct) =>
            {
                var query = context.Request.Query;
                return ShopFunds.BalancesAsync(db, AccountId(query), Date(query, "from"), Date(query, "to"), ct);
            }));
        MapPosting("/receipts", 1);
        MapPosting("/payments", 2);
        group.MapPost("/transactions/{id:long}/reverse", (HttpContext context, long id) =>
            ExecuteAsync(context, repository, Access.PostFunds, async (db, actor, ct) => await ShopFunds.ReverseAsync(db, actor, id,
                ShopProcurementEndpoints.Key(context), await ShopProcurementEndpoints.BodyAsync<ShopFundReverse>(context, ct, "冲销"), ct)));
        return group;

        void MapPosting(string route, int direction) =>
            group.MapPost(route, async Task<IResult> (HttpContext context) =>
                await ExecuteAsync(context, repository, Access.PostFunds, async (db, actor, ct) => await ShopFunds.RecordManualAsync(db, actor,
                    direction, ShopProcurementEndpoints.Key(context),
                    await ShopProcurementEndpoints.BodyAsync<ShopFundPost>(context, ct, "收付款"), ct)));
    }

    private static async Task<IResult> ExecuteAsync<T>(HttpContext context,
        Func<HttpContext, ShopOperationsRepository> repository, Access access,
        Func<NpgsqlConnection, Guid, CancellationToken, Task<T>> operation)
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
            var allowed = access switch
            {
                Access.Read => role is "Owner" or "Cashier" or "Accountant" or "Viewer",
                Access.ManageAccounts => role == "Owner",
                Access.PostFunds => role is "Owner" or "Cashier",
                _ => false
            };
            if (!allowed)
                return Forbidden();
            return Results.Ok(await operation(db, actor, ct));
        }
        catch (ShopOperationException error)
        {
            return Results.Problem(detail: error.Message, statusCode: error.StatusCode, type: error.Type);
        }
        catch (NpgsqlException error) when (error.IsTransient && !ct.IsCancellationRequested)
        {
            return Results.Problem(detail: "资金服务暂时不可用。", statusCode: 503, type: "platform_unavailable");
        }
    }

    private static IResult Forbidden() =>
        Results.Problem(detail: "当前店铺角色无权执行资金操作。", statusCode: 403, type: "forbidden");

    private static long? AccountId(IQueryCollection query) => ShopProcurementEndpoints.QueryNumber<long>(query, "accountId");

    private static DateTime? Date(IQueryCollection query, string name)
    {
        if (!query.TryGetValue(name, out var values))
            return null;
        if (values.Count != 1 || !DateTimeOffset.TryParse(values[0], CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var value))
            throw ShopFunds.Invalid($"查询参数 {name} 无效。");
        return value.UtcDateTime;
    }
}
