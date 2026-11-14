using System.Security.Cryptography;
using System.Text.Json;
using eShop.Shop.API;
using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    private static string SelectionKey(Guid[] ids) => ids.Length == 0 ? ""
        : Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(ids)));

    private static StoreCartLine PriceProduct(CartProduct row, int purchaseQuantity, DateTimeOffset now, bool inventoryEnabled)
    {
        var ids = JsonSerializer.Deserialize<Guid[]>(row.AttributeIdsJson) ?? [];
        var line = new StoreCartLine(row.ProductId, row.ProductKey, row.Name, row.UnitPrice, row.Quantity,
            inventoryEnabled && !row.TrackInventory ? int.MaxValue : row.AvailableStock,
            row.Published, row.Deleted, row.KeyMatches)
        {
            TrackInventory = row.TrackInventory,
            AllowsCoupons = row.AllowsCoupons,
            AttributeValueIds = ids
        };
        var configuration = row.VariantJson is null ? null : JsonSerializer.Deserialize<ShopVariantConfiguration>(row.VariantJson);
        var options = (configuration?.Values ?? []).ToDictionary(option => option.Id);
        var attributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selected = new List<StoreSelectedAttribute>(ids.Length);
        var adjustment = 0m;
        foreach (var id in ids)
        {
            if (!options.TryGetValue(id, out var option) || !attributes.Add(option.Attribute))
                return line with { PricingProblem = "所选商品属性已变更，请移除此项后重新选择。" };
            selected.Add(new(id, option.Attribute, option.Kind == 2 ? (option.Value == "true" ? "是" : "否") : option.Value));
            adjustment += option.PriceAdjustment;
        }
        var missing = options.Values.FirstOrDefault(option => option.Required && !attributes.Contains(option.Attribute));
        if (missing is not null)
            return line with { Attributes = selected.ToArray(), PricingProblem = $"请选择必填属性「{missing.Attribute}」。" };
        var tier = (configuration?.QuantityPrices ?? []).Where(tier => tier.MinimumQuantity <= purchaseQuantity)
            .MaxBy(tier => tier.MinimumQuantity);
        var combination = (configuration?.Combinations ?? []).FirstOrDefault(combination =>
            combination.ValueIds.Length == ids.Length
            && combination.ValueIds.Order().SequenceEqual(ids));
        var price = (tier?.UnitPrice ?? row.UnitPrice) + adjustment + (combination?.PriceAdjustment ?? 0);
        if (price is < 0 or > 99999999999999.9999m)
            return line with { Attributes = selected.ToArray(), PricingProblem = "所选属性的售价无效，请重新选择。" };
        if (configuration?.Offer is { } offer && now >= offer.StartsAt && now < offer.EndsAt)
            price = offer.IsPercentage
                ? decimal.Round(price * (1 - offer.Discount / 100), 4, MidpointRounding.AwayFromZero)
                : Math.Max(0, price - offer.Discount);
        return line with { UnitPrice = price, Attributes = selected.ToArray() };
    }
}
