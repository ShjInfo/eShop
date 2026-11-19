using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests;

[TestClass]
public class CatalogPromotionDetailsTests
{
    [TestMethod]
    public void DetailsShowAllQuantityTiersTrialAndLotteryRulesAndActiveDiscount()
    {
        var now = DateTimeOffset.UtcNow;
        var item = new CatalogItem { Price = 100, Variants = new([], [], [new(3, 80), new(5, 70)],
            new(true, 20, now.AddHours(-1), now.AddHours(1)), AllowsCoupons: true,
            TrialMode: "PayWhenSatisfied", TrialTerms: "体验2天后确认付款", HasPurchaseLottery: true, LotteryTerms: "每单1次，周日开奖") };
        var details = item.GetPromotionDetails(amount => amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        Assert.IsTrue(details.Any(row => row.Title.Contains("券")));
        Assert.IsTrue(details.Any(row => row.Title == "限折 · 进行中" && row.Description.Contains("8折")));
        var tiers = details.Single(row => row.Title.Contains("阶梯价")).Description;
        Assert.Contains("满3件，每件80.00", tiers); Assert.Contains("满5件，每件70.00", tiers);
        Assert.IsTrue(details.Any(row => row.Title.Contains("尝") && row.Description.Contains("体验2天")));
        Assert.IsTrue(details.Any(row => row.Title.Contains("奖") && row.Description.Contains("周日开奖")));
        Assert.AreEqual(80m, item.DisplayPrice);
    }

    [TestMethod]
    [DataRow(false, 25, "直降")]
    [DataRow(true, 100, "免单")]
    public void FutureAndExpiredOffersExplainTheirStateWithoutReducingCurrentPrice(bool percentage, int discount, string label)
    {
        var now = DateTimeOffset.UtcNow;
        var item = new CatalogItem { Price = 100, Variants = new([], [], Offer: new(percentage, discount, now.AddHours(1), now.AddHours(2))) };
        var details = item.GetPromotionDetails(amount => amount.ToString());
        Assert.IsTrue(details.Any(row => row.Title == label + " · 预告 · 尚未开始"));
        Assert.AreEqual(100m, item.DisplayPrice);
        item.Variants = item.Variants with { Offer = item.Variants.Offer with { StartsAt = now.AddHours(-2), EndsAt = now.AddHours(-1) } };
        Assert.IsTrue(item.GetPromotionDetails(amount => amount.ToString()).Any(row => row.Title == label + " · 已结束"));
        Assert.AreEqual(100m, item.DisplayPrice);
    }

    [TestMethod]
    public void BundleDetailsListAllMembersAndKeepBundleIdentity()
    {
        var item = new CatalogItem { Id = 0, ShopId = 21, Price = 299,
            Bundle = new(1, "组合", 299, 5, [new(1, "头盔", 1), new(2, "冰爪", 2)]) };
        var details = item.GetPromotionDetails(amount => amount.ToString());
        var group = details.Single(row => row.Title.Contains("组")).Description;
        Assert.Contains("299", group); Assert.Contains("头盔 × 1", group); Assert.Contains("冰爪 × 2", group);
        Assert.AreEqual(0, item.Id); Assert.AreEqual(1L, item.Bundle.Id);
    }
}
