using System.Globalization;
using System.Text.Json.Serialization;

namespace eShop.ClientApp.Models.Catalog;

public partial class CatalogItem
{
    private DateTimeOffset _countdownAt = DateTimeOffset.UtcNow;
    private DateTimeOffset? CountdownTarget => DisplayState.CountdownTarget;

    [JsonIgnore] public bool HasCountdown => CountdownTarget.HasValue;
    [JsonIgnore] public string CountdownDescription => DisplayState.Upcoming
        ? "距活动开始，天：时：分：秒" : "距活动结束，天：时：分：秒";
    private TimeSpan CountdownRemaining => TimeSpan.FromSeconds(CountdownTarget is { } target
        ? Math.Max(0, Math.Ceiling((target - _countdownAt).TotalSeconds)) : 0);
    [JsonIgnore] public string CountdownDaysText => $"{CountdownRemaining.Days}天";
    [JsonIgnore] public string CountdownClockText => CountdownRemaining.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
    [JsonIgnore] public string CountdownText
    {
        get
        {
            var remaining = CountdownRemaining;
            return string.Create(CultureInfo.InvariantCulture,
                $"{remaining.Days:00}:{remaining.Hours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}");
        }
    }

    internal void RefreshCountdown(DateTimeOffset now)
    {
        if (NextPromotionChange is { } boundary && boundary <= now)
        {
            RefreshPromotion(now);
            return;
        }
        _countdownAt = now;
        OnPropertyChanged(nameof(CountdownText));
        OnPropertyChanged(nameof(CountdownDaysText));
        OnPropertyChanged(nameof(CountdownClockText));
    }
}
