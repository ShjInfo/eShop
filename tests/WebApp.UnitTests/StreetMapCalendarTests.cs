using eShop.WebApp.Services.Workspace;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class StreetMapCalendarTests
{
    [TestMethod]
    public void BeijingMidnightChangesNaturalDayCountdownAndHolidayDayIsRetained()
    {
        var before=StreetMapCalendar.Read(DateTimeOffset.Parse("2026-12-21T15:59:59Z"));
        var after=StreetMapCalendar.Read(DateTimeOffset.Parse("2026-12-21T16:00:00Z"));
        Assert.AreEqual(new DateOnly(2026,12,21),before.Today);Assert.AreEqual(1,before.Festival!.DaysLeft);
        Assert.AreEqual("冬至",after.Festival!.Name);Assert.AreEqual(0,after.Festival.DaysLeft);
        Assert.AreEqual(new DateOnly(2026,12,22),after.Festival.Date);
    }
    [TestMethod]
    [DataRow("2025-10-01","中秋节","2025-10-06")]
    [DataRow("2026-11-26","冬至","2026-12-22")]
    [DataRow("2027-02-01","除夕","2027-02-05")]
    [DataRow("2027-02-06","春节","2027-02-06")]
    [DataRow("2027-04-01","清明节","2027-04-05")]
    [DataRow("2028-04-01","清明节","2028-04-04")]
    [DataRow("2028-12-01","冬至","2028-12-21")]
    public void LunarLeapMonthCrossYearAndSolarTermDatesMatchOfficialCalendar(string today,string name,string date)
    {
        var snapshot=StreetMapCalendar.Read(DateTimeOffset.Parse(today+"T12:00:00+08:00"));
        Assert.AreEqual(name,snapshot.Festival!.Name);Assert.AreEqual(DateOnly.Parse(date),snapshot.Festival.Date);
        Assert.AreEqual(DateOnly.Parse(date).DayNumber-DateOnly.Parse(today).DayNumber,snapshot.Festival.DaysLeft);
    }
}
