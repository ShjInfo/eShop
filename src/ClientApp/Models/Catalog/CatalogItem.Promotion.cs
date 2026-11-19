using System.Globalization;
using System.Text.Json.Serialization;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Models.Catalog;

public partial class CatalogItem
{
    private ShopVariantConfiguration _variants;
    private DateTimeOffset _promotionAt = DateTimeOffset.UtcNow;

    public ShopVariantConfiguration Variants
    {
        get => _variants;
        set
        {
            if (!SetProperty(ref _variants, value)) return;
            RefreshPromotion(DateTimeOffset.UtcNow);
            OnPropertyChanged(nameof(CanUseCoupons));
            RefreshRating();
        }
    }

    private ShopProductOffer ActiveOffer => Variants?.Offer is { } offer && Price >= 0 &&
        offer.Discount > 0 && (!offer.IsPercentage || offer.Discount <= 100) &&
        offer.StartsAt <= _promotionAt && _promotionAt < offer.EndsAt ? offer : null;

    [JsonIgnore] public bool HasActiveOffer => DisplayState.HasActiveOffer;

    [JsonIgnore]
    public decimal DisplayPrice => DisplayState.Price;

    [JsonIgnore]
    public string PriceCaption => DisplayState.PriceCaption;

    private bool HasPriceOptions => Variants?.Values?.Any(value => value.PriceAdjustment != 0) == true ||
        Variants?.Combinations?.Any(value => value.PriceAdjustment != 0) == true;

    private ShopProductOffer UpcomingOffer => Variants?.Offer is { } offer && offer.Discount > 0 &&
        (!offer.IsPercentage || offer.Discount <= 100) && offer.StartsAt < offer.EndsAt &&
        _promotionAt < offer.StartsAt ? offer : null;

    private ShopQuantityPrice QuantityTier => Variants?.QuantityPrices?
        .Where(value => value.MinimumQuantity >= 2 && value.UnitPrice >= 0 && value.UnitPrice < Price)
        .MinBy(value => value.MinimumQuantity);

    private static string OfferHeadline(ShopProductOffer offer) => offer.IsPercentage
        ? offer.Discount == 100 ? "限时免单" : $"限时{((100 - offer.Discount) / 10).ToString("0.##", CultureInfo.CurrentCulture)}折"
        : "限时直降";

    [JsonIgnore] public bool HasPromotion => HasActiveOffer || UpcomingOffer is not null || QuantityTier is not null;

    [JsonIgnore]
    public IReadOnlyList<string> PromotionTags
    {
        get
        {
            var tags = new List<string>();
            if (HasActiveOffer && ActiveOffer is { } offer) tags.Add(OfferHeadline(offer));
            else if (UpcomingOffer is not null) tags.Add("活动预告");
            if (QuantityTier is { } tier) tags.Add($"满{tier.MinimumQuantity}件优惠");
            return tags;
        }
    }

    [JsonIgnore]
    public string PromotionNote => DisplayState.Note;

    [JsonIgnore]
    public string PromotionText
    {
        get
        {
            var parts = new List<string>();
            if (HasActiveOffer && ActiveOffer is { } offer)
            {
                parts.Add($"{OfferHeadline(offer)} · {offer.EndsAt.ToLocalTime():MM-dd HH:mm}结束");
            }
            else if (UpcomingOffer is { } upcoming)
                parts.Add($"活动预告 · {upcoming.StartsAt.ToLocalTime():MM-dd HH:mm}开始");

            if (QuantityTier is { } tier) parts.Add($"满{tier.MinimumQuantity}件享阶梯价");
            return parts.Count == 0 ? "暂无活动" : string.Join("；", parts);
        }
    }

    [JsonIgnore]
    internal DateTimeOffset? NextPromotionChange => Variants?.Offer is { } offer
        ? offer.StartsAt > _promotionAt ? offer.StartsAt
            : offer.EndsAt > _promotionAt ? offer.EndsAt : null
        : null;

    internal void RefreshPromotion(DateTimeOffset now)
    {
        _promotionAt = now;
        _countdownAt = now;
        OnPropertyChanged(nameof(DisplayPrice));
        OnPropertyChanged(nameof(HasActiveOffer));
        OnPropertyChanged(nameof(PriceCaption));
        OnPropertyChanged(nameof(PromotionText));
        OnPropertyChanged(nameof(PromotionTags));
        OnPropertyChanged(nameof(BenefitTags));
        OnPropertyChanged(nameof(PromotionNote));
        OnPropertyChanged(nameof(HasPromotion));
        OnPropertyChanged(nameof(HasCountdown));
        OnPropertyChanged(nameof(CountdownDescription));
        OnPropertyChanged(nameof(CountdownText));
        OnPropertyChanged(nameof(CountdownDaysText));
        OnPropertyChanged(nameof(CountdownClockText));
    }
}
