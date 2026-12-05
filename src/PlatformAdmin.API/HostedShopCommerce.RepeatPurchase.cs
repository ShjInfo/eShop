using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record RepeatPurchaseScope(int ShopId, string ShopName, int[] Products, ShopBusinessStatus Business, bool Pickup, bool LocalProductsEnabled = false);
internal sealed record RepeatMergeLine(long Id, int ProductId, Guid ProductKey, string Name, decimal UnitPrice,
    int Quantity, string? AttributesJson, string? LocalTermsJson, long? PhysicalGoodVersionId);

public sealed partial class HostedShopCommerce
{
    internal async Task<RepeatPurchasePreview> RepeatPurchaseAsync(string subject, Guid person, Guid orderId,
        RepeatPurchaseScope scope, string? confirmation, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        try
        {
            if (confirmation is not null)
                ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));

            var order = await ReadOrderAsync(db, tx, subject, orderId, ct)
                ?? throw new ShopRegistrationException("订单不存在或不属于当前账号。", 404);
            var sourceId = await db.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
                SELECT o.Id FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
                WHERE r.Subject=@subject AND r.RequestId=@orderId AND o.GlobalPersonId=@person
                    AND o.OrderStatus=6 AND o.PaidOnUtc IS NOT NULL AND o.ConfirmedPaidAmount>o.RefundedAmount
                FOR SHARE OF o
                """, new { subject, person, orderId }, tx, cancellationToken: ct));

            if (sourceId is null || !RepeatPurchaseEndpoints.IsSupportedOrder(order))
                throw new ShopRegistrationException("此订单不在试点清单选购范围，请按商品或服务的正常入口办理。", 404);

            var history = (await db.QueryAsync<RepeatMergeLine>(new CommandDefinition("""
                SELECT Id,COALESCE(ProductId,0)::int AS ProductId,ProductKey,ProductName AS Name,UnitPrice,
                    Quantity::int AS Quantity,AttributeSnapshotJson AS AttributesJson,LocalTermsJson::text AS LocalTermsJson,
                    PhysicalGoodVersionId
                FROM dbo.ShopOrderItem WHERE ShopOrderId=@sourceId ORDER BY Id
                """, new { sourceId }, tx, cancellationToken: ct))).ToArray();
            if (!history.Any(line => scope.Products.Contains(line.ProductId)))
                throw new ShopRegistrationException("此订单不包含试点商品。", 404);

            var revision = await LockCartAsync(db, tx, subject, ct);
            var existing = await ReadAsync(db, tx, subject, revision, ct);
            var entries = history.Select(line => new RepeatEntry(line)).ToArray();
            var products = await db.QueryAsync<RepeatProduct>(new CommandDefinition("""
                SELECT p.Id::int AS Id,p.ProductKey,p.Published,p.Deleted,
                    EXISTS(SELECT 1 FROM dbo.UniquePhysicalGood u WHERE u.ProductId=p.Id) AS UniqueGood,
                    t.Category,t.AvailableDate
                FROM dbo.Product p LEFT JOIN dbo.LocalProductTerms t ON t.ProductId=p.Id
                WHERE p.Id=ANY(@ids) ORDER BY p.Id FOR SHARE OF p
                """, new { ids = history.Where(line => line.ProductId > 0).Select(line => (long)line.ProductId).Distinct().ToArray() },
                tx, cancellationToken: ct));
            var byId = products.ToDictionary(product => product.Id);
            await db.QueryAsync<long>(new CommandDefinition("""
                SELECT b.ProductId FROM dbo.InventoryBalance b
                WHERE b.ProductId=ANY(@products) AND b.WarehouseId=(SELECT Id FROM dbo.Warehouse WHERE IsDefault AND IsActive)
                ORDER BY b.ProductId FOR SHARE
                """, new { products = byId.Keys.Select(id => (long)id).ToArray() }, tx, cancellationToken: ct));
            var currentGoods = existing.Items.Where(line => line.BundleId is null)
                .ToDictionary(line => (line.ProductId, SelectionKey(line.AttributeValueIds)));

            foreach (var entry in entries)
            {
                var line = entry.Source;
                byId.TryGetValue(line.ProductId, out var product);
                entry.DeliveryDate = product?.AvailableDate;
                currentGoods.TryGetValue((line.ProductId, entry.Selection), out var current);
                entry.Quantity = line.Quantity + (current?.Quantity ?? 0);
                entry.Problem = !scope.Products.Contains(line.ProductId)
                    ? "此商品不在本店试点清单内。"
                    : product is null || product.Deleted || !product.Published ? "商品已下架或删除。"
                    : product.ProductKey != line.ProductKey || current is { KeyMatches: false } ? "原商品已失效，请从商品页重选。"
                    : line.PhysicalGoodVersionId.HasValue || product.UniqueGood ? "单件编号商品须重新核对选购。"
                    : product.Category is "G06Install" || entry.PreviousTerms?.Category == "G06Install"
                        ? "安装服务请从现有办理入口重新选择。"
                    : product.Category != entry.PreviousTerms?.Category ? "商品交付方式已变更，请从商品页重选。"
                    : product.Category is not null && !scope.LocalProductsEnabled ? "该商品的配送或上门购买暂未开放。"
                    : product.AvailableDate < ChinaToday() ? "配送日期已过，请从商品页重新查看。"
                    : entry.Quantity is < 1 or > 999 ? "加购后数量超过单项上限。"
                    : null;
            }

            // Historical orders should have a single line per selection. Do not reinterpret ambiguous snapshots.
            foreach (var group in entries.Where(x => x.Problem is null).GroupBy(x => (x.Source.ProductId, x.Selection)))
                if (group.Count() > 1)
                    foreach (var entry in group) entry.Problem = "原单有重复规格，请从商品页核对。";

            StoreCart? merged = null;
            var candidates = entries.Where(line => line.Problem is null).ToArray();
            if (existing.Items.Count + candidates.Count(line => !currentGoods.ContainsKey((line.Source.ProductId, line.Selection))) > 100)
            {
                foreach (var line in candidates) line.Problem = "本店购物车已达 100 项上限，请先整理购物车。";
                candidates = [];
            }
            if (candidates.Length > 0)
            {
                await tx.SaveAsync("repeat_candidate", ct);
                await StageRepeatAsync(db, tx, subject, candidates, ct);
                var projected = await ReadAsync(db, tx, subject, revision, ct);
                InspectRepeatCandidates(candidates, projected);
                await tx.RollbackAsync("repeat_candidate", ct);

                // Variant quantities and stock are shared by product. Reprice the exact set that will be merged.
                var blockedProducts = candidates.Where(line => line.Problem is not null).Select(line => line.Source.ProductId).ToHashSet();
                foreach (var line in candidates.Where(line => blockedProducts.Contains(line.Source.ProductId)))
                    line.Problem ??= "同一商品另有不可恢复的规格，请在商品页核对。";

                candidates = candidates.Where(line => line.Problem is null).ToArray();
                if (candidates.Length > 0)
                {
                    await StageRepeatAsync(db, tx, subject, candidates, ct);
                    merged = await ReadAsync(db, tx, subject, revision, ct);
                    InspectRepeatCandidates(candidates, merged);
                    if (candidates.Any(line => line.Problem is not null))
                        throw new ShopRegistrationException("商品当前报价无法确认，请刷新清单后重试。", 409);
                }
            }

            var rows = entries.Select(line => line.View()).ToArray();
            var hours = DescribeRepeatHours(scope.Business);
            var pickup = scope.Pickup && scope.Business.IsOpen && candidates.All(line => line.Current?.LocalTerms is null);
            var delivery = pickup ? "配送，或到本店验码自提" : "配送，地址及可售交付日以结算核对为准";
            var token = candidates.Length > 0
                ? Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    subject, person, orderId, scope.ShopId, cartRevision = revision, hoursRevision = scope.Business.Hours.Revision,
                    scope.Business.IsOpen, scope.Business.AcceptingOrders, hours, delivery, pickup, existing.CurrencyCode, rows, cartQuote = merged?.Quote
                })))
                : null;

            if (confirmation is not null)
            {
                if (!scope.Business.AcceptingOrders || token is null || !string.Equals(token, confirmation, StringComparison.Ordinal))
                    throw new ShopRegistrationException("商品、营业时段或购物车已变化，请重新核对清单。", 409);
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.HostedCart SET Revision=Revision+1 WHERE Subject=@subject
                    """, new { subject }, tx, cancellationToken: ct));
                await tx.CommitAsync(ct);
            }

            return new(orderId, order.OrderNumber, scope.ShopId, scope.ShopName, order.CurrencyCode, existing.CurrencyCode,
                scope.Business.Message, hours, delivery, token, rows) { CartSubtotalAfter = merged?.Subtotal };
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected)
        {
            throw new ShopRegistrationException("购物车或商品已变化，请重新核对清单。", 409);
        }
    }

    private static Task StageRepeatAsync(NpgsqlConnection db, NpgsqlTransaction tx, string subject, RepeatEntry[] candidates, CancellationToken ct) =>
        db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.HostedCartItem(Subject,ProductId,ProductKey,Quantity,SelectionKey,AttributeValueIds)
            VALUES(@subject,@ProductId,@ProductKey,@Quantity,@Selection,@Ids)
            ON CONFLICT(Subject,ProductId,SelectionKey) DO UPDATE SET Quantity=EXCLUDED.Quantity
            """, candidates.Select(line => new { subject, line.Source.ProductId, line.Source.ProductKey, line.Quantity, line.Selection, line.Ids }),
            tx, cancellationToken: ct));

    private static void InspectRepeatCandidates(RepeatEntry[] candidates, StoreCart cart)
    {
        var staged = cart.Items.Where(item => item.BundleId is null)
            .ToDictionary(item => (item.ProductId, SelectionKey(item.AttributeValueIds)));
        foreach (var line in candidates)
        {
            var item = staged[(line.Source.ProductId, line.Selection)];
            line.Current = item;
            line.Problem = item.Problem ?? (item.UnitPrice <= 0 ? "商品当前售价不可用，请联系店铺。" : null);
            if (line.Problem is null &&
                (!line.PreviousAttributes.OrderBy(attribute => attribute.Id).SequenceEqual(item.Attributes.OrderBy(attribute => attribute.Id))
                || line.PreviousTerms?.Specification != item.LocalTerms?.Specification
                || line.PreviousTerms?.WeightGrams != item.LocalTerms?.WeightGrams
                || line.PreviousTerms?.PartProductId != item.LocalTerms?.PartProductId || line.Source.Name != item.Name))
                line.Problem = "现有规格与原单不同或商品名称已更新，请从商品页重新选择。";
            if (line.Problem is null && line.PreviousTerms?.ShippingPrefix != item.LocalTerms?.ShippingPrefix)
                line.Problem = "配送范围已变更，请从商品页核对。";
        }
    }

    private static string DescribeRepeatHours(ShopBusinessStatus status)
    {
        if (!status.Hours.Enabled) return "店铺未公布固定营业表，以当前营业状态为准。";
        var local = TimeZoneInfo.ConvertTime(status.EvaluatedAtUtc, TimeZoneInfo.FindSystemTimeZoneById(status.Hours.TimeZoneId));
        var date = DateOnly.FromDateTime(local.DateTime);
        var periods = status.Hours.Exceptions.FirstOrDefault(day => day.Date == date)?.Periods
            ?? status.Hours.Weekly.FirstOrDefault(day => day.DayOfWeek == (int)local.DayOfWeek)?.Periods ?? [];
        return periods.Length == 0
            ? $"{date:MM-dd} 店铺未安排当日营业时段（{status.Hours.TimeZoneId}）。"
            : $"{date:MM-dd} 营业时段 {string.Join("、", periods.Select(period => $"{period.Start}–{period.End}"))}（{status.Hours.TimeZoneId}）";
    }

    private sealed record RepeatProduct(int Id, Guid ProductKey, bool Published, bool Deleted,
        bool UniqueGood, string? Category, DateOnly? AvailableDate);

    private sealed class RepeatEntry
    {
        internal RepeatEntry(RepeatMergeLine source)
        {
            Source = source;
            PreviousAttributes = source.AttributesJson is null ? [] : JsonSerializer.Deserialize<StoreSelectedAttribute[]>(source.AttributesJson) ?? [];
            PreviousTerms = source.LocalTermsJson is null ? null : JsonSerializer.Deserialize<StoreLocalProductTerms>(source.LocalTermsJson);
            Ids = PreviousAttributes.Select(attribute => attribute.Id).Order().ToArray();
            Selection = SelectionKey(Ids);
        }

        internal RepeatMergeLine Source { get; }
        internal StoreSelectedAttribute[] PreviousAttributes { get; }
        internal StoreLocalProductTerms? PreviousTerms { get; }
        internal Guid[] Ids { get; }
        internal string Selection { get; }
        internal int Quantity { get; set; }
        internal DateOnly? DeliveryDate { get; set; }
        internal string? Problem { get; set; }
        internal StoreCartLine? Current { get; set; }

        internal RepeatPurchaseLine View() => new(Source.Id, Source.Name, Source.Quantity, Source.UnitPrice,
            Current is { PricingProblem: null } ? Current.UnitPrice : null, Current is { AvailableStock: < int.MaxValue } line ? line.AvailableStock : null,
            Specification(PreviousTerms, PreviousAttributes), Current is null ? "" :
                Current.PricingProblem is not null && Current.Attributes.Length != PreviousAttributes.Length
                    ? "原选规格已失效" : Specification(Current.LocalTerms, Current.Attributes),
            PreviousTerms?.AvailableDate, DeliveryDate, Problem)
        {
            CurrentName = Current?.Name == Source.Name ? null : Current?.Name,
            CartQuantityAfter = Problem is null ? Quantity : null
        };

        private static string Specification(StoreLocalProductTerms? terms, StoreSelectedAttribute[] attributes) =>
            terms is not null
                ? $"{terms.Specification}{(terms.WeightGrams is { } weight ? $" · {weight} 克" : "")}"
                : attributes.Length == 0 ? "常规规格" : string.Join("、", attributes.Select(item => $"{item.Attribute}：{item.Value}"));
    }
}