using System.Security.Claims;
using eShop.Basket.API.Grpc;
using eShop.StoreCommerce;
using Grpc.Core;

namespace eShop.PlatformAdmin.API;

public sealed record ProductShareCartRequest(Guid[]? AttributeValueIds = null);
public sealed record ProductShareCartResult(int Count, int AddedUnits, bool IsBundle, string Message)
{
    // Count retains the legacy line-unit count; these fields make pieces and groups explicit.
    public long SingleItemCount { get; init; }
    public long BundleGroupCount { get; init; }
    public long PhysicalItemCount { get; init; }
}
public interface IProductShareCart
{
    Task<ProductShareCartResult> AddAsync(ProductShareTarget target, string subject, string bearer,
        Guid[] attributes, CancellationToken ct);
}

public static class ProductShareCartEndpoints
{
    public static void MapProductShareCart(this WebApplication app)
    {
        var commands = app.MapGroup("/share").RequireAuthorization("ShopApplicant").RequireRateLimiting("public-nearby");
        commands.MapPost("/session", ProductShareBrowserSession.Start);
        commands.MapPost("/logout", (HttpContext c) =>
        {
            if (!ProductShareBrowserSession.IsSameOriginCommand(c.Request)) return Results.BadRequest();
            ProductShareBrowserSession.Clear(c);
            return Results.NoContent();
        });
        commands.MapPost("/catalog/products/{id:int}/cart", (int id, HttpContext c, IProductShareCart cart) =>
            AddAsync(c, cart, new(0, id)));
        commands.MapPost("/shops/{shopId:int}/products/{id:int}/cart", (int shopId, int id, HttpContext c, IProductShareCart cart) =>
            AddAsync(c, cart, new(shopId > 0 ? shopId : -1, id)));
        commands.MapPost("/shops/{shopId:int}/bundles/{id:long}/cart", (int shopId, long id, HttpContext c, IProductShareCart cart) =>
            AddAsync(c, cart, new(shopId > 0 ? shopId : -1, id, true)));
    }

    private static async Task<IResult> AddAsync(HttpContext context, IProductShareCart cart, ProductShareTarget target)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!ProductShareBrowserSession.IsSameOriginCommand(context.Request)) return Results.BadRequest();
        var subject = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrEmpty(subject)) return Results.Unauthorized();
        if (target.Id <= 0 || target.ShopId < 0) return Results.BadRequest();
        try
        {
            var input = await context.Request.ReadFromJsonAsync<ProductShareCartRequest>(context.RequestAborted);
            var attributes = input?.AttributeValueIds ?? [];
            if (attributes.Length > 64 || attributes.Any(id => id == Guid.Empty) || attributes.Distinct().Count() != attributes.Length)
                return Results.BadRequest();
            var auth = context.Request.Headers.Authorization.ToString();
            if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Results.Unauthorized();
            if (await PlatformMessageAccess.CheckAsync(context) is { } denied) return denied;
            return Results.Ok(await cart.AddAsync(target, subject, auth[7..], attributes, context.RequestAborted));
        }
        catch (ShopRegistrationException error) { return Results.Problem(error.Message, statusCode: error.StatusCode); }
        catch (RpcException error) when (error.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied)
        { ProductShareBrowserSession.Clear(context); return Results.Problem("请重新登录后加购。", statusCode: 401); }
        catch (System.Text.Json.JsonException) { return Results.BadRequest(); }
        catch (BadHttpRequestException) { return Results.BadRequest(); }
        catch (Exception error) when (error is RpcException or Npgsql.NpgsqlException or HttpRequestException or IOException)
        { return Results.Problem("暂时无法加入购物车，请稍后重试。", statusCode: 503); }
    }
}

