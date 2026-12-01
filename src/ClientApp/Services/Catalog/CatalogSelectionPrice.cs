using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Services.Catalog;

public sealed record CatalogSelectionQuote(decimal BasePrice, decimal? Price, string Problem);

public static class CatalogSelectionPrice
{
    public static CatalogSelectionQuote Quote(decimal basePrice, ShopVariantConfiguration configuration,
        Guid[] selectedIds, DateTimeOffset now)
    {
        var values = (configuration?.Values ?? []).ToDictionary(value => value.Id);
        var attributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var price = basePrice;
        try
        {
            foreach (var id in selectedIds)
            {
                if (!values.TryGetValue(id, out var value) || !attributes.Add(value.Attribute))
                    return new(basePrice, null, "所选规格无效，请重新选择。");
                price += value.PriceAdjustment;
            }
            var missing = values.Values.FirstOrDefault(value => value.Required && !attributes.Contains(value.Attribute));
            if (missing is not null) return new(basePrice, null, $"请选择{missing.Attribute}。");
            var ids = selectedIds.Order().ToArray();
            var combination = configuration?.Combinations?.FirstOrDefault(row => row.ValueIds.Order().SequenceEqual(ids));
            price += combination?.PriceAdjustment ?? 0;
            if (price is < 0 or > 99999999999999.9999m) return new(basePrice, null, "所选规格价格无效。");
            var beforeOffer = price;
            if (configuration?.Offer is { } offer && now >= offer.StartsAt && now < offer.EndsAt)
                price = offer.IsPercentage
                    ? decimal.Round(price * (1 - offer.Discount / 100), 4, MidpointRounding.AwayFromZero)
                    : Math.Max(0, price - offer.Discount);
            return new(beforeOffer, price, "");
        }
        catch (OverflowException) { return new(basePrice, null, "所选规格价格无效。"); }
    }
}
