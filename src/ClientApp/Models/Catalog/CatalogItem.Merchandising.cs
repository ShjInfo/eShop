using System.Globalization;
using System.Text.Json.Serialization;

namespace eShop.ClientApp.Models.Catalog;

public partial class CatalogItem
{
    private bool _hasBundleOffer;
    private decimal? _averageRating;
    private TrialPurchaseMode _trialMode;
    private bool _hasPurchaseLottery;
    private eShop.StoreCommerce.StoreBundleOption _bundle;

    public eShop.StoreCommerce.StoreBundleOption Bundle
    {
        get => _bundle;
        set
        {
            if (!SetProperty(ref _bundle, value)) return;
            OnPropertyChanged(nameof(HasBundleOffer));
            OnPropertyChanged(nameof(BenefitTags));
        }
    }

    public TrialPurchaseMode TrialMode
    {
        get => _trialMode;
        set { if (SetProperty(ref _trialMode, value)) OnPropertyChanged(nameof(BenefitTags)); }
    }

    public bool HasPurchaseLottery
    {
        get => _hasPurchaseLottery;
        set { if (SetProperty(ref _hasPurchaseLottery, value)) OnPropertyChanged(nameof(BenefitTags)); }
    }

    // Explicit bundle availability; variant combinations are not product bundles.
    public bool HasBundleOffer
    {
        get => _hasBundleOffer || Bundle is not null;
        set { if (SetProperty(ref _hasBundleOffer, value)) OnPropertyChanged(nameof(BenefitTags)); }
    }

    // Product review average on a five-point scale. Null means no rating data.
    public decimal? AverageRating
    {
        get => _averageRating;
        set { if (SetProperty(ref _averageRating, value)) RefreshRating(); }
    }

    [JsonIgnore] public bool CanUseCoupons => Variants?.AllowsCoupons == true;
    [JsonIgnore] public IReadOnlyList<CatalogBenefitTag> BenefitTags => DisplayState.Badges
        .Select(tag => new CatalogBenefitTag(tag.Label, tag.Description)).ToArray();
    [JsonIgnore] public int RatingStars => DisplayState.RatingStars;
    [JsonIgnore] public string LitRatingStars => new('★', RatingStars);
    [JsonIgnore] public string UnlitRatingStars => new('★', 5 - RatingStars);
    [JsonIgnore] public string RatingDescription => DisplayState.RatingDescription;
    private void RefreshRating()
    {
        OnPropertyChanged(nameof(RatingStars));
        OnPropertyChanged(nameof(LitRatingStars));
        OnPropertyChanged(nameof(UnlitRatingStars));
        OnPropertyChanged(nameof(RatingDescription));
    }
}

public sealed record CatalogBenefitTag(string Label, string Description);
public enum TrialPurchaseMode { None, TryBeforeBuying, PayWhenSatisfied }
