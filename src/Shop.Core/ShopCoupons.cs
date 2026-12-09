using Dapper;
using eShop.Coupons;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Npgsql;

namespace eShop.Shop.API;

public sealed partial class ShopCatalogRepository
{
    public async Task<ShopCoupon[]> GetCouponsAsync(CancellationToken ct)
    {
        await using var connection = await OpenConnectionAsync(ct);
        return (await connection.QueryAsync<ShopCoupon>(new CommandDefinition(
            "SELECT Id,Code,Name,IsPercentage,Discount,Enabled FROM dbo.ShopCoupon ORDER BY Id DESC", cancellationToken: ct))).ToArray();
    }

    public async Task<ShopCoupon?> SaveCouponAsync(long? id, ShopCoupon coupon, CancellationToken ct)
    {
        var code = coupon.Code?.Trim().ToUpperInvariant();
        var name = coupon.Name?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length > 50 || code.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new ArgumentException("券码须为 1 到 50 位英文字母、数字、连字符或下划线。");
        if (string.IsNullOrEmpty(name) || name.Length > 100 || name.Any(char.IsControl))
            throw new ArgumentException("请输入有效的优惠券名称，最多 100 字。");
        if (coupon.Discount <= 0 || coupon.Discount > (coupon.IsPercentage ? 100m : 99999999999999.9999m)
            || decimal.Round(coupon.Discount, 4) != coupon.Discount)
            throw new ArgumentException("优惠须大于零，百分比不得超过 100%，最多保留 4 位小数。");

        const string columns = " RETURNING Id,Code,Name,IsPercentage,Discount,Enabled";
        var sql = id is null
            ? "INSERT INTO dbo.ShopCoupon(Code,Name,IsPercentage,Discount,Enabled) VALUES (@Code,@Name,@IsPercentage,@Discount,@Enabled)"
            : "UPDATE dbo.ShopCoupon SET Code=@Code,Name=@Name,IsPercentage=@IsPercentage,Discount=@Discount,Enabled=@Enabled WHERE Id=@Id";
        await using var connection = await OpenConnectionAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<ShopCoupon>(new CommandDefinition(sql + columns,
            new { Id = id, Code = code, Name = name, coupon.IsPercentage, coupon.Discount, coupon.Enabled }, cancellationToken: ct));
    }

    public async Task<bool> DeleteCouponAsync(long id, CancellationToken ct)
    {
        await using var connection = await OpenConnectionAsync(ct);
        return await connection.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.ShopCoupon WHERE Id=@Id",
            new { Id = id }, cancellationToken: ct)) > 0;
    }
}

public static class ShopCouponEndpoints
{
    public static void MapShopCoupons(this WebApplication app)
    {
        app.MapOwnedCatalogGroup("/api/coupons").MapCouponOperations(context => context.RequestServices.GetRequiredService<ShopCatalogRepository>());
    }

    internal static RouteGroupBuilder MapOwnedCatalogGroup(this WebApplication app, string path)
    {
        var routes = app.MapGroup(path).RequireAuthorization();
        routes.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var repository = context.RequestServices.GetRequiredService<ShopCatalogRepository>();
            var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
            return (await authorization.AuthorizeAsync(context.User,
                await repository.GetOwnershipAsync(context.RequestAborted), OwnershipRequirement.Shop)).Succeeded
                ? await next(invocation)
                : Results.Forbid();
        });
        return routes;
    }

    public static void MapCouponOperations(this RouteGroupBuilder routes, Func<HttpContext, ShopCatalogRepository> repository)
    {
        routes.AddEndpointFilter(async (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(invocation); }
            catch (ArgumentException ex) { return Results.Problem(ex.Message, statusCode: 400); }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            { return Results.Problem("本店已存在相同券码。", statusCode: 409); }
        });
        routes.MapGet("", async (HttpContext context, CancellationToken ct) =>
            Results.Ok(await repository(context).GetCouponsAsync(ct)));
        routes.MapPost("", async (ShopCoupon coupon, HttpContext context, CancellationToken ct) =>
            Results.Ok(await repository(context).SaveCouponAsync(null, coupon, ct)));
        routes.MapPut("/{id:long}", async (long id, ShopCoupon coupon, HttpContext context, CancellationToken ct) =>
            await repository(context).SaveCouponAsync(id, coupon, ct) is { } saved ? Results.Ok(saved) : Results.NotFound());
        routes.MapDelete("/{id:long}", async (long id, HttpContext context, CancellationToken ct) =>
            await repository(context).DeleteCouponAsync(id, ct) ? Results.NoContent() : Results.NotFound());
    }
}
