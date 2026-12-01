using eShop.Festivals;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class StreetCalendarMonthTests
{
    [TestMethod]
    public void MonthIncludesAllPublishedFestivalsWithoutBannerLeadWindowAndUsesBeijingToday()
    {
        var spring=new PlatformFestival(Guid.NewGuid(),"春节",new(2026,2,17),"传统节日","正月初一","团圆",LeadDays:0);
        var extra=spring with{Id=Guid.NewGuid(),Name="本地节日"};
        var disabled=spring with{Id=Guid.NewGuid(),Name="停用节日",Enabled=false};
        var month=StreetCalendarRules.Month(2026,2,[spring,extra,disabled],DateTimeOffset.Parse("2026-02-16T16:00:00Z"));
        Assert.HasCount(42,month.Days);Assert.AreEqual(DayOfWeek.Sunday,month.Days[0].Date.DayOfWeek);
        Assert.AreEqual(new DateOnly(2026,2,17),month.Today);
        var day=month.Days.Single(x=>x.Date==spring.Date);Assert.AreEqual("正月初一",day.LunarFull);Assert.HasCount(2,day.Festivals);
        Assert.IsTrue(month.Days.Where(x=>x.InMonth).All(x=>x.Date.Month==2));
    }
    [TestMethod]
    public void LeapLunarMonthAndYearBoundariesRemainCorrect()
    {
        Assert.AreEqual("闰二月初一",StreetCalendarRules.LunarText(new(2023,3,22),true));
        Assert.AreEqual("闰二月",StreetCalendarRules.LunarText(new(2023,3,22)));
        Assert.AreEqual("三月初一",StreetCalendarRules.LunarText(new(2023,4,20),true));
        Assert.HasCount(42,StreetCalendarRules.Month(2020,1,[],DateTimeOffset.UtcNow).Days);
        Assert.HasCount(42,StreetCalendarRules.Month(2100,12,[],DateTimeOffset.UtcNow).Days);
        Assert.ThrowsExactly<ArgumentException>(()=>StreetCalendarRules.Month(2026,13,[],DateTimeOffset.UtcNow));
        Assert.ThrowsExactly<ArgumentException>(()=>StreetCalendarRules.Month(2101,1,[],DateTimeOffset.UtcNow));
    }
}
