using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services.Shops;

public interface IShopRegistrationService
{
    Task<List<PlatformShopSummary>> GetShopsAsync(CancellationToken cancellationToken);
    Task<PlatformShopSummary> RegisterAsync(RegisterShopRequest request, CancellationToken cancellationToken);
    Task<PlatformShopSummary> GetShopAsync(int id, CancellationToken cancellationToken);
    Task<ShopProvisioningStart> ProvisionAsync(int id, CancellationToken cancellationToken);
}
