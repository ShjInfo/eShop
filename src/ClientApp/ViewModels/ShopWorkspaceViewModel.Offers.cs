using System.Globalization;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class ShopWorkspaceViewModel
{
    public string[] OfferDiscountModes { get; } = ["按百分比减价", "按固定金额减价"];
    [ObservableProperty] private bool _hasOffer;
    [ObservableProperty] private int _offerDiscountMode;
    [ObservableProperty] private string _offerPercentage = "";
    [ObservableProperty] private string _offerAmount = "";
    [ObservableProperty] private DateTime? _offerStartDate;
    [ObservableProperty] private TimeSpan? _offerStartTime;
    [ObservableProperty] private DateTime? _offerEndDate;
    [ObservableProperty] private TimeSpan? _offerEndTime;
    [ObservableProperty] private DateTime? _offerPreviewDate;
    [ObservableProperty] private TimeSpan? _offerPreviewTime;
    [ObservableProperty] private decimal? _previewOfferPrice;

    public bool IsPercentageOffer => OfferDiscountMode == 0;
    public bool IsFixedAmountOffer => OfferDiscountMode == 1;

    partial void OnHasOfferChanged(bool value) => RefreshVariantPrices();
    partial void OnOfferPercentageChanged(string value) => RefreshVariantPrices();
    partial void OnOfferAmountChanged(string value) => RefreshVariantPrices();
    partial void OnOfferStartDateChanged(DateTime? value) => RefreshVariantPrices();
    partial void OnOfferStartTimeChanged(TimeSpan? value) => RefreshVariantPrices();
    partial void OnOfferEndDateChanged(DateTime? value) => RefreshVariantPrices();
    partial void OnOfferEndTimeChanged(TimeSpan? value) => RefreshVariantPrices();
    partial void OnOfferPreviewDateChanged(DateTime? value) => RefreshVariantPrices();
    partial void OnOfferPreviewTimeChanged(TimeSpan? value) => RefreshVariantPrices();

    partial void OnOfferDiscountModeChanged(int value)
    {
        OnPropertyChanged(nameof(IsPercentageOffer));
        OnPropertyChanged(nameof(IsFixedAmountOffer));
        RefreshVariantPrices();
    }

    private void SetOffer(ShopProductOffer offer)
    {
        var localNow = DateTimeOffset.Now;
        var now = localNow.AddTicks(-(localNow.Ticks % TimeSpan.TicksPerMinute));
        var start = offer?.StartsAt.ToLocalTime() ?? now;
        var end = offer?.EndsAt.ToLocalTime() ?? now.AddDays(1);
        OfferStartDate = start.Date;
        OfferStartTime = start.TimeOfDay;
        OfferEndDate = end.Date;
        OfferEndTime = end.TimeOfDay;
        OfferPreviewDate = now.Date;
        OfferPreviewTime = now.TimeOfDay;
        OfferDiscountMode = offer?.IsPercentage == false ? 1 : 0;
        var discount = offer?.Discount.ToString(CultureInfo.CurrentCulture) ?? "";
        OfferPercentage = IsPercentageOffer ? discount : "";
        OfferAmount = IsFixedAmountOffer ? discount : "";
        HasOffer = offer is not null;
    }

    private ShopProductOffer ReadOffer(out string error)
    {
        error = null;
        if (!HasOffer) return null;

        var start = LocalInstant(OfferStartDate, OfferStartTime);
        var end = LocalInstant(OfferEndDate, OfferEndTime);
        if (start is null || end is null || start >= end)
        {
            error = "请选择有效的优惠开始和结束时间，结束时间须晚于开始时间。";
            return null;
        }

        var input = IsPercentageOffer ? OfferPercentage : OfferAmount;
        if ((!IsPercentageOffer && !IsFixedAmountOffer) || !decimal.TryParse(input, out var discount)
            || discount <= 0 || discount > (IsPercentageOffer ? 100m : 99999999999999.9999m)
            || decimal.Round(discount, 4) != discount)
        {
            error = "请输入有效的优惠减价，百分比须大于 0 且不超过 100，金额须大于 0，最多保留 4 位小数。";
            return null;
        }
        return new(IsPercentageOffer, discount, start.Value, end.Value);
    }

    private static DateTimeOffset? LocalInstant(DateTime? date, TimeSpan? time)
    {
        if (date is null || time is null) return null;
        var local = DateTime.SpecifyKind(date.Value.Date + time.Value, DateTimeKind.Unspecified);
        var zone = TimeZoneInfo.Local;
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) return null;
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static decimal? ApplyOffer(decimal? price, ShopProductOffer offer)
    {
        if (price is not { } unitPrice || offer is null) return price;
        return offer.IsPercentage
            ? decimal.Round(unitPrice * (1 - offer.Discount / 100), 4, MidpointRounding.AwayFromZero)
            : Math.Max(0, unitPrice - offer.Discount);
    }
}
