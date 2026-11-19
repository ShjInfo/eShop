using System.Text.Json;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests;

[TestClass]
public class CatalogPromotionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    private static CatalogItem Item(decimal price, ShopProductOffer? offer = null,
        ShopQuantityPrice[]? tiers = null) => new()
    {
        Price = price, Variants = new([], [], tiers, offer)
    };

    [TestMethod]
    public void PercentageOfferUsesCheckoutRoundingAndKeepsOriginalPrice()
    {
        var item = Item(12.3456m, new(true, 15, Now, Now.AddHours(1)));
        item.RefreshPromotion(Now);
        Assert.AreEqual(10.4938m, item.DisplayPrice);
        Assert.AreEqual(12.3456m, item.Price);
        Assert.IsTrue(item.HasActiveOffer);
        Assert.AreEqual("优惠价", item.PriceCaption);
        Assert.Contains("限时8.5折", item.PromotionText);
        CollectionAssert.AreEqual(new[] { "限时8.5折" }, item.PromotionTags.ToArray());
        Assert.IsTrue(item.HasPromotion);
        Assert.Contains("活动至", item.PromotionNote);
    }

    [TestMethod]
    public void FixedOfferAndFreeOfferNeverProduceNegativePrices()
    {
        var item = Item(50, new(false, 80, Now, Now.AddHours(1)));
        item.RefreshPromotion(Now);
        Assert.AreEqual(0m, item.DisplayPrice);
        Assert.Contains("限时直降", item.PromotionText);
        item.Variants = new([], [], null, new(true, 100, Now, Now.AddHours(1)));
        item.RefreshPromotion(Now);
        Assert.AreEqual(0m, item.DisplayPrice);
        Assert.Contains("限时免单", item.PromotionText);
    }

    [TestMethod]
    public void ScheduledAndExpiredOffersUseHalfOpenTimeWindow()
    {
        var item = Item(100, new(true, 20, Now.AddMinutes(1), Now.AddMinutes(2)));
        item.RefreshPromotion(Now);
        Assert.AreEqual(100m, item.DisplayPrice);
        Assert.IsFalse(item.HasActiveOffer);
        Assert.Contains("活动预告", item.PromotionText);
        CollectionAssert.AreEqual(new[] { "活动预告" }, item.PromotionTags.ToArray());
        Assert.AreEqual(Now.AddMinutes(1), item.NextPromotionChange);
        item.RefreshPromotion(Now.AddMinutes(1));
        Assert.AreEqual(80m, item.DisplayPrice);
        Assert.AreEqual(Now.AddMinutes(2), item.NextPromotionChange);
        item.RefreshPromotion(Now.AddMinutes(2));
        Assert.AreEqual(100m, item.DisplayPrice);
        Assert.AreEqual("暂无活动", item.PromotionText);
        Assert.IsFalse(item.HasPromotion);
        Assert.HasCount(0, item.PromotionTags);
        Assert.AreEqual("暂无活动", item.PromotionNote);
        Assert.IsNull(item.NextPromotionChange);
    }

    [TestMethod]
    public void QuantityConditionsDoNotBecomeUnconditionalSalePrices()
    {
        var item = Item(100, tiers: [new(10, 60), new(3, 80), new(2, 120)]);
        item.RefreshPromotion(Now);
        Assert.AreEqual(100m, item.DisplayPrice);
        Assert.IsFalse(item.HasActiveOffer);
        Assert.AreEqual("满3件享阶梯价", item.PromotionText);
        item.Variants = new([new(Guid.NewGuid(), "规格", "大", 20)], [],
            Offer: new(true, 20, Now, Now.AddHours(1)));
        item.RefreshPromotion(Now);
        Assert.AreEqual("基础优惠价", item.PriceCaption);
    }

    [TestMethod]
    public void InvalidAndMissingOffersDoNotInventDiscounts()
    {
        var item = Item(100, new(true, 101, Now, Now.AddHours(1)));
        item.RefreshPromotion(Now);
        Assert.AreEqual(100m, item.DisplayPrice);
        Assert.AreEqual("售价", item.PriceCaption);
        Assert.AreEqual("暂无活动", item.PromotionText);
        item.Variants = null;
        item.RefreshPromotion(Now);
        Assert.AreEqual("暂无活动", item.PromotionText);
    }

    [TestMethod]
    public void ProductJsonPreservesOfferRulesForCatalogCards()
    {
        var payload = JsonSerializer.Serialize(Item(100, new(true, 20, Now, Now.AddHours(1))),
            EShopJsonSerializerContext.Default.CatalogItem);
        var item = JsonSerializer.Deserialize(payload, EShopJsonSerializerContext.Default.CatalogItem)!;
        item.RefreshPromotion(Now);
        Assert.AreEqual(80m, item.DisplayPrice);
        Assert.IsNotNull(item.Variants.Offer);
        Assert.IsFalse(payload.Contains("DisplayPrice", StringComparison.OrdinalIgnoreCase));
    }
}
