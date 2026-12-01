using System.Globalization;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using eShop.ProductDisplay;
using eShop.Shop.API;

namespace eShop.PlatformAdmin.API;

public sealed record ProductShareTarget(int ShopId, long Id, bool IsBundle = false, DateOnly? PreviewDay = null);
public sealed record ProductShareDocument(string Name, string Description, decimal Price, string Currency,
    string ShopName, string[] Components, bool HasImage)
{
    public ProductDisplayInput? Display { get; init; }
    public bool IsPreview { get; init; }
    public ProductShareTarget? Target { get; init; }
    public bool RequiresSelection { get; init; }
}
public sealed record ProductShareImage(byte[] Bytes, string MimeType);
public interface IProductShareReader
{
    Task<ProductShareDocument?> ReadAsync(ProductShareTarget target, CancellationToken ct);
    Task<ProductShareImage?> ReadImageAsync(ProductShareTarget target, CancellationToken ct);
}

public static class ProductSharePages
{
    public static void MapProductSharePages(this WebApplication app)
    {
        var pages = app.MapGroup("/share").AllowAnonymous().RequireRateLimiting("public-nearby");
        pages.MapGet("/catalog/products/{id:int}", (int id, HttpContext c, IProductShareReader reader) =>
            RespondAsync(c, reader, new(0, id)));
        pages.MapGet("/shops/{shopId:int}/products/{id:int}", (int shopId, int id, HttpContext c, IProductShareReader reader) =>
            RespondAsync(c, reader, new(shopId > 0 ? shopId : -1, id)));
        pages.MapGet("/shops/{shopId:int}/bundles/{id:long}", (int shopId, long id, HttpContext c, IProductShareReader reader) =>
            RespondAsync(c, reader, new(shopId > 0 ? shopId : -1, id, true)));
        if (app.Environment.IsDevelopment())
            pages.MapGet("/preview/{day}/products/{id:int}", (string day, int id, HttpContext c, IProductShareReader reader) =>
                DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    && Math.Abs(date.DayNumber - DateOnly.FromDateTime(DateTime.UtcNow).DayNumber) <= 31
                    ? RespondAsync(c, reader, new(0, id, PreviewDay: date))
                    : Task.FromResult(Page("商品不可用", "预览链接日期无效。", 404)));
    }

    private static async Task<IResult> RespondAsync(HttpContext context, IProductShareReader reader, ProductShareTarget target)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; script-src 'self'; img-src 'self'; connect-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";
        if (target.Id <= 0 || target.ShopId < 0 || (target.ShopId == 0 && target.IsBundle))
            return Page("商品不可用", "链接中的店铺或商品标识无效。", 404);
        try
        {
            if (context.Request.Query["script"] == "1")
                return Results.Content(ProductSharePageAssets.Script, "application/javascript; charset=utf-8");
            var product = await reader.ReadAsync(target, context.RequestAborted);
            if (product is null) return Page("商品不可用", "商品不存在、已下架，或店铺暂不可访问。", 404);
            if (context.Request.Query["image"] == "1")
                return await reader.ReadImageAsync(target, context.RequestAborted) is { } image
                    ? Results.File(image.Bytes, image.MimeType) : Results.NotFound();
            return Results.Content(Render(product with { Target = target }), "text/html; charset=utf-8");
        }
        catch (ShopRegistrationException error) when (error.StatusCode is 404 or 423)
        {
            return Page("商品不可用", "商品不存在、已下架，或店铺暂不可访问。", 404);
        }
        catch (Exception error) when (error is ShopRegistrationException or HttpRequestException or Npgsql.NpgsqlException or InvalidDataException or IOException or JsonException or TaskCanceledException)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ProductShare")
                .LogWarning("Product share unavailable: {Type}", error.GetType().Name);
            return Page("暂时无法加载商品", "请稍后重新打开此链接。", 503);
        }
    }

    internal static string Render(ProductShareDocument product) => Shell(product.Name, ProductSharePageAssets.Render(product));

    private static IResult Page(string title, string message, int status) => Results.Content(Shell(title,
        $"<h1>{HtmlEncoder.Default.Encode(title)}</h1><p>{HtmlEncoder.Default.Encode(message)}</p>"),
        "text/html; charset=utf-8", statusCode: status);

    private static string Shell(string title, string content) => $$$"""
        <!doctype html><html lang=zh-CN><head><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1">
        <title>{{{HtmlEncoder.Default.Encode(title)}}} · 街商汇</title><style>
        *{box-sizing:border-box}body{margin:0;background:#f5f6f7;color:#202520;font:16px/1.6 system-ui,sans-serif}
        main{max-width:680px;margin:24px auto;background:white;border-radius:16px;padding:24px}
        .shop{color:#247847;margin-bottom:16px}.photo{display:block;width:100%;max-height:440px;object-fit:contain;background:#fafafa;border-radius:12px}
        .placeholder{padding:80px;text-align:center;background:#fafafa;color:#777}h1{font-size:24px;margin:20px 0 8px}
        .price{color:#e1251b;font-size:28px;font-weight:700}.price small,.note{font-size:13px;font-weight:400;color:#777}
        .description{white-space:pre-wrap;margin-top:20px}h2{font-size:18px}.note{border-top:1px solid #eee;padding-top:16px}
        {{{ProductSharePageAssets.Style}}}
        @media(max-width:700px){main{margin:0;border-radius:0;padding:20px}}
        </style></head><body><main>{{{content}}}</main></body></html>
        """;
}

