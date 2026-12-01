using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services.Shops;

public interface IShopManagementService
{
    Task<List<ShopDistrictOption>> GetShopDistrictOptionsAsync(CancellationToken ct)=>Task.FromResult(new List<ShopDistrictOption>());
    Task<List<ManagedShop>> GetManagedShopsAsync(CancellationToken ct);
    Task<ManagedShop> GetManagedShopAsync(int id, CancellationToken ct);
    Task<ManagedShop> ChangeShopStatusAsync(int id, ChangeShopStatusRequest request, CancellationToken ct);
}
