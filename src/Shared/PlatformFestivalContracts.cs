using System.Globalization;

namespace eShop.Festivals;

public sealed record StreetCalendarDay(DateOnly Date, string Lunar, string LunarFull, bool InMonth, PlatformFestival[] Festivals)
{
    public StreetAlmanac? Almanac { get; init; }
}
public sealed record StreetAlmanac(string YearGanZhi, string MonthGanZhi, string DayGanZhi, string Zodiac,
    string SolarTerm, string ChongSha, string DaySpirit, string[] Yi, string[] Ji, string Source);
public sealed record StreetCalendarMonth(int Year, int Month, DateOnly Today, StreetCalendarDay[] Days);

public static class StreetCalendarRules
{
    public const int MinYear = 2020, MaxYear = 2100;
    public static string LunarText(DateOnly date, bool full = false)
    {
        var calendar = new ChineseLunisolarCalendar();
        var value = date.ToDateTime(TimeOnly.MinValue);
        if (value < calendar.MinSupportedDateTime || value > calendar.MaxSupportedDateTime) return "农历暂不可用";
        var year = calendar.GetYear(value);
        var ordinal = calendar.GetMonth(value);
        var leap = calendar.GetLeapMonth(year);
        var month = ordinal - (leap > 0 && ordinal >= leap ? 1 : 0);
        string[] months = ["正", "二", "三", "四", "五", "六", "七", "八", "九", "十", "冬", "腊"];
        var monthText = (leap > 0 && ordinal == leap ? "闰" : "") + months[month - 1] + "月";
        var day = calendar.GetDayOfMonth(value);
        string[] digits = ["一", "二", "三", "四", "五", "六", "七", "八", "九", "十"];
        var dayText = day switch { 10 => "初十", 20 => "二十", 30 => "三十", _ => (day < 10 ? "初" : day < 20 ? "十" : "廿") + digits[(day - 1) % 10] };
        return full ? monthText + dayText : day == 1 ? monthText : dayText;
    }

    public static StreetCalendarMonth Month(int year, int month, IEnumerable<PlatformFestival> published, DateTimeOffset now)
    {
        if (year is < MinYear or > MaxYear || month is < 1 or > 12) throw new ArgumentException("日历支持2020—2100年，请选择有效月份。");
        var first = new DateOnly(year, month, 1);
        var start = first.AddDays(-(int)first.DayOfWeek);
        // Calendar dots use all enabled, published dates, independent of the banner's lead window.
        var festivals = published.Where(x => x.Enabled).OrderBy(x => x.Name, StringComparer.Ordinal).ToLookup(x => x.Date);
        var days = Enumerable.Range(0, 42).Select(i => start.AddDays(i)).Select(date =>
            new StreetCalendarDay(date, LunarText(date), LunarText(date, true), date.Month == month && date.Year == year, festivals[date].ToArray())).ToArray();
        return new(year, month, DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime), days);
    }
}

public sealed record PlatformFestival(Guid Id, string Name, DateOnly Date, string Category, string LunarText,
    string Description, bool Enabled = true, int LeadDays = 45, string Theme = "jade", string Icon = "lantern",
    string Headline = "", string Invitation = "发现附近的节日好物", string SearchTerm = "", string Animation = "glow", string Typography = "modern",
    bool ChangePlatformMark = false, bool ChangeStreetScene = false);
public sealed record FestivalEditor(PlatformFestival Draft, PlatformFestival? Published, long Revision, DateTimeOffset UpdatedOnUtc);
public sealed record SavePlatformFestival(long ExpectedRevision, PlatformFestival Draft, bool Publish = false);
public sealed record FestivalDisplay(DateTimeOffset ServerNow, DateOnly Today, PlatformFestival? Festival, int? DaysLeft)
{
    public string Html => Festival is null ? "" : FestivalPresentation.Html(Festival, DaysLeft ?? 0);
}

public static class PlatformFestivalRules
{
    public static readonly string[] Themes = ["jade", "festive-red", "warm-gold", "winter-blue"];
    public static readonly string[] Icons = ["lantern", "moon", "flower", "gift", "snow", "leaf", "star"];
    public static readonly string[] Animations = ["none", "glow", "float"];
    public static void Validate(PlatformFestival item)
    {
        if (item is null || new[]{item.Name,item.Category,item.LunarText,item.Description,item.Headline,item.Invitation,item.SearchTerm}.Any(x=>x is null) || item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 24 || item.Date.Year is < 2020 or > 2100 ||
            item.LeadDays is < 0 or > 366 || item.Category.Length > 30 || item.LunarText.Length > 60 || item.Description.Length > 600 ||
            item.Headline.Length > 40 || item.Invitation.Length > 40 || item.SearchTerm.Length > 80 ||
            !Themes.Contains(item.Theme) || !Icons.Contains(item.Icon) || !Animations.Contains(item.Animation) || item.Typography is not ("modern" or "classic"))
            throw new ArgumentException("节日资料无效：请核对名称、日期、字数、提前展示天数及预设样式。");
        if (new[] { item.Name, item.Category, item.LunarText, item.Description, item.Headline, item.Invitation, item.SearchTerm }.Any(x => x.Any(c => char.IsControl(c) && c is not '\n' and not '\r')))
            throw new ArgumentException("节日文案不能包含控制字符。");
    }
    public static FestivalDisplay Display(IEnumerable<PlatformFestival> published, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var next = published.Where(x => x.Enabled && x.Date >= today && x.Date.DayNumber - today.DayNumber <= x.LeadDays)
            .OrderBy(x => x.Date).ThenBy(x => x.Name, StringComparer.Ordinal).FirstOrDefault();
        return new(now, today, next, next is null ? null : next.Date.DayNumber - today.DayNumber);
    }
    public static string Glyph(string icon) => icon switch { "moon" => "☾", "flower" => "✿", "gift" => "🎁", "snow" => "❄", "leaf" => "🍃", "star" => "✦", _ => "🏮" };
}
