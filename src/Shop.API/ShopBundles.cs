using Dapper;
using eShop.Bundles;

namespace eShop.Shop.API;

public sealed partial class ShopCatalogRepository
{
    private sealed record BundleRow(long Id, string Name, decimal TotalPrice, int ProductId, int Quantity, string ProductName);
    private sealed record BundleProduct(int Id, string Name);
    private sealed record BundleTierRow(long BundleId, int MinimumQuantity, decimal UnitPrice);

    public async Task<ShopBundle[]> GetBundlesAsync(CancellationToken ct)
    {
        await using var connection = await OpenConnectionAsync(ct);
        var rows = await connection.QueryAsync<BundleRow>(new CommandDefinition("""
            SELECT b.Id,b.Name,b.TotalPrice,p.Id::int ProductId,l.Quantity,p.Name ProductName
            FROM dbo.ShopBundle b JOIN dbo.ShopBundleLine l ON l.BundleId=b.Id JOIN dbo.Product p ON p.Id=l.ProductId
            ORDER BY b.Id DESC,p.Id
            """, cancellationToken: ct));
        var tiers = (await connection.QueryAsync<BundleTierRow>(new CommandDefinition("""
            SELECT BundleId,MinimumQuantity,UnitPrice FROM dbo.ShopBundlePriceTier ORDER BY MinimumQuantity
            """, cancellationToken: ct))).ToLookup(row => row.BundleId);
        return rows.GroupBy(row => new { row.Id, row.Name, row.TotalPrice })
            .Select(group => new ShopBundle(group.Key.Id, group.Key.Name, group.Key.TotalPrice,
                group.Select(row => new ShopBundleLine(row.ProductId, row.Quantity, row.ProductName)).ToArray())
                { PriceTiers = tiers[group.Key.Id].Select(tier => new ShopBundlePriceTier(tier.MinimumQuantity, tier.UnitPrice)).ToArray() })
            .ToArray();
    }

    public async Task<ShopBundle?> SaveBundleAsync(long? id, ShopBundle bundle, CancellationToken ct)
    {
        var name = bundle.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100 || name.Any(char.IsControl))
            throw new ArgumentException("请输入有效的套餐名称，最多 100 字。");
        if (bundle.TotalPrice < 0 || bundle.TotalPrice > 99999999999999.9999m || decimal.Round(bundle.TotalPrice, 4) != bundle.TotalPrice)
            throw new ArgumentException("套餐总价须为非负金额，最多保留 4 位小数。");
        if (bundle.Lines is not { Length: >= 1 and <= 100 } lines
            || lines.Any(line => line is null || line.ProductId <= 0 || line.Quantity <= 0)
            || lines.Select(line => line.ProductId).Distinct().Count() != lines.Length
            || (lines.Length == 1 && lines[0].Quantity < 2))
            throw new ArgumentException("请添加不同的本店商品。单品整箱须包含至少 2 件。");

