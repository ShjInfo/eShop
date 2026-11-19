using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Catalog;

namespace ClientApp.UnitTests;

[TestClass]
public class ProductShareLinksTests
{
    [TestMethod]
    public void PreviewCardsAndBrowserUseSameFixtureAndCannotLinkToRealProductIds()
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var fixture = eShop.ProductDisplay.CatalogPreviewData.Create(day);
        var cards = CatalogPreviewItems.Create(day);
        foreach (var card in cards)
        {
            var expected = fixture.Single(item => item.Id == card.Id);
            card.RefreshPromotion(DateTimeOffset.UtcNow);
            var display = eShop.ProductDisplay.ProductDisplayPresenter.Present(expected.Display, DateTimeOffset.UtcNow);
            Assert.AreEqual(expected.Name, card.Name);
            Assert.AreEqual(expected.ImageName, card.PictureUri);
            Assert.AreEqual(expected.Description, card.Description);
            Assert.AreEqual(display.Price, card.DisplayPrice);
            Assert.AreEqual(display.PriceCaption, card.PriceCaption);
            Assert.AreEqual(display.RatingStars, card.RatingStars);
            CollectionAssert.AreEqual(display.Badges.Select(tag => tag.Label).ToArray(), card.BenefitTags.Select(tag => tag.Label).ToArray());
            Assert.AreEqual($"http://localhost:11632/platform-admin-api/share/preview/{day:yyyy-MM-dd}/products/{card.Id}", ProductShareLinks.Create("http://localhost:11632", card));
        }
    }

    [TestMethod]
    public void ProductLinksKeepShopAndBundleIdentitiesDistinct()
    {
        var item = new CatalogItem { Id = 7 };
        Assert.AreEqual("https://gateway.test/platform-admin-api/share/catalog/products/7", ProductShareLinks.Create("https://gateway.test/", item));
        item.ShopId = 21;
        Assert.AreEqual("https://gateway.test/platform-admin-api/share/shops/21/products/7", ProductShareLinks.Create("https://gateway.test", item));
        item.Bundle = new(99, "组合", 10, 1, []);
        Assert.AreEqual("http://localhost:11632/platform-admin-api/share/shops/21/bundles/99", ProductShareLinks.Create("http://localhost:11632", item));
    }

    [TestMethod]
    public void InvalidSourcesAndMissingIdentifiersDoNotProduceMisleadingLinks()
    {
        var item = new CatalogItem { Id = 7 };
        Assert.Throws<InvalidOperationException>(() => ProductShareLinks.Create("https://user:secret@gateway.test", item));
        Assert.Throws<InvalidOperationException>(() => ProductShareLinks.Create("javascript:bad", item));
        item.Id = 0;
        Assert.Throws<InvalidOperationException>(() => ProductShareLinks.Create("https://gateway.test", item));
    }
}
