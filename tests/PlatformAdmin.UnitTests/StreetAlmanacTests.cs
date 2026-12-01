using eShop.Festivals;
using eShop.PlatformAdmin.API;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class StreetAlmanacTests
{
    [TestMethod]
    public void ZodiacAndYearChangeAtLunarNewYearRatherThanJanuaryFirst()
    {
        var before=StreetAlmanacProvider.Read(new(2026,2,16));
        var after=StreetAlmanacProvider.Read(new(2026,2,17));
        Assert.AreEqual("乙巳",before.YearGanZhi);Assert.AreEqual("蛇",before.Zodiac);
        Assert.AreEqual("丙午",after.YearGanZhi);Assert.AreEqual("马",after.Zodiac);
        Assert.AreNotEqual(before.DayGanZhi,after.DayGanZhi);
        Assert.IsNotEmpty(after.Yi);Assert.IsNotEmpty(after.Ji);
    }

    [TestMethod]
    public void SolarTermAndTraditionalMonthUseThePublishedLibraryConvention()
    {
        Assert.AreEqual("清明",StreetAlmanacProvider.Read(new(2024,4,4)).SolarTerm);
        // Upstream regression: the civil day of the term starts the traditional month (sect 1).
        Assert.AreEqual("丙戌",StreetAlmanacProvider.Read(new(1990,10,8)).MonthGanZhi);
        Assert.IsEmpty(StreetAlmanacProvider.Read(new(2024,4,5)).SolarTerm);
    }

    [TestMethod]
    public void EnrichmentPreservesPlatformFestivalsAndCoversSpilloverDates()
    {
        using var cache=new MemoryCache(new MemoryCacheOptions{SizeLimit=200});
        var festival=new PlatformFestival(Guid.NewGuid(),"平台节日",new(2026,2,17),"传统民俗","正月初一","已发布内容");
        var month=StreetCalendarRules.Month(2026,2,[festival],DateTimeOffset.Parse("2026-02-16T16:01:00Z"));
        var enriched=StreetAlmanacProvider.Enrich(month,cache);
        Assert.HasCount(42,enriched.Days);
        Assert.AreEqual(new DateOnly(2026,2,17),enriched.Today);
        Assert.AreEqual(festival,enriched.Days.Single(d=>d.Date==festival.Date).Festivals.Single());
        Assert.IsTrue(enriched.Days.All(d=>d.Almanac is {Source:StreetAlmanacProvider.Source}));
        var repeat=StreetAlmanacProvider.Enrich(month,cache);
        Assert.AreSame(enriched.Days[0].Almanac,repeat.Days[0].Almanac);
        foreach(var year in new[]{StreetCalendarRules.MinYear,StreetCalendarRules.MaxYear})
            Assert.IsTrue(StreetAlmanacProvider.Enrich(StreetCalendarRules.Month(year,12,[],DateTimeOffset.UtcNow),cache).Days.All(d=>d.Almanac is not null));
    }
}
