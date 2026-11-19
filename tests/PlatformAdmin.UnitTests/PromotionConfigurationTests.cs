using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

[TestClass]
public class PromotionConfigurationTests
{
    [TestMethod]
    [DataRow("Invalid", "规则", false, "")]
    [DataRow("TryBeforeBuying", "", false, "")]
    [DataRow("None", "", true, "")]
    public void InvalidMarketingRulesAreRejected(string trial, string terms, bool lottery, string lotteryTerms)
    {
        var product = new ShopCatalogItem { Price = 100, Variants = new([], [], TrialMode: trial,
            TrialTerms: terms, HasPurchaseLottery: lottery, LotteryTerms: lotteryTerms) };
        Assert.ThrowsExactly<ArgumentException>(() => ShopProductMetadata.Normalize(product));
    }

    [TestMethod]
    public void AbsentMarketingFieldsRemainAbsentForOldClientMerge()
    {
        var product = new ShopCatalogItem { Price = 100, Variants = new([], []) };
        ShopProductMetadata.Normalize(product);
        Assert.IsNull(product.Variants!.TrialMode);
        Assert.IsNull(product.Variants.TrialTerms);
        Assert.IsNull(product.Variants.HasPurchaseLottery);
        Assert.IsNull(product.Variants.LotteryTerms);
    }
}
