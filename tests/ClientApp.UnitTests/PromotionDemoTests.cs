using eShop.ClientApp.Services.Catalog;

namespace ClientApp.UnitTests;

[TestClass]
public class PromotionDemoTests
{
    [TestMethod]
    public void FullDemoCoversEveryBadgeWithoutStackingExclusiveOfferModes()
    {
        var products = PromotionDemoData.Create(DateTimeOffset.UtcNow);
        var cards = products.Select(PromotionDemoData.Card).ToArray();
        var badges = cards.SelectMany(card => card.BenefitTags).Select(tag => tag.Label).ToHashSet();
        foreach (var label in new[] { "券", "组", "满减", "限折", "直降", "免单", "预告", "尝", "奖" })
            Assert.Contains(label, badges);
        CollectionAssert.AreEqual(new decimal[] { 80, 85, 0, 100 }, cards.Select(card => card.DisplayPrice).ToArray());
        Assert.IsFalse(cards[3].HasActiveOffer); Assert.IsTrue(cards.All(card => card.HasCountdown));
        Assert.IsTrue(cards.All(card => card.Variants.TrialTerms.Length > 0 && card.Variants.LotteryTerms.Length > 0));
        Assert.IsTrue(cards.All(card => card.BenefitTags.Count(tag => tag.Label is "限折" or "直降" or "免单" or "预告") == 1));
    }
}
