using eShop.PlatformAdmin.API;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class ShopBusinessClockTests
{
    private static ShopBusinessHours Hours(params ShopBusinessDay[] days) => new(true,"Asia/Shanghai",days,[]);
    private static bool Open(ShopBusinessHours hours,string utc) => ShopBusinessClock.Evaluate(1,true,false,hours,DateTimeOffset.Parse(utc)).IsOpen;

    [TestMethod]
    public void SplitPeriodsRespectLocalTimeAndHalfOpenBoundaries()
    {
        var hours=ShopBusinessClock.Validate(Hours(new ShopBusinessDay(1,[new("09:00","12:00"),new("13:00","18:00")])));
        Assert.IsFalse(Open(hours,"2026-11-23T00:59:59Z"));
        Assert.IsTrue(Open(hours,"2026-11-23T01:00:00Z"));
        Assert.IsFalse(Open(hours,"2026-11-23T04:00:00Z"));
        Assert.IsTrue(Open(hours,"2026-11-23T05:00:00Z"));
        var rest=ShopBusinessClock.Evaluate(1,true,false,hours,DateTimeOffset.Parse("2026-11-23T10:00:00Z"));
        Assert.IsFalse(rest.IsOpen);
        Assert.IsTrue(rest.AcceptingOrders);
        Assert.AreEqual(ShopBusinessClock.RestMessage,rest.Message);
    }

    [TestMethod]
    public void OvernightCrossesSundayBoundaryButClosedDateOverridesTail()
    {
        var hours=ShopBusinessClock.Validate(Hours(new ShopBusinessDay(6,[new("22:00","02:00")])));
        Assert.IsTrue(Open(hours,"2026-11-28T15:00:00Z"));
        Assert.IsTrue(Open(hours,"2026-11-28T17:59:59Z"));
        Assert.IsFalse(Open(hours,"2026-11-28T18:00:00Z"));
        var closed=hours with { Exceptions=[new(new DateOnly(2026,11,29),[])] };
        Assert.IsFalse(Open(closed,"2026-11-28T17:00:00Z"));
        var special=closed with { Exceptions=[new(new DateOnly(2026,11,29),[new("10:00","11:00")])] };
        Assert.IsTrue(Open(special,"2026-11-29T02:00:00Z"));
    }

    [TestMethod]
    public void DefaultManualSwitchAndDisabledStateRemainDistinct()
    {
        var now=DateTimeOffset.UtcNow;
        Assert.IsTrue(ShopBusinessClock.Evaluate(1,true,false,ShopBusinessHours.Default,now).IsOpen);
        Assert.IsTrue(ShopBusinessClock.Evaluate(1,false,false,ShopBusinessHours.Default,now).AcceptingOrders);
        Assert.IsFalse(ShopBusinessClock.Evaluate(1,false,false,ShopBusinessHours.Default,now).IsOpen);
        Assert.IsFalse(ShopBusinessClock.Evaluate(1,true,true,ShopBusinessHours.Default,now).AcceptingOrders);
        Assert.IsTrue(Open(Hours(new ShopBusinessDay(1,[new("00:00","24:00")])),"2026-11-23T15:59:59Z"));
    }

    [TestMethod]
    public void InvalidTimeZoneDuplicatesAndOverlappingOvernightPeriodsAreRejected()
    {
        foreach(var hours in new[] {
            Hours() with { TimeZoneId="invalid/zone" },
            Hours(new ShopBusinessDay(7,[])), Hours(new ShopBusinessDay(1,[]),new(1,[])),
            Hours(new ShopBusinessDay(1,[new("12:00","12:00")])), Hours(new ShopBusinessDay(1,[new("25:00","26:00")])),
            Hours(new ShopBusinessDay(6,[new("22:00","02:00")]),new(0,[new("01:00","03:00")])),
            Hours() with { Exceptions=[new(new(2026,12,1),[]),new(new(2026,12,1),[])] }
        }) Assert.ThrowsExactly<ArgumentException>(()=>ShopBusinessClock.Validate(hours));
    }

    [TestMethod]
    public void DaylightSavingUsesShopLocalClockRatherThanFixedUtcOffset()
    {
        var hours=ShopBusinessClock.Validate(Hours(new ShopBusinessDay(0,[new("01:00","02:00")])) with { TimeZoneId="America/New_York" });
        Assert.IsTrue(Open(hours,"2026-11-01T05:30:00Z"));
        Assert.IsTrue(Open(hours,"2026-11-01T06:30:00Z"));
        Assert.IsFalse(Open(hours,"2026-11-01T07:00:00Z"));
    }
}