        await using var connection = await OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        if (id is not null && !await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM dbo.ShopBundle WHERE Id=@id FOR UPDATE)", new { id }, tx, cancellationToken: ct)))
            return null;
        var priceTiers = bundle.PriceTiers ?? (id.HasValue ? (await connection.QueryAsync<ShopBundlePriceTier>(new CommandDefinition("""
            SELECT MinimumQuantity,UnitPrice FROM dbo.ShopBundlePriceTier WHERE BundleId=@id ORDER BY MinimumQuantity
            """, new { id }, tx, cancellationToken: ct))).ToArray() : []);
        if (priceTiers.Length > 20 || priceTiers.Any(tier => tier is null))
            throw new ArgumentException("套餐最多可设置 20 档有效阶梯价。");
        priceTiers = priceTiers.OrderBy(tier => tier.MinimumQuantity).ToArray();
        var previousQuantity = 1;
        var previousPrice = bundle.TotalPrice;
        foreach (var tier in priceTiers)
        {
            if (tier.MinimumQuantity <= previousQuantity || tier.MinimumQuantity > 999 || tier.UnitPrice < 0
                || tier.UnitPrice >= previousPrice || decimal.Round(tier.UnitPrice, 4) != tier.UnitPrice)
                throw new ArgumentException("阶梯购买数量须递增，单份阶梯价须递减且最多保留 4 位小数。");
            previousQuantity = tier.MinimumQuantity;
            previousPrice = tier.UnitPrice;
        }
        // Product deletion locks the same row before checking bundle references.
        var products = (await connection.QueryAsync<BundleProduct>(new CommandDefinition("""
            SELECT Id::int Id,Name FROM dbo.Product WHERE Id=ANY(@ProductIds) AND NOT Deleted ORDER BY Id FOR UPDATE
            """, new { ProductIds = lines.Select(line => (long)line.ProductId).ToArray() }, tx, cancellationToken: ct)))
            .ToDictionary(product => product.Id, product => product.Name);
        if (products.Count != lines.Length)
            throw new ArgumentException("有套餐商品已删除或不属于本店，请重新选择。");
        if (await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.UniquePhysicalGood WHERE ProductId=ANY(@ids))
                OR EXISTS(SELECT 1 FROM dbo.LocalProductTerms WHERE ProductId=ANY(@ids))
            """, new { ids = products.Keys.Select(id => (long)id).ToArray() }, tx, cancellationToken: ct)))
            throw new ArgumentException("有履约专项要求的商品不能作为普通套餐组件。");

        var sql = id is null
            ? "INSERT INTO dbo.ShopBundle(Name,TotalPrice) VALUES(@Name,@TotalPrice) RETURNING Id"
            : "UPDATE dbo.ShopBundle SET Name=@Name,TotalPrice=@TotalPrice WHERE Id=@Id RETURNING Id";
        var savedId = await connection.ExecuteScalarAsync<long?>(new CommandDefinition(sql,
            new { Id = id, Name = name, bundle.TotalPrice }, tx, cancellationToken: ct));
        if (savedId is null) return null;

        await connection.ExecuteAsync(new CommandDefinition("""
            DELETE FROM dbo.ShopBundleLine WHERE BundleId=@Id;
            INSERT INTO dbo.ShopBundleLine(BundleId,ProductId,Quantity)
            SELECT @Id,ProductId,Quantity FROM unnest(@ProductIds,@Quantities) AS lines(ProductId,Quantity);
            DELETE FROM dbo.ShopBundlePriceTier WHERE BundleId=@Id;
            INSERT INTO dbo.ShopBundlePriceTier(BundleId,MinimumQuantity,UnitPrice)
            SELECT @Id,q,p FROM unnest(@Minimums,@Prices) AS tier(q,p);
            """, new
        {
            Id = savedId.Value,
            ProductIds = lines.Select(line => (long)line.ProductId).ToArray(),
            Quantities = lines.Select(line => line.Quantity).ToArray(),
            Minimums = priceTiers.Select(tier => tier.MinimumQuantity).ToArray(),
            Prices = priceTiers.Select(tier => tier.UnitPrice).ToArray()
        }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return new(savedId.Value, name, bundle.TotalPrice,
            lines.Select(line => line with { ProductName = products[line.ProductId] }).ToArray()) { PriceTiers = priceTiers };
    }

    public async Task<bool> DeleteBundleAsync(long id, CancellationToken ct)
    {
        await using var connection = await OpenConnectionAsync(ct);
        return await connection.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.ShopBundle WHERE Id=@Id",
            new { Id = id }, cancellationToken: ct)) > 0;
    }
}

public static class ShopBundleEndpoints
{
    public static void MapShopBundles(this WebApplication app)
        => app.MapOwnedCatalogGroup("/api/bundles").MapBundleOperations(context => context.RequestServices.GetRequiredService<ShopCatalogRepository>());

    public static void MapBundleOperations(this RouteGroupBuilder routes, Func<HttpContext, ShopCatalogRepository> repository)
    {
        routes.AddEndpointFilter(async (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(invocation); }
            catch (ArgumentException ex) { return Results.Problem(ex.Message, statusCode: 400); }
        });
        routes.MapGet("", async (HttpContext context, CancellationToken ct) =>
            Results.Ok(await repository(context).GetBundlesAsync(ct)));
        routes.MapPost("", async (ShopBundle bundle, HttpContext context, CancellationToken ct) =>
            Results.Ok(await repository(context).SaveBundleAsync(null, bundle, ct)));
        routes.MapPut("/{id:long}", async (long id, ShopBundle bundle, HttpContext context, CancellationToken ct) =>
            await repository(context).SaveBundleAsync(id, bundle, ct) is { } saved ? Results.Ok(saved) : Results.NotFound());
        routes.MapDelete("/{id:long}", async (long id, HttpContext context, CancellationToken ct) =>
            await repository(context).DeleteBundleAsync(id, ct) ? Results.NoContent() : Results.NotFound());
    }
}
