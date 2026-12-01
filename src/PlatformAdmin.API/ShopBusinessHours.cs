using System.Globalization;

namespace eShop.PlatformAdmin.API;

public sealed record ShopBusinessPeriod(string Start, string End);
public sealed record ShopBusinessDay(int DayOfWeek, ShopBusinessPeriod[] Periods);
public sealed record ShopBusinessException(DateOnly Date, ShopBusinessPeriod[] Periods);
public sealed record ShopBusinessHours(bool Enabled, string TimeZoneId, ShopBusinessDay[] Weekly,
    ShopBusinessException[] Exceptions, long Revision = 0)
{
    public static ShopBusinessHours Default => new(false, "Asia/Shanghai", [], []);
}
public sealed record ShopBusinessStatus(int ShopId, bool IsOpen, bool AcceptingOrders,
    string Message, DateTimeOffset EvaluatedAtUtc, ShopBusinessHours Hours);

public static class ShopBusinessClock
{
    public const string RestMessage = "本店休息中，仍可下单，营业后处理。";

    public static ShopBusinessHours Validate(ShopBusinessHours hours)
    {
        ArgumentNullException.ThrowIfNull(hours);
        if (string.IsNullOrWhiteSpace(hours.TimeZoneId) || hours.TimeZoneId.Length > 100)
            throw new ArgumentException("请选择有效的店铺时区。");
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(hours.TimeZoneId); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        { throw new ArgumentException("请选择有效的店铺时区。"); }
        if (hours.Revision < 0 || hours.Weekly is null || hours.Exceptions is null || hours.Weekly.Length > 7 || hours.Exceptions.Length > 366)
            throw new ArgumentException("每周最多配置七天、指定日期例外最多配置 366 天。");
        if (hours.Weekly.Any(day => day is null || day.DayOfWeek is < 0 or > 6) ||
            hours.Weekly.Select(day => day.DayOfWeek).Distinct().Count() != hours.Weekly.Length ||
            hours.Exceptions.Any(day => day is null) || hours.Exceptions.Select(day => day.Date).Distinct().Count() != hours.Exceptions.Length)
            throw new ArgumentException("星期须为 0（周日）至 6（周六），同一星期或日期不能重复。");
        foreach (var day in hours.Weekly) ValidatePeriods(day.Periods);
        foreach (var day in hours.Exceptions) ValidatePeriods(day.Periods);
        // Detect overlap over the week boundary, including overnight periods.
        var week = hours.Weekly.SelectMany(day => day.Periods.Select(period =>
        {
            var (start, end) = Minutes(period);
            return (Start: day.DayOfWeek * 1440 + start, End: day.DayOfWeek * 1440 + end);
        })).ToArray();
        foreach (var left in week)
            foreach (var right in week)
                foreach (var shift in new[] { -10080, 0, 10080 })
                    if ((left != right || shift != 0) && left.Start < right.End + shift && right.Start + shift < left.End)
                        throw new ArgumentException("每周营业时段重叠，请检查跨午夜时段。");
        return hours;
    }

    public static ShopBusinessStatus Evaluate(int shopId, bool manuallyOpen, bool disabled,
        ShopBusinessHours hours, DateTimeOffset now)
    {
        var open = manuallyOpen && !disabled;
        if (open && hours.Enabled)
        {
            var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(hours.TimeZoneId));
            var date = DateOnly.FromDateTime(local.DateTime);
            var minute = local.TimeOfDay.TotalMinutes;
            var special = hours.Exceptions.FirstOrDefault(day => day.Date == date);
            var today = special?.Periods ?? Periods(date);
            open = today.Any(period => { var (start, end) = Minutes(period); return minute >= start && minute < end; });
            // A full-date exception takes precedence over the previous day's overnight tail.
            if (!open && special is null && date > DateOnly.MinValue)
                open = Periods(date.AddDays(-1)).Any(period => { var (_, end) = Minutes(period); return end > 1440 && minute < end - 1440; });

            ShopBusinessPeriod[] Periods(DateOnly day) => hours.Exceptions.FirstOrDefault(item => item.Date == day)?.Periods
                ?? hours.Weekly.FirstOrDefault(item => item.DayOfWeek == (int)day.DayOfWeek)?.Periods ?? [];
        }
        return new(shopId, open, !disabled, disabled ? "本店暂不可交易。" : open ? "营业中" : RestMessage, now, hours);
    }

    private static void ValidatePeriods(ShopBusinessPeriod[] periods)
    {
        if (periods is null || periods.Length > 8) throw new ArgumentException("每天最多配置八个营业时段，休息日使用空时段。");
        var ranges = periods.Select(Minutes).OrderBy(range => range.Start).ToArray();
        for (var i = 1; i < ranges.Length; i++)
            if (ranges[i].Start < ranges[i - 1].End) throw new ArgumentException("同一天的营业时段不能重叠。");
    }

    private static (int Start, int End) Minutes(ShopBusinessPeriod period)
    {
        if (period is null || !TimeOnly.TryParseExact(period.Start, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            (period.End != "24:00" && !TimeOnly.TryParseExact(period.End, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
            throw new ArgumentException("营业时间格式为 HH:mm；结束时间可用 24:00。");
        var from = start.Hour * 60 + start.Minute;
        var until = period.End == "24:00" ? 1440 : TimeOnly.ParseExact(period.End, "HH:mm", CultureInfo.InvariantCulture).Hour * 60
            + TimeOnly.ParseExact(period.End, "HH:mm", CultureInfo.InvariantCulture).Minute;
        if (from == until) throw new ArgumentException("开始和结束时间不能相同；全天营业使用 00:00–24:00。");
        return (from, until < from ? until + 1440 : until);
    }
}
