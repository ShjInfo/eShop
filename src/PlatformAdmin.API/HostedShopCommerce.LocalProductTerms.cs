using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record LocalProductInput(string Category, string Specification, int? WeightGrams, string? ShippingPrefix,
    DateOnly? AvailableDate, int? PartProductId);
internal sealed record LocalInstallationDraft(Guid ProductKey, string Name, decimal Price, int PartProductId);
internal sealed record LocalConsentInput(string Specification, string Reason);
internal sealed record LocalConsentResponse(bool Accepted);
internal sealed record LocalConsent(Guid Id, string Specification, string Reason, bool? Accepted);

public sealed partial class HostedShopCommerce
{
    internal async Task<int> CreateInstallationDraftAsync(LocalInstallationDraft input, Guid actor, CancellationToken ct)
    {
        var name = input.Name?.Trim();
        if (input.ProductKey == Guid.Empty || name is not { Length: > 0 and <= 150 } || name.Any(char.IsControl)
            || input.Price is <= 0 or > 99999999999999m || decimal.Round(input.Price, 2) != input.Price || input.PartProductId <= 0)
            throw new ShopRegistrationException("请填写安装项目名称、适配滤网及保留至分的价格。", 400);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        var specification = await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT t.Specification FROM dbo.LocalProductTerms t JOIN dbo.Product p ON p.Id=t.ProductId
            WHERE t.ProductId=@PartProductId AND t.Category='G06Part' AND p.TrackInventory AND NOT p.Deleted
            FOR SHARE OF p
            """, input, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("请选择本店已登记的适配滤网。", 409);
        var id = await db.ExecuteScalarAsync<int?>(new CommandDefinition("""
            INSERT INTO dbo.Product(ProductKey,Name,Price,TrackInventory,Published)
            VALUES(@ProductKey,@name,@Price,false,false)
            ON CONFLICT(ProductKey) DO NOTHING RETURNING Id::int
            """, new { input.ProductKey, name, input.Price }, tx, cancellationToken: ct));
        if (id is null)
        {
            var prior = await db.ExecuteScalarAsync<int?>(new CommandDefinition("""
                SELECT p.Id::int FROM dbo.Product p JOIN dbo.LocalProductTerms t ON t.ProductId=p.Id
                WHERE p.ProductKey=@ProductKey AND p.Name=@name AND p.Price=@Price AND NOT p.Deleted
                    AND t.Category='G06Install' AND t.PartProductId=@PartProductId AND t.Specification=@specification
                """, new { input.ProductKey, name, input.Price, input.PartProductId, specification }, tx, cancellationToken: ct))
                ?? throw new ShopRegistrationException("商品编号已使用或安装草稿已变化。", 409);
            await tx.CommitAsync(ct);
            return prior;
        }
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.LocalProductTerms(ProductId,Category,Specification,PartProductId,Revision)
            VALUES(@id,'G06Install',@specification,@PartProductId,gen_random_uuid())
            """, new { id, specification, input.PartProductId }, tx, cancellationToken: ct));
        await ShopAuditWriter.WriteAsync(db, tx, "Product", input.ProductKey, "Create", actor, null,
            new { id, name, input.Price, input.PartProductId, Category = "G06Install" }, ct);
        await tx.CommitAsync(ct);
        return id.Value;
    }

    internal async Task<StoreLocalProductTerms> SaveLocalProductAsync(int productId, LocalProductInput input, CancellationToken ct)
    {
        var specification = input.Specification?.Trim();
        var prefix = input.ShippingPrefix?.Trim();
        var install = input.Category == "G06Install";
        var flower = input.Category == "G05";
        var today = ChinaToday();
        if (specification is not { Length: > 0 and <= 150 } || specification.Any(char.IsControl)
            || input.Category is not ("G05" or "G06Part" or "G06Install" or "G07")
            || (input.Category == "G07" ? input.WeightGrams is not (>= 1 and <= 50000)
                || specification is not ("豆腐猫砂" or "膨润土猫砂" or "混合猫砂" or "木屑猫砂")
                : input.WeightGrams.HasValue)
            || (flower ? prefix is not { Length: >= 3 and <= 120 } || input.AvailableDate is null
                    || input.AvailableDate < today || input.AvailableDate > today.AddDays(90)
                : prefix is not null || input.AvailableDate.HasValue)
            || (install ? input.PartProductId is not > 0 || input.PartProductId == productId : input.PartProductId.HasValue))
            throw new ShopRegistrationException("请选择受支持的商品类型，并填写适用的规格、重量、配送范围或安装配件。", 400);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        var tracked = await db.ExecuteScalarAsync<bool?>(new CommandDefinition("""
            SELECT TrackInventory FROM dbo.Product WHERE Id=@productId AND NOT Deleted FOR UPDATE
            """, new { productId }, tx, cancellationToken: ct));
        if (tracked is null || tracked == install || await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.UniquePhysicalGood WHERE ProductId=@productId)
                OR EXISTS(SELECT 1 FROM dbo.ShopBundleLine WHERE ProductId=@productId)
                OR EXISTS(SELECT 1 FROM dbo.LocalProductTerms WHERE ProductId=@productId AND Category<>@Category)
                OR EXISTS(SELECT 1 FROM dbo.PosPaymentAttempt a WHERE a.State IN ('Pending','Confirmed')
                    AND jsonb_exists(a.Checkout->'Prices',CAST(@productId AS text)))
                OR (@install AND NOT EXISTS(SELECT 1 FROM dbo.LocalProductTerms WHERE ProductId=@PartProductId AND Category='G06Part'))
            """, new { productId, input.Category, install, input.PartProductId }, tx, cancellationToken: ct)))
            throw new ShopRegistrationException("商品库存方式、既有交易或安装配件与本类目要求不符。", 409);
        var revision = Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.LocalProductTerms(ProductId,Category,Specification,WeightGrams,ShippingPrefix,AvailableDate,PartProductId,Revision)
            VALUES(@productId,@Category,@specification,@WeightGrams,@prefix,@AvailableDate,@PartProductId,@revision)
            ON CONFLICT(ProductId) DO UPDATE SET Specification=EXCLUDED.Specification,WeightGrams=EXCLUDED.WeightGrams,
                ShippingPrefix=EXCLUDED.ShippingPrefix,AvailableDate=EXCLUDED.AvailableDate,
                PartProductId=EXCLUDED.PartProductId,Revision=EXCLUDED.Revision
            """, new { productId, input.Category, specification, input.WeightGrams, prefix, input.AvailableDate, input.PartProductId, revision },
            tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return new(input.Category, specification, input.WeightGrams, prefix, input.AvailableDate, input.PartProductId, revision);
    }

    private static async Task ApplyLocalProductTermsAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        List<StoreCartLine> items, CancellationToken ct)
    {
        if (items.Count == 0) return;
        var terms = (await db.QueryAsync<LocalTermRow>(new CommandDefinition("""
            SELECT ProductId::int ProductId,Category,Specification,WeightGrams,ShippingPrefix,AvailableDate,PartProductId::int PartProductId,Revision
            FROM dbo.LocalProductTerms WHERE ProductId=ANY(@ids)
            """, new { ids = items.Select(line => (long)line.ProductId).ToArray() }, tx, cancellationToken: ct))).ToDictionary(row => row.ProductId);
        for (var i = 0; i < items.Count; i++)
        {
            var line = items[i];
            if (terms.TryGetValue(line.ProductId, out var row))
                items[i] = line with
                {
                    LocalTerms = new(row.Category, row.Specification, row.WeightGrams, row.ShippingPrefix,
                        row.AvailableDate, row.PartProductId, row.Revision),
                    PricingProblem = line.TrackInventory == (row.Category == "G06Install") || line.AttributeValueIds.Length > 0
                        ? "商品库存方式或规格已变化，请联系商家。" : line.PricingProblem
                };
        }
    }

    private static void RequireLocalProductTerms(StoreCart cart, StoreCheckoutRequest request, bool enabled)
    {
        var specialized = cart.Items.Where(line => line.LocalTerms is not null).ToArray();
        if (specialized.Length == 0) return;
        if (!enabled || request.Pickup)
            throw new ShopRegistrationException("此类商品须通过已启用的配送或上门订单购买。", 409);
        foreach (var line in specialized)
        {
            var terms = line.LocalTerms!;
            if (terms.Category == "G05" && (request.DeliveryDate != terms.AvailableDate || request.DeliveryDate < ChinaToday()
                || !request.Shipping.Address.Trim().StartsWith(terms.ShippingPrefix!, StringComparison.Ordinal)))
                throw new ShopRegistrationException("请选择可售交付日及配送范围内的完整地址。", 409);
            if (terms.Category == "G06Install" && cart.Items.Where(part => part.ProductId == terms.PartProductId
                    && part.LocalTerms?.Category == "G06Part" && part.LocalTerms.Specification == terms.Specification)
                    .Sum(part => part.Quantity) < specialized.Where(other => other.LocalTerms?.PartProductId == terms.PartProductId)
                    .Sum(other => other.Quantity))
                throw new ShopRegistrationException("安装数量须与本单适配滤网数量相符。", 409);
        }
    }

    internal async Task<LocalConsent> ProposeLocalConsentAsync(Guid orderKey, long itemId, Guid actor, LocalConsentInput input, CancellationToken ct)
    {
        var specification = input.Specification?.Trim();
        if (specification is not { Length: > 0 and <= 150 } || specification.Any(char.IsControl))
            throw new ShopRegistrationException("请填写准确规格或完工凭据编号。", 400);
        var reason = DisputeText(input.Reason);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var order = await DisputeOrderAsync(db, tx, orderKey, null, ct);
        var category = await RequireLocalConsentItemAsync(db, tx, order.Id, itemId, ct);
        if (category == "G06Install" && !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.ShopOrderItem service JOIN dbo.ShopOrderItem part ON part.ShopOrderId=service.ShopOrderId
                WHERE service.Id=@itemId AND part.ProductId=(service.LocalTermsJson->>'PartProductId')::bigint
                    AND coalesce((SELECT sum(di.Quantity) FROM dbo.SalesDeliveryItem di JOIN dbo.SalesDelivery d ON d.Id=di.SalesDeliveryId
                        WHERE di.ShopOrderItemId=part.Id AND d.Status=1),0)-part.ReturnedQuantity>=service.Quantity)
            """, new { itemId }, tx, cancellationToken: ct)))
            throw new ShopRegistrationException("请先核对并交付本单适配滤网，再登记安装。", 409);
        var id = Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.LocalFulfillmentConsent(Id,OrderItemId,Specification,Reason,ProposedBy)
            VALUES(@id,@itemId,@specification,@reason,@actor)
            """, new { id, itemId, specification, reason, actor }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return new(id, specification, reason, null);
    }

    internal async Task<LocalConsent?> ReadLocalConsentAsync(Guid orderKey,long itemId,Guid buyer,CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<LocalConsent>(new CommandDefinition("""
            SELECT c.Id,c.Specification,c.Reason,c.Accepted FROM dbo.LocalFulfillmentConsent c
            JOIN dbo.ShopOrderItem i ON i.Id=c.OrderItemId JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId
            JOIN dbo.HostedCheckoutRequest h ON h.ShopOrderId=o.Id
            WHERE i.Id=@itemId AND h.RequestId=@orderKey AND o.GlobalPersonId=@buyer
            ORDER BY c.ProposedOnUtc DESC,c.Id DESC LIMIT 1
            """,new{orderKey,itemId,buyer},cancellationToken:ct));
    }

    internal async Task<LocalConsent> RespondLocalConsentAsync(Guid orderKey, long itemId, Guid id, Guid buyer, bool accepted, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var order = await DisputeOrderAsync(db, tx, orderKey, buyer, ct);
        await RequireLocalConsentItemAsync(db, tx, order.Id, itemId, ct);
        var row = await db.QuerySingleOrDefaultAsync<LocalConsent>(new CommandDefinition("""
            UPDATE dbo.LocalFulfillmentConsent SET Accepted=@accepted,RespondedBy=@buyer,RespondedOnUtc=clock_timestamp()
            WHERE Id=@id AND Accepted IS NULL AND Id=(SELECT Id FROM dbo.LocalFulfillmentConsent WHERE OrderItemId=@itemId
                ORDER BY ProposedOnUtc DESC,Id DESC LIMIT 1) RETURNING Id,Specification,Reason,Accepted
            """, new { id, itemId, buyer, accepted }, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("此确认请求已处理或已变更。", 409);
        await tx.CommitAsync(ct);
        return row;
    }

    private static async Task<string> RequireLocalConsentItemAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,long itemId,
        CancellationToken ct) => await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT i.LocalTermsJson->>'Category' FROM dbo.ShopOrderItem i JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId
            WHERE i.Id=@itemId AND o.Id=@orderId AND o.OrderStatus=2 AND o.PaymentStatus=2
                AND i.LocalTermsJson->>'Category' IN ('G05','G06Install')
                AND NOT EXISTS(SELECT 1 FROM dbo.SalesDeliveryItem di JOIN dbo.SalesDelivery d ON d.Id=di.SalesDeliveryId
                    WHERE di.ShopOrderItemId=i.Id AND d.Status=1)
            """,new{orderId,itemId},tx,cancellationToken:ct))
        ?? throw new ShopRegistrationException("该订单明细当前不能办理履约确认。",409);

    private static DateOnly ChinaToday() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
    private sealed record LocalTermRow(int ProductId,string Category,string Specification,int? WeightGrams,string? ShippingPrefix,
        DateOnly? AvailableDate,int? PartProductId,Guid Revision);
}
