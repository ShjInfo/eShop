using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopRefundEndpoints
{
    public static void MapShopRefundCallback(this IEndpointRouteBuilder routes,
        Func<HttpContext, CancellationToken, Task<ShopOperationsRepository>> repository)
    {
        routes.MapPost("/api/shop/refunds/callback", async Task<IResult> (HttpContext context) =>
        {
            var ct = context.RequestAborted;
            var config = context.RequestServices.GetRequiredService<IConfiguration>();
            var (trusted, confirmation, envelope) =
                await ShopRefundSignature.ReadCallbackAsync<ShopRefundConfirmation>(context.Request,
                    config["RefundCallbacks:ShopSecret"], "shop-refund-v1", ShopRefundSignature.TimestampHeader,
                    ShopRefundSignature.SignatureHeader, ct, useEnvelope: true,
                    requireEnvelope: config.GetValue<bool>("RefundCallbacks:RequireEventEnvelope"));
            if (!trusted)
                return Problem("退款确认签名无效。", 401, "untrusted_refund");
            if (confirmation is null || !confirmation.IsValid())
                return Problem("退款确认格式、金额或状态无效。", 400, "validation_error");
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                await using var db = await (await repository(context, ct)).OpenAsync(ct);
                return Results.Ok(await ShopRefunds.ApplyAsync(db, confirmation, ct, envelope));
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
                return Problem("退款暂不可过账，请重试。", 503, "platform_unavailable");
            }
        }).AllowAnonymous();
    }

    internal static RouteGroupBuilder MapShopRefundRead(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop/refunds").RequireAuthorization();
        group.MapGet("/orders/{orderId:long}", async Task<IResult> (HttpContext context, long orderId) =>
            await ReadAsync(context, orderId, null));
        group.MapGet("/{refundKey:guid}", async Task<IResult> (HttpContext context, Guid refundKey) =>
            await ReadAsync(context, null, refundKey));
        return group;

        async Task<IResult> ReadAsync(HttpContext context, long? orderId, Guid? refundKey)
        {
            if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) || actor == Guid.Empty)
                return Results.Forbid();
            var ct = context.RequestAborted;
            try
            {
                await using var db = await repository(context).OpenAsync(ct);
                if (await ShopStaffAuthorization.GetRoleAsync(db, actor, ct) is not ("Owner" or "Accountant"))
                    return Results.Forbid();
                context.Response.Headers.CacheControl = "no-store";
                var id = orderId ?? await ShopRefunds.FindRefundOrderAsync(db, refundKey!.Value, ct);
                return Results.Ok(await ShopRefunds.ReadAsync(db, id, ct));
            }
            catch (ShopOperationException error)
            {
                return Problem(error.Message, error.StatusCode, error.Type);
            }
        }
    }

    private static IResult Problem(string detail, int status, string type) =>
        Results.Problem(detail: detail, statusCode: status, type: type);
}
