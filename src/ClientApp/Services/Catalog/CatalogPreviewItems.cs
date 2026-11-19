using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Shops;
using eShop.ProductDisplay;

namespace eShop.ClientApp.Services.Catalog;

internal static class CatalogPreviewItems
{
    internal static CatalogItem[] Create(DateOnly day) => CatalogPreviewData.Create(day).Select(product =>
    {
        var display = product.Display;
        return new CatalogItem
        {
            Id = product.Id, Name = product.Name, Description = product.Description,
            PictureUri = product.ImageName, Price = display.Price, PreviewDay = day,
            HasBundleOffer = display.HasBundle, HasPurchaseLottery = display.HasLottery,
            AverageRating = display.AverageRating, TrialMode = Enum.Parse<TrialPurchaseMode>(display.TrialMode),
            Variants = new(display.HasPriceOptions ? [new(Guid.Empty, "规格", "加大款", 20)] : [], [],
                display.Tiers?.Select(tier => new ShopQuantityPrice(tier.MinimumQuantity, tier.UnitPrice)).ToArray(),
                display.Offer is { } offer ? new(offer.IsPercentage, offer.Discount, offer.StartsAt, offer.EndsAt) : null,
                display.AllowsCoupons, AllowsRatings: display.AllowsRatings),
            Bundle = product.Components.Length == 0 ? null : new(product.Id, product.Name, display.Price, 10,
                product.Components.Select(part => new eShop.StoreCommerce.StoreBundleComponent(part.ProductId, part.Name, part.Quantity)).ToArray())
        };
    }).ToArray();
}
