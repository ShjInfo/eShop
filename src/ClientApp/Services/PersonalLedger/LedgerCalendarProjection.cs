using eShop.ConsumptionCalendar;

namespace eShop.ClientApp.Services.PersonalLedger;

internal static class LedgerCalendarProjection
{
    public static CalendarEntry[] Create(IEnumerable<LedgerEntry> entries) =>
        entries.Where(entry => entry.Direction is "支出" or "退款")
            .Select(entry => new CalendarEntry(DateOnly.FromDateTime(entry.OccurredAt), entry.Direction == "退款",
                entry.Currency, entry.Amount, entry.Category)).ToArray();
}
