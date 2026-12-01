using eShop.PlatformAdmin.API;
using eShop.Shop.API;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class ShopMapPromotionTests
{
    [TestMethod]
    public void ExplicitMapAdvertisingIsOptInTimeBoundAndPlainText()
    {
        var now=DateTimeOffset.UtcNow;
        Assert.IsFalse(ShopMapPromotionSettings.Empty.ActiveAt(now));
        var ad=new ShopMapPromotionSettings(true,7,"青茶优惠","指定规格，详见商品页",now,now.AddDays(1));
        Assert.IsTrue(ad.Validate(now).ActiveAt(now));
        Assert.IsFalse(ad.ActiveAt(ad.EndsAt));
        Assert.IsFalse(ad.ActiveAt(now.AddTicks(-1)));
        Assert.ThrowsExactly<ShopRegistrationException>(()=>(ad with{Title=new string('字',21)}).Validate(now));
        Assert.ThrowsExactly<ShopRegistrationException>(()=>(ad with{Description="<img>"}).Validate(now));
        Assert.ThrowsExactly<ShopRegistrationException>(()=>(ad with{Title="两行\n广告"}).Validate(now));
        Assert.ThrowsExactly<ShopRegistrationException>(()=>(ad with{ProductId=0}).Validate(now));
        Assert.IsFalse((ad with{Suppressed=true}).ActiveAt(now));
        var threshold=PlatformAdminRepository.MapPromotionNextStartAfter(now,15,10);
        Assert.AreEqual(now.AddDays(15),threshold);
        Assert.IsFalse(now.AddDays(15)>threshold);
        Assert.IsTrue(now.AddDays(15).AddTicks(1)>threshold);
        Assert.AreEqual(now.AddDays(20),PlatformAdminRepository.MapPromotionNextStartAfter(now,15,20));
    }
    [TestMethod]
    public void OnlyCurrentValidOffersCanBeAdvertised()
    {
        var now=DateTimeOffset.UtcNow;
        var offer=new ShopProductOffer(true,10,now,now.AddHours(1));
        Assert.IsTrue(ShopCatalogRepository.MapOfferActive(offer,now));
        Assert.IsFalse(ShopCatalogRepository.MapOfferActive(offer,offer.EndsAt));
        Assert.IsFalse(ShopCatalogRepository.MapOfferActive(offer,now.AddTicks(-1)));
        Assert.IsFalse(ShopCatalogRepository.MapOfferActive(offer with{Discount=101},now));
        Assert.IsFalse(ShopCatalogRepository.MapOfferActive(offer with{Discount=0},now));
        Assert.IsFalse(ShopCatalogRepository.MapOfferActive(null,now));
        Assert.IsTrue(ShopCatalogRepository.MapOfferActive(offer with{Discount=100},now));
    }
}
