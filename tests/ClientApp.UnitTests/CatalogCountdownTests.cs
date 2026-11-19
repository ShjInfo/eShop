using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests;

[TestClass]
public class CatalogCountdownTests
{
    [TestMethod]
    public void CountdownTicksAndTransitionsFromUpcomingToActiveToExpired()
    {
        var now = DateTimeOffset.UtcNow;
        var item = new CatalogItem { Price = 100,
            Variants = new([], [], Offer: new(true, 20, now.AddSeconds(2), now.AddSeconds(5))) };
        item.RefreshPromotion(now);
        Assert.AreEqual("00:00:00:02", item.CountdownText);
        Assert.Contains("开始", item.CountdownDescription);
        item.RefreshCountdown(now.AddSeconds(1));
        Assert.AreEqual("00:00:00:01", item.CountdownText);
        item.RefreshCountdown(now.AddSeconds(2));
        Assert.AreEqual(80, item.DisplayPrice);
        Assert.AreEqual("00:00:00:03", item.CountdownText);
        Assert.Contains("结束", item.CountdownDescription);
        item.RefreshCountdown(now.AddSeconds(6));
        Assert.IsFalse(item.HasCountdown);
        Assert.AreEqual("00:00:00:00", item.CountdownText);
        Assert.AreEqual(100, item.DisplayPrice);
    }

    [TestMethod]
    public void CountdownKeepsDaysAndDoesNotInventDatesForQuantityOffers()
    {
        var now = DateTimeOffset.UtcNow;
        var item = new CatalogItem { Price = 100,
            Variants = new([], [], Offer: new(true, 20, now.AddDays(-1), now.AddDays(3).AddSeconds(1))) };
        item.RefreshPromotion(now);
        Assert.AreEqual("03:00:00:01", item.CountdownText);
        Assert.AreEqual("3天", item.CountdownDaysText);
        Assert.AreEqual("00:00:01", item.CountdownClockText);
        item.RefreshCountdown(now.AddSeconds(2));
        Assert.AreEqual("2天", item.CountdownDaysText);
        Assert.AreEqual("23:59:59", item.CountdownClockText);
        item.Variants = new([], [], [new(3, 65)]);
        Assert.IsFalse(item.HasCountdown);
    }
}
