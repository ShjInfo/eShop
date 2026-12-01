using eShop.ClientApp.Services.Catalog;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests;

[TestClass]
public class CatalogSelectionPriceTests
{
    [TestMethod]
    public void SelectedOptionsAndExactCombinationArePricedBeforePercentageOffer()
    {
        var model = Guid.NewGuid(); var size = Guid.NewGuid(); var other = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var config = new ShopVariantConfiguration(
            [new(model, "型号", "升级款", 20, Required: true), new(size, "容量", "大", 30), new(other, "容量", "小", 0)],
            [new([model], -40), new([size, model], -10)],
            Offer: new(true, 20, now.AddMinutes(-1), now.AddMinutes(1)));
        var quote = CatalogSelectionPrice.Quote(100, config, [model, size], now);
        Assert.AreEqual(140m, quote.BasePrice);
        Assert.AreEqual(112m, quote.Price);
        Assert.AreEqual("", quote.Problem);
    }

    [TestMethod]
    public void RequiredMissingUnknownOrDuplicateAttributeDoesNotProduceBuyablePrice()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var config = new ShopVariantConfiguration([new(first, "型号", "A", 0, Required: true), new(second, "型号", "B", 10)], []);
        Assert.IsNull(CatalogSelectionPrice.Quote(100, config, [], DateTimeOffset.UtcNow).Price);
        Assert.IsNull(CatalogSelectionPrice.Quote(100, config, [Guid.NewGuid()], DateTimeOffset.UtcNow).Price);
        Assert.IsNull(CatalogSelectionPrice.Quote(100, config, [first, second], DateTimeOffset.UtcNow).Price);
    }

    [TestMethod]
    public void OfferUsesInclusiveStartExclusiveEndAndFixedDiscountCannotMakeNegativePrice()
    {
        var now = DateTimeOffset.UtcNow;
        var config = new ShopVariantConfiguration([], [], Offer: new(false, 120, now, now.AddHours(1)));
        Assert.AreEqual(100m, CatalogSelectionPrice.Quote(100, config, [], now.AddTicks(-1)).Price);
        Assert.AreEqual(0m, CatalogSelectionPrice.Quote(100, config, [], now).Price);
        Assert.AreEqual(100m, CatalogSelectionPrice.Quote(100, config, [], now.AddHours(1)).Price);
    }
}
