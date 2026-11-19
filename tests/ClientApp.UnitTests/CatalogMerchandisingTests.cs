using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests;

[TestClass]
public class CatalogMerchandisingTests
{
    [TestMethod]
    public void TrialBadgeRequiresExplicitModeAndExplainsEachMarketingOffer()
    {
        var item = new CatalogItem();
        Assert.HasCount(0, item.BenefitTags);
        item.TrialMode = TrialPurchaseMode.TryBeforeBuying;
        Assert.AreEqual("尝", item.BenefitTags.Single().Label);
        Assert.Contains("先尝后买", item.BenefitTags.Single().Description);
        item.TrialMode = TrialPurchaseMode.PayWhenSatisfied;
        Assert.Contains("满意后付款", item.BenefitTags.Single().Description);
        item.TrialMode = TrialPurchaseMode.None;
        Assert.HasCount(0, item.BenefitTags);
        item.HasPurchaseLottery = true;
        Assert.AreEqual("奖", item.BenefitTags.Single().Label);
        Assert.Contains("购买可参与抽奖", item.BenefitTags.Single().Description);
        item.HasPurchaseLottery = false;
        Assert.HasCount(0, item.BenefitTags);
    }

    [TestMethod]
    public void CouponAndBundleIndicatorsRequireExplicitMetadata()
    {
        var item = new CatalogItem { Variants = new([], [new([], 10)]) };
        Assert.IsFalse(item.CanUseCoupons);
        Assert.IsFalse(item.HasBundleOffer);
        item.Variants = item.Variants with { AllowsCoupons = true };
        item.HasBundleOffer = true;
        Assert.IsTrue(item.CanUseCoupons);
        Assert.IsTrue(item.HasBundleOffer);
        CollectionAssert.AreEqual(new[] { "券", "组" }, item.BenefitTags.Select(tag => tag.Label).ToArray());
    }

    [TestMethod]
    public void ShortPromotionBadgesRetainFullTermsInTooltips()
    {
        var now = DateTimeOffset.UtcNow;
        var item = new CatalogItem { Price = 100,
            Variants = new([], [], [new(3, 65)], new(true, 70, now.AddDays(-1), now.AddDays(1))) };
        CollectionAssert.AreEqual(new[] { "限折", "满减" }, item.BenefitTags.Select(tag => tag.Label).ToArray());
        Assert.Contains("限时3折", item.BenefitTags[0].Description);
        Assert.Contains(" 至 ", item.BenefitTags[0].Description);
        Assert.Contains("满3件优惠", item.BenefitTags[1].Description);
        Assert.Contains("阶梯价", item.BenefitTags[1].Description);
        item.Variants = item.Variants with { Offer = null };
        CollectionAssert.AreEqual(new[] { "满减" }, item.BenefitTags.Select(tag => tag.Label).ToArray());
        item.Variants = new([], [], Offer: new(false, 20, now.AddDays(-1), now.AddDays(1)));
        Assert.AreEqual("直降", item.BenefitTags.Single().Label);
        Assert.Contains("限时直降", item.BenefitTags.Single().Description);
        item.Variants = item.Variants with { Offer = new(true, 100, now.AddDays(-1), now.AddDays(1)) };
        Assert.AreEqual("免单", item.BenefitTags.Single().Label);
        Assert.Contains("限时免单", item.BenefitTags.Single().Description);
        item.Variants = item.Variants with { Offer = new(true, 20, now.AddDays(1), now.AddDays(2)) };
        Assert.AreEqual("预告", item.BenefitTags.Single().Label);
        Assert.Contains("活动预告：限时8折", item.BenefitTags.Single().Description);
        Assert.Contains("开始", item.BenefitTags.Single().Description);
        Assert.Contains("结束", item.BenefitTags.Single().Description);
    }

    [TestMethod]
    public void StarsUseFivePointAverageAndAlwaysTotalFive()
    {
        var item = new CatalogItem();
        foreach (var score in new decimal?[] { null, -1, 0, 1, 2.2m, 3.3m, 4.2m, 4.5m, 5, 6 })
        {
            item.AverageRating = score;
            var expected = score is >= 0 and <= 5 ? (int)decimal.Round(score.Value, 0, MidpointRounding.AwayFromZero) : 0;
            Assert.AreEqual(expected, item.RatingStars);
            Assert.AreEqual(5, item.LitRatingStars.Length + item.UnlitRatingStars.Length);
        }
    }

    [TestMethod]
    public void DisabledRatingsAndMissingDataDoNotInventReviews()
    {
        var item = new CatalogItem();
        Assert.AreEqual("暂无评价", item.RatingDescription);
        item.AverageRating = 5;
        var changes = new List<string>();
        item.PropertyChanged += (_, args) => changes.Add(args.PropertyName!);
        item.Variants = new([], [], AllowsRatings: false);
        Assert.AreEqual(0, item.RatingStars);
        Assert.AreEqual("未开放评分", item.RatingDescription);
        CollectionAssert.Contains(changes, nameof(CatalogItem.LitRatingStars));
        CollectionAssert.Contains(changes, nameof(CatalogItem.CanUseCoupons));
    }
}
