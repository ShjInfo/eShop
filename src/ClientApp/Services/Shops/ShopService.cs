using eShop.ClientApp.Helpers;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.RequestProvider;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services.Shops;

public sealed class ShopService(ISettingsService settingsService, IRequestProvider requestProvider, IShopContext shopContext = null) : IShopService
{
    public async Task<ShopConnectionInfo> GetCurrentShopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The endpoint is persisted only after the Settings page is saved. Keep the
        // shop-management page usable on a fresh Windows install by using the same
        // local gateway default as SettingsViewModel.
        var gatewayEndpoint = settingsService.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(gatewayEndpoint))
        {
            gatewayEndpoint = LocalBackendEndpoints.Gateway;
        }

        if (shopContext?.CurrentShopId is int shopId)
        {
            var shopUri = UriHelper.CombineUri(gatewayEndpoint, $"platform-admin-api/api/hosted-shops/{shopId}/api/shop");
            var token = (await settingsService.GetUserTokenAsync())?.AccessToken ?? string.Empty;
            cancellationToken.ThrowIfCancellationRequested();
            return await requestProvider.GetAsync<ShopConnectionInfo>(shopUri, token);
        }

        return await GetDirectShopAsync(cancellationToken);
    }

    public Task<ShopConnectionInfo> GetDirectShopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var endpoint = settingsService.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(endpoint)) endpoint = LocalBackendEndpoints.Gateway;
        return requestProvider.GetAsync<ShopConnectionInfo>(UriHelper.CombineUri(endpoint, "api/shop"));
    }

    public async Task<IReadOnlyList<ShopCategoryOption>> GetShopCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(endpoint)) endpoint = LocalBackendEndpoints.Gateway;
        return await requestProvider.GetAsync<List<ShopCategoryOption>>(UriHelper.CombineUri(endpoint, "api/shop/categories"));
    }

    public async Task UpdateCurrentShopAsync(string name, long? shopCategoryId, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(endpoint)) endpoint = LocalBackendEndpoints.Gateway;
        await requestProvider.PutAsync<ShopUpdateRequest>(UriHelper.CombineUri(endpoint, "api/shop"), new ShopUpdateRequest { Name = name, ShopCategoryId = shopCategoryId });
    }

    public async Task<PricingQuoteResult> GetPricingQuoteAsync(PricingQuoteRequest request, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(endpoint)) endpoint = LocalBackendEndpoints.Gateway;
        var token = (await settingsService.GetUserTokenAsync())?.AccessToken ?? string.Empty;
        return await requestProvider.PostAsync<PricingQuoteRequest, PricingQuoteResult>(UriHelper.CombineUri(endpoint, "api/shop/pricing/quote"), request, token);
    }

    public async Task<IReadOnlyList<FilterGroupConfiguration>> GetFilterConfigurationAsync(CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(endpoint)) endpoint = LocalBackendEndpoints.Gateway;
        return await requestProvider.GetAsync<List<FilterGroupConfiguration>>(UriHelper.CombineUri(endpoint, "api/filter-config"));
    }

    public async Task<FilterGroupConfiguration> CreateFilterGroupAsync(FilterGroupConfiguration group, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(endpoint)) endpoint = LocalBackendEndpoints.Gateway;
        return await requestProvider.PostAsync<FilterGroupConfiguration, FilterGroupConfiguration>(UriHelper.CombineUri(endpoint, "api/platform/filter-config"), group);
    }

    public async Task<FilterGroupConfiguration> UpdateFilterGroupAsync(FilterGroupConfiguration group, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(endpoint)) endpoint = LocalBackendEndpoints.Gateway;
        return await requestProvider.PutAsync(UriHelper.CombineUri(endpoint, $"api/platform/filter-config/{group.Id}"), group);
    }

    public async Task DeleteFilterGroupAsync(long id, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(endpoint)) endpoint = LocalBackendEndpoints.Gateway;
        await requestProvider.DeleteAsync(UriHelper.CombineUri(endpoint, $"api/platform/filter-config/{id}"));
    }

    public async Task<IReadOnlyList<ProductAttributeConfiguration>> GetProductAttributesAsync(Guid productKey, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase; if (string.IsNullOrWhiteSpace(endpoint)) endpoint = "http://localhost:11632";
        return await requestProvider.GetAsync<List<ProductAttributeConfiguration>>(UriHelper.CombineUri(endpoint, $"api/product-attributes/{productKey}"));
    }
    public async Task<ProductAttributeConfiguration> SaveProductAttributeAsync(ProductAttributeConfiguration attribute, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase; if (string.IsNullOrWhiteSpace(endpoint)) endpoint = "http://localhost:11632";
        return attribute.Id == 0
            ? await requestProvider.PostAsync<ProductAttributeConfiguration, ProductAttributeConfiguration>(UriHelper.CombineUri(endpoint, "api/platform/product-attributes"), attribute)
            : await requestProvider.PutAsync(UriHelper.CombineUri(endpoint, $"api/platform/product-attributes/{attribute.Id}"), attribute);
    }
    public async Task<IReadOnlyList<CheckoutAttributeConfiguration>> GetCheckoutAttributesAsync(CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase; if (string.IsNullOrWhiteSpace(endpoint)) endpoint = "http://localhost:11632";
        return await requestProvider.GetAsync<List<CheckoutAttributeConfiguration>>(UriHelper.CombineUri(endpoint, "api/checkout-attributes"));
    }
    public async Task<CheckoutAttributeConfiguration> SaveCheckoutAttributeAsync(CheckoutAttributeConfiguration attribute, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase; if (string.IsNullOrWhiteSpace(endpoint)) endpoint = "http://localhost:11632";
        return attribute.Id == 0
            ? await requestProvider.PostAsync<CheckoutAttributeConfiguration, CheckoutAttributeConfiguration>(UriHelper.CombineUri(endpoint, "api/platform/checkout-attributes"), attribute)
            : await requestProvider.PutAsync(UriHelper.CombineUri(endpoint, $"api/platform/checkout-attributes/{attribute.Id}"), attribute);
    }
    public async Task<IReadOnlyList<ProductCombinationConfiguration>> GetProductCombinationsAsync(Guid productKey, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase; if (string.IsNullOrWhiteSpace(endpoint)) endpoint = "http://localhost:11632";
        return await requestProvider.GetAsync<List<ProductCombinationConfiguration>>(UriHelper.CombineUri(endpoint, $"api/platform/product-combinations/{productKey}"));
    }
    public async Task<ProductCombinationConfiguration> SaveProductCombinationAsync(ProductCombinationConfiguration combination, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase; if (string.IsNullOrWhiteSpace(endpoint)) endpoint = "http://localhost:11632";
        return combination.Id == 0
            ? await requestProvider.PostAsync<ProductCombinationConfiguration, ProductCombinationConfiguration>(UriHelper.CombineUri(endpoint, "api/platform/product-combinations"), combination)
            : await requestProvider.PutAsync(UriHelper.CombineUri(endpoint, $"api/platform/product-combinations/{combination.Id}"), combination);
    }
    public async Task DeleteProductCombinationAsync(long id, CancellationToken cancellationToken = default)
    {
        var endpoint = settingsService.GatewayCatalogEndpointBase; if (string.IsNullOrWhiteSpace(endpoint)) endpoint = "http://localhost:11632";
        await requestProvider.DeleteAsync(UriHelper.CombineUri(endpoint, $"api/platform/product-combinations/{id}"));
    }
}
