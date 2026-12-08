#nullable enable

namespace eShop.ConsumptionCalendar;

public sealed record CalendarEntry(DateOnly Date, bool Refund, string Currency, decimal Amount, string Category);
public sealed record CalendarSyncState(string? Version, DateTimeOffset? PublishedAt);
public sealed record CalendarUpload(string? ExpectedVersion, CalendarEntry[] Entries);
public sealed record CalendarMonth(CalendarSyncState Sync, CalendarEntry[] Entries);
public sealed record ConsumptionPlan(DateOnly Month, decimal? Amount)
{
    public static DateOnly NextMonth(DateTimeOffset now)
    {
        var date = now.ToOffset(TimeSpan.FromHours(8));
        return new DateOnly(date.Year, date.Month, 1).AddMonths(1);
    }
}