internal sealed class ProductShareCart(HostedShopRuntime runtime, eShop.Basket.API.Grpc.Basket.BasketClient basket, IProductShareReader reader) : IProductShareCart
{
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    public async Task<ProductShareCartResult> AddAsync(ProductShareTarget target, string subject, string bearer,
        Guid[] attributes, CancellationToken ct)
    {
        if (target.PreviewDay is not null) throw new ShopRegistrationException("模拟商品不能加入真实购物车。", 400);
        var gate = Gates[(int)((uint)StringComparer.Ordinal.GetHashCode(subject) % (uint)Gates.Length)];
        await gate.WaitAsync(ct);
        try
        {
            var product = await reader.ReadAsync(target, ct) ?? throw new ShopRegistrationException("商品已下架或不可购买。", 404);
            if (product.RequiresSelection && attributes.Length == 0)
                throw new ShopRegistrationException("该商品请在街商汇 App 中选择规格后加购。", 409);
            if (target.ShopId > 0)
            {
                var catalog = await runtime.OpenAsync(target.ShopId, ct);
                var commerce = new HostedShopCommerce(catalog.ConnectionString);
                var cart = await commerce.GetCartAsync(subject, ct);
                var bundle = target.IsBundle
                    ? (await commerce.GetBundlesAsync(ct)).SingleOrDefault(item => item.Id == target.Id) : null;
                var change = ShopChange(cart, target, attributes, bundle);
                var updated = await commerce.ChangeAsync(subject, change, ct);
                return StoreResult(updated, bundle?.Components.Sum(part => part.Quantity) ?? 1, target.IsBundle);
            }
            if (attributes.Length > 0)
                throw new ShopRegistrationException("该商品请在街商汇 App 中选择规格后加购。", 409);
            var headers = new Metadata { { "authorization", "Bearer " + bearer } };
            var snapshot = await basket.GetBasketAsync(new(), headers, cancellationToken: ct);
            var update = PlatformChange(snapshot, checked((int)target.Id));
            var result = await basket.UpdateBasketAsync(update, headers, cancellationToken: ct);
            return PlatformResult(result);
        }
        finally { gate.Release(); }
    }

    internal static ProductShareCartResult StoreResult(StoreCart cart, int addedUnits, bool isBundle)
    {
        var singles = cart.Items.Where(item => item.BundleId is null).Sum(item => (long)item.Quantity);
        var groups = cart.Items.Where(item => item.BundleId is not null).Sum(item => (long)item.Quantity);
        var physical = singles + cart.Items.Where(item => item.BundleId is not null)
            .Sum(item => item.Components.Sum(part => (long)part.Quantity) * item.Quantity);
        return new(cart.Items.Sum(item => item.Quantity), addedUnits, isBundle,
            isBundle ? "组合中的全部商品已加入购物车一组。" : "已加入购物车一件。")
        { SingleItemCount = singles, BundleGroupCount = groups, PhysicalItemCount = physical };
    }

    internal static ProductShareCartResult PlatformResult(CustomerBasketResponse basket)
    {
        var count = basket.Items.Sum(item => item.Quantity);
        return new(count, 1, false, "已加入购物车一件。")
        { SingleItemCount = count, BundleGroupCount = 0, PhysicalItemCount = count };
    }

    internal static StoreCartChange ShopChange(StoreCart cart, ProductShareTarget target, Guid[] attributes, StoreBundleOption? bundle)
    {
        if (target.IsBundle)
        {
            if (bundle is null || !bundle.CanPurchase || bundle.Components.Length == 0)
                throw new ShopRegistrationException("组合已下架或库存不足，请刷新后重试。", 409);
            return new(0, checked((cart.Items.FirstOrDefault(item => item.BundleId == target.Id)?.Quantity ?? 0) + 1), cart.Revision)
            { BundleId = target.Id };
        }
        var existing = cart.Items.FirstOrDefault(item => item.ProductId == target.Id && item.BundleId is null &&
            item.AttributeValueIds.Order().SequenceEqual(attributes.Order()));
        return new(checked((int)target.Id), checked((existing?.Quantity ?? 0) + 1), cart.Revision)
        { AttributeValueIds = attributes };
    }

    internal static UpdateBasketRequest PlatformChange(CustomerBasketResponse snapshot, int productId)
    {
        var result = new UpdateBasketRequest();
        result.Items.Add(snapshot.Items.Select(item => item.Clone()));
        var existing = result.Items.FirstOrDefault(item => item.ProductId == productId);
        if (existing is null) result.Items.Add(new BasketItem { ProductId = productId, Quantity = 1 });
        else existing.Quantity = checked(existing.Quantity + 1);
        return result;
    }
}
