using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services.Shops;

public interface IShopService
{
    Task<ShopConnectionInfo> GetCurrentShopAsync(CancellationToken cancellationToken = default);
    Task<ShopConnectionInfo> GetDirectShopAsync(CancellationToken cancellationToken = default)
        => GetCurrentShopAsync(cancellationToken);
    Task<IReadOnlyList<ShopCategoryOption>> GetShopCategoriesAsync(CancellationToken cancellationToken = default);
    Task UpdateCurrentShopAsync(string name, long? shopCategoryId, CancellationToken cancellationToken = default);
    Task<PricingQuoteResult> GetPricingQuoteAsync(PricingQuoteRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FilterGroupConfiguration>> GetFilterConfigurationAsync(CancellationToken cancellationToken = default);
    Task<FilterGroupConfiguration> CreateFilterGroupAsync(FilterGroupConfiguration group, CancellationToken cancellationToken = default);
    Task<FilterGroupConfiguration> UpdateFilterGroupAsync(FilterGroupConfiguration group, CancellationToken cancellationToken = default);
    Task DeleteFilterGroupAsync(long id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProductAttributeConfiguration>> GetProductAttributesAsync(Guid productKey, CancellationToken cancellationToken = default);
    Task<ProductAttributeConfiguration> SaveProductAttributeAsync(ProductAttributeConfiguration attribute, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CheckoutAttributeConfiguration>> GetCheckoutAttributesAsync(CancellationToken cancellationToken = default);
    Task<CheckoutAttributeConfiguration> SaveCheckoutAttributeAsync(CheckoutAttributeConfiguration attribute, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProductCombinationConfiguration>> GetProductCombinationsAsync(Guid productKey, CancellationToken cancellationToken = default);
    Task<ProductCombinationConfiguration> SaveProductCombinationAsync(ProductCombinationConfiguration combination, CancellationToken cancellationToken = default);
    Task DeleteProductCombinationAsync(long id, CancellationToken cancellationToken = default);
}
