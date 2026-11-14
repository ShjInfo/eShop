using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static eShop.Shop.API.ShopLedger;

namespace eShop.Shop.API;

internal static class ShopReportEndpoints
{
    internal static void MapShopReports(this RouteGroupBuilder group, Func<HttpContext, ShopOperationsRepository> repository)
    {
        group.MapGet("/ledger", async Task<IResult> (HttpContext context) =>
            await ShopAccountingEndpoints.ExecuteAsync(context, repository, false, (db, _, ct) =>
            {
                var query = context.Request.Query;
                var today = DateOnly.FromDateTime(DateTime.UtcNow);
                var month = new Month(today.Year,today.Month);
                var from = Date(query,"from") ?? month.From;
                var to = Date(query,"to") ?? new Month(from.Year,from.Month).To;
                return LedgerAsync(db, ShopProcurementEndpoints.QueryNumber<long>(query,"accountId"), from,to,
                    Single(query,"auxiliary"), PageIndex(query), PageSize(query), ct);
            }));
        MapPeriodReport("/account-balances", (db, month, page, size, ct) => TrialAsync(db, month, page, size, ct));
        MapPeriodReport("/trial-balance", (db, month, page, size, ct) => TrialAsync(db, month, page, size, ct));
        MapPeriodReport("/income-statement", (db, month, page, size, ct) => ShopReports.IncomeAsync(db, month, page, size, ct));
        MapPeriodReport("/balance-sheet", (db, month, page, size, ct) => ShopReports.BalanceSheetAsync(db, month, page, size, ct));
        MapPeriodReport("/cash-flow", (db, month, page, size, ct) => ShopReports.CashFlowAsync(db, month, page, size, ct));
        MapPeriodReport("/sales-channels", (db, month, _, _, ct) => ShopReports.SalesChannelsAsync(db, month, ct));
        group.MapShopReportExports(repository);
        group.MapGet("/periods/{year:int}/{month:int}/close-check", (HttpContext context, int year, int month) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, false, (db, _, ct) =>
                ShopPeriodClose.PreviewAsync(db, CalendarMonth(year,month), ct)));
        group.MapPost("/periods/{year:int}/{month:int}/close", (HttpContext context, int year, int month) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, true, (db, actor, ct) =>
                ShopPeriodClose.CloseAsync(db, actor, CalendarMonth(year,month), ct), ownerOnly: true));
        group.MapPost("/periods/{year:int}/{month:int}/reopen", (HttpContext context, int year, int month) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, true, async (db, actor, ct) =>
                await ShopPeriodClose.ReopenAsync(db, actor, CalendarMonth(year,month),
                    await ShopProcurementEndpoints.BodyAsync<ShopPeriodReopenRequest>(context,ct,"期间重开"), ct), ownerOnly: true));

        void MapPeriodReport<T>(string route, Func<Npgsql.NpgsqlConnection,Month,int,int,CancellationToken,Task<T>> report) =>
            group.MapGet(route, async Task<IResult> (HttpContext context) =>
                await ShopAccountingEndpoints.ExecuteAsync(context, repository, false, async (db, _, ct) =>
                {
                    var query = context.Request.Query;
                    return await report(db, await MonthAsync(db, Single(query,"period"),ct), PageIndex(query), PageSize(query), ct);
                }));
    }

    private static int PageIndex(IQueryCollection query) => ShopProcurementEndpoints.QueryNumber<int>(query,"pageIndex") ?? 0;
    private static int PageSize(IQueryCollection query) => ShopProcurementEndpoints.QueryNumber<int>(query,"pageSize") ?? 20;

    private static Month CalendarMonth(int year, int month) =>
        year is >=1 and <=9999 && month is >=1 and <=12 ? new(year,month) : throw ShopProcurement.Invalid("期间无效。");

    internal static string? Single(IQueryCollection query, string name) =>
        !query.TryGetValue(name,out var values) ? null
        : values.Count==1 ? values[0] : throw ShopProcurement.Invalid($"参数 {name} 只能提供一次。");

    internal static DateOnly? Date(IQueryCollection query, string name)
    {
        var value = Single(query,name);
        if (value is null)
            return null;
        return DateOnly.TryParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)
            ? date : throw ShopProcurement.Invalid($"日期 {name} 无效。");
    }
}