internal sealed class ProductShareReader(HostedShopRuntime runtime, IHttpClientFactory clients) : IProductShareReader
{
    public async Task<ProductShareDocument?> ReadAsync(ProductShareTarget target, CancellationToken ct)
    {
        if (target.PreviewDay is { } day)
        {
            var preview = CatalogPreviewData.Create(day).SingleOrDefault(item => item.Id == target.Id);
            return preview is null ? null : new(preview.Name, preview.Description, preview.Display.Price, "CNY", "街商汇 · 模拟商品",
                preview.Components.Select(part => $"{part.Name} × {part.Quantity}").ToArray(), true)
                { Display = preview.Display, IsPreview = true };
        }
        if (target.ShopId == 0)
        {
            using var response = await clients.CreateClient("ProductShareCatalog").GetAsync($"api/catalog/items/{target.Id}?api-version=2.0", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var data = json.RootElement;
            return new(data.GetProperty("name").GetString() ?? "商品", data.TryGetProperty("description", out var description)
                ? description.GetString() ?? "" : "", data.GetProperty("price").GetDecimal(), "CNY", "街商汇", [], true)
                { Display = ReadDisplay(data, data.GetProperty("price").GetDecimal()), RequiresSelection = data.TryGetProperty("variants", out var variant) && variant.ValueKind == JsonValueKind.Object && variant.TryGetProperty("values", out var values) && values.GetArrayLength() > 0 };
        }
        var catalog = await runtime.OpenAsync(target.ShopId, ct);
        var shop = await catalog.GetShopAsync(ct);
        if (shop is null) return null;
        if (target.IsBundle)
        {
            var bundle = (await new HostedShopCommerce(catalog.ConnectionString).GetBundlesAsync(ct)).SingleOrDefault(row => row.Id == target.Id);
            return bundle is null ? null : new(bundle.Name, "整套组合商品", bundle.TotalPrice, shop.DefaultCurrencyCode, shop.Name,
                bundle.Components.Select(part => $"{part.Name} × {part.Quantity}").ToArray(), bundle.Components.Length > 0)
                { Display = new(bundle.TotalPrice, HasBundle: true) };
        }
        var item = await catalog.GetItemAsync(checked((int)target.Id), ct, includeUnpublished: false);
        return item is null || !item.Published ? null : new(item.Name, item.Description ?? "", item.Price,
            shop.DefaultCurrencyCode, shop.Name, [], item.PictureFileName is not null)
            { Display = FromVariants(item.Price, item.Variants), RequiresSelection = item.Variants?.Values.Length > 0 };
    }

    public async Task<ProductShareImage?> ReadImageAsync(ProductShareTarget target, CancellationToken ct)
    {
        if (target.PreviewDay is { } day)
        {
            var preview = CatalogPreviewData.Create(day).SingleOrDefault(item => item.Id == target.Id);
            if (preview is null) return null;
            var file = Path.Combine(AppContext.BaseDirectory, "PreviewImages", preview.ImageName);
            return File.Exists(file) ? new(await File.ReadAllBytesAsync(file, ct), "image/png") : null;
        }
        if (target.ShopId == 0)
        {
            using var response = await clients.CreateClient("ProductShareCatalog").GetAsync($"api/catalog/items/{target.Id}/pic?api-version=2.0", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            var mime = response.Content.Headers.ContentType?.MediaType;
            return mime is "image/png" or "image/jpeg" or "image/webp" or "image/gif"
                ? new(await response.Content.ReadAsByteArrayAsync(ct), mime) : null;
        }
        var catalog = await runtime.OpenAsync(target.ShopId, ct);
        var id = target.IsBundle ? 0 : checked((int)target.Id);
        if (target.IsBundle)
        {
            var bundle = (await new HostedShopCommerce(catalog.ConnectionString).GetBundlesAsync(ct)).SingleOrDefault(row => row.Id == target.Id);
            if (bundle is null || bundle.Components.Length == 0) return null;
            id = bundle.Components[0].ProductId;
        }
        return await catalog.GetImageAsync(id, ct, includeUnpublished: false) is { } picture &&
            picture.MimeType is "image/png" or "image/jpeg" or "image/webp" or "image/gif"
            ? new(await File.ReadAllBytesAsync(picture.Path, ct), picture.MimeType) : null;
    }

    private static ProductDisplayInput ReadDisplay(JsonElement product, decimal price)
    {
        var variants = product.TryGetProperty("variants", out var value) && value.ValueKind == JsonValueKind.Object
            ? value.Deserialize<ShopVariantConfiguration>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) : null;
        return FromVariants(price, variants) with
        {
            HasBundle = product.TryGetProperty("hasBundleOffer", out var bundle) && bundle.ValueKind == JsonValueKind.True,
            HasLottery = variants?.HasPurchaseLottery ?? (product.TryGetProperty("hasPurchaseLottery", out var lottery) && lottery.ValueKind == JsonValueKind.True),
            AverageRating = product.TryGetProperty("averageRating", out var rating) && rating.ValueKind == JsonValueKind.Number && rating.TryGetDecimal(out var score) ? score : null,
            TrialMode = variants?.TrialMode ?? (product.TryGetProperty("trialMode", out var trial) && trial.ValueKind == JsonValueKind.String ? trial.GetString() ?? "None" : "None")
        };
    }

    private static ProductDisplayInput FromVariants(decimal price, ShopVariantConfiguration? variants) => new(price,
        variants?.Offer is { } offer ? new(offer.IsPercentage, offer.Discount, offer.StartsAt, offer.EndsAt) : null,
        variants?.QuantityPrices?.Select(tier => new DisplayTier(tier.MinimumQuantity, tier.UnitPrice)).ToArray(),
        variants?.Values?.Any(value => value.PriceAdjustment != 0) == true || variants?.Combinations?.Any(value => value.PriceAdjustment != 0) == true,
        AllowsCoupons: variants?.AllowsCoupons == true, AllowsRatings: variants?.AllowsRatings != false,
        TrialMode: variants?.TrialMode ?? "None", HasLottery: variants?.HasPurchaseLottery == true,
        TrialTerms: variants?.TrialTerms, LotteryTerms: variants?.LotteryTerms);
}
