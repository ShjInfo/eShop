using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopOpeningStockEndpoints
{
    private static readonly object ScopeKey = new();

    public static RouteGroupBuilder MapShopOpeningStock(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop/inventory").RequireAuthorization();
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            if (context.User.Identity?.IsAuthenticated != true)
                return Results.Unauthorized();
            if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) || actor == Guid.Empty)
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var ct = context.RequestAborted;
            try
            {
                await using var db = await repository(context).OpenAsync(ct);
                if (!await ShopStaffAuthorization.HasRoleAsync(db, actor,
                        HttpMethods.IsGet(context.Request.Method) && !context.Request.Path.Value!.TrimEnd('/').EndsWith("/draft", StringComparison.OrdinalIgnoreCase)
                            && !context.Request.Path.Value!.TrimEnd('/').EndsWith("/financial-record", StringComparison.OrdinalIgnoreCase)
                            && !context.Request.Path.Value!.TrimEnd('/').EndsWith("/scan", StringComparison.OrdinalIgnoreCase)
                            && !context.Request.Path.Value!.TrimEnd('/').EndsWith("/bridge", StringComparison.OrdinalIgnoreCase) ? "Viewer" : "Owner", ct))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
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
            catch (PostgresException error) when (error.SqlState is "22003" or "22023" or "23503" or "23505" or "23514")
            {
                return Results.Problem(detail: "期初库存数据存在冲突，请核对后重试。", statusCode: 409, type: "invalid_state");
            }
            catch (NpgsqlException error) when (error.IsTransient && !ct.IsCancellationRequested)
            {
                return Results.Problem(detail: "暂时无法确认店铺状态。", statusCode: 503, type: "platform_unavailable");
            }
        });

        group.MapGet("/opening/scan",(HttpContext context,DateOnly? openingDate,CancellationToken ct)=>
            ShopOpeningStockService.ScanAsync(Scope(context).Connection,openingDate,ct));
        group.MapGet("/opening/bridge",(HttpContext context,DateOnly? openingDate,CancellationToken ct)=>
            ShopOpeningStockService.BridgeAsync(Scope(context).Connection,openingDate,context.RequestServices.GetService<IShopOpeningBridgeAudit>() is not null,ct));
        group.MapPost("/opening/bridge/preview",(HttpContext context,ShopOpeningBridgeRequest request,CancellationToken ct)=>
            ShopOpeningStockService.PreviewBridgeAsync(Scope(context).Connection,request,context.RequestServices.GetService<IShopOpeningBridgeAudit>() is not null,ct));
        group.MapPost("/opening/bridge/confirm",(HttpContext context,ShopOpeningBridgeRequest request,CancellationToken ct)=>
            ShopOpeningStockService.ConfirmBridgeAsync(Scope(context).Connection,request,Scope(context).Actor,context.RequestServices.GetService<IShopOpeningBridgeAudit>(),ct));
        group.MapGet("/opening/draft", (HttpContext context, CancellationToken ct) =>
            ShopOpeningStockService.GetDraftAsync(Scope(context).Connection, ct));
        group.MapGet("/opening/parties", async (HttpContext context,CancellationToken ct) =>
        {
            var scope=Scope(context);
            if(!await ShopStaffAuthorization.HasRoleAsync(scope.Connection,scope.Actor,"Owner",ct))return Results.Forbid();
            return Results.Ok(await ShopOpeningStockService.OpeningPartiesAsync(scope.Connection,ct));
        });
        group.MapPut("/opening/draft", (HttpContext context, ShopOpeningDraft request, CancellationToken ct) =>
            ShopOpeningStockService.SaveDraftAsync(Scope(context).Connection, request, Scope(context).Actor, ct));
        group.MapPost("/opening/draft/preview", (HttpContext context, ShopOpeningRequest request, CancellationToken ct) =>
            ShopOpeningStockService.PreviewDraftAsync(Scope(context).Connection, request, ct));
        group.MapGet("/opening/orders", (HttpContext context, int? status, CancellationToken ct, int pageIndex = 0, int pageSize = 20) =>
            ShopOpeningStockService.GetOrdersAsync(Scope(context).Connection, status, pageIndex, pageSize, ct));
        group.MapGet("/opening/financial-record",(HttpContext context,CancellationToken ct)=>
            ShopOpeningStockService.FinancialRecordAsync(Scope(context).Connection,ct));
        group.MapPost("/opening/orders/{id:long}/review",
            (HttpContext context, long id, ShopOpeningOrderReviewRequest? request, CancellationToken ct) =>
                ShopOpeningStockService.ReviewAsync(Scope(context).Connection, id, request, Scope(context).Actor, ct));
        group.MapPost("/opening", (HttpContext context, ShopOpeningRequest? request, CancellationToken ct) =>
            ShopOpeningStockService.ExecuteAsync(Scope(context).Connection, request, Scope(context).Actor, ct,context.RequestServices.GetService<IShopOpeningBridgeAudit>()));
        group.MapGet("/reconciliation", (HttpContext context, CancellationToken ct) =>
            ShopOpeningStockService.ReconcileAsync(Scope(context).Connection, ct));
        group.MapGet("/opening/export", async Task<IResult> (HttpContext context, string? format, CancellationToken ct) =>
        {
            if (format is not (null or "json" or "csv"))
                throw new ShopOperationException("请选择 json 或 csv 导出格式。", 400);

            var lines = await ShopOpeningStockService.ExportAsync(Scope(context).Connection, ct);
            return format == "csv"
                ? Results.Stream(stream => WriteCsvAsync(stream, lines, ct), "text/csv; charset=utf-8", "inventory-opening.csv")
                : Results.Stream(stream => JsonSerializer.SerializeAsync(stream, lines, JsonSerializerOptions.Web, ct),
                    "application/json; charset=utf-8", "inventory-opening.json");
        });
        return group;
    }

    private static async Task WriteCsvAsync(Stream stream, IEnumerable<ShopOpeningLine> lines, CancellationToken ct)
    {
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteLineAsync(
            "productId,name,stockQuantity,openDemand,quantityOnHand,quantityReserved,unitCost,amount".AsMemory(), ct);
        foreach (var line in lines)
        {
            var name = line.Name.Replace("\"", "\"\"");
            var csv = string.Create(CultureInfo.InvariantCulture,
                $"{line.ProductId},\"{name}\",{line.StockQuantity},{line.OpenDemand},{line.QuantityOnHand},{line.QuantityReserved},{line.UnitCost},{line.Amount}");
            await writer.WriteLineAsync(csv.AsMemory(), ct);
        }
    }

    private static RequestScope Scope(HttpContext context) => (RequestScope)context.Items[ScopeKey]!;
    private sealed record RequestScope(NpgsqlConnection Connection, Guid Actor);
}
