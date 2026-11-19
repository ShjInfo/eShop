using System.Text.Json.Serialization;
using eShop.ProductDisplay;

namespace eShop.ClientApp.Models.Catalog;

public partial class CatalogItem
{
    [JsonIgnore] public DateOnly? PreviewDay { get; set; }
    internal ProductDisplayInput DisplayInput => new(Price,
        Variants?.Offer is { } offer ? new(offer.IsPercentage, offer.Discount, offer.StartsAt, offer.EndsAt) : null,
        Variants?.QuantityPrices?.Select(tier => new DisplayTier(tier.MinimumQuantity, tier.UnitPrice)).ToArray(),
        HasPriceOptions, CanUseCoupons, HasBundleOffer, TrialMode.ToString(), HasPurchaseLottery, AverageRating,
        Variants?.AllowsRatings != false);
    private ProductDisplayState DisplayState => ProductDisplayPresenter.Present(DisplayInput, _promotionAt);
}
