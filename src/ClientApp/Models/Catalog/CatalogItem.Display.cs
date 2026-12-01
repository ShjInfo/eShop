using System.Text.Json.Serialization;
using eShop.ProductDisplay;

namespace eShop.ClientApp.Models.Catalog;

public partial class CatalogItem
{
    [JsonIgnore] public DateOnly? PreviewDay { get; set; }
    [JsonIgnore] public ProductDisplayInput PublicDisplay { get; set; }
    [JsonIgnore] public bool IsPublicMallSummary { get; set; }
    internal ProductDisplayInput DisplayInput => PublicDisplay ?? new(Price,
        Variants?.Offer is { } offer ? new(offer.IsPercentage, offer.Discount, offer.StartsAt, offer.EndsAt) : null,
        Variants?.QuantityPrices?.Select(tier => new DisplayTier(tier.MinimumQuantity, tier.UnitPrice)).ToArray(),
        HasPriceOptions, CanUseCoupons, HasBundleOffer, Variants?.TrialMode ?? TrialMode.ToString(),
        Variants?.HasPurchaseLottery ?? HasPurchaseLottery, AverageRating,
        Variants?.AllowsRatings != false, Variants?.TrialTerms, Variants?.LotteryTerms);
    private ProductDisplayState DisplayState => ProductDisplayPresenter.Present(DisplayInput, _promotionAt);
}
