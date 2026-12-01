using eShop.Festivals;
using Microsoft.Extensions.Caching.Memory;

namespace eShop.PlatformAdmin.API;

// Calculated only by the backend; every client receives the same date and traditional rules.
internal static class StreetAlmanacProvider
{
    internal const string Source = "lunar-csharp 1.6.9";
    internal static StreetAlmanac Read(DateOnly date)
    {
        // Use a civil date at noon; no customer time zone, birth data or location is involved.
        var lunar = Lunar.Solar.FromYmdHms(date.Year, date.Month, date.Day, 12).Lunar;
        return new(lunar.YearInGanZhi, lunar.MonthInGanZhi, lunar.DayInGanZhi, lunar.YearShengXiao,
            lunar.JieQi, "冲" + lunar.DayChongDesc + " · 煞" + lunar.DaySha,
            lunar.DayTianShen, lunar.GetDayYi(1).ToArray(), lunar.GetDayJi(1).ToArray(), Source);
    }

    internal static StreetCalendarMonth Enrich(StreetCalendarMonth month, IMemoryCache cache) => month with
    {
        Days = month.Days.Select(day => day with
        {
            Almanac = cache.GetOrCreate("street-almanac:" + Source + ":" + day.Date.ToString("yyyy-MM-dd"), entry =>
            {
                entry.SetSize(1).AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1);
                return Read(day.Date);
            })
        }).ToArray()
    };
}
