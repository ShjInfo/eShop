using eShop.StoreCommerce;
namespace eShop.ClientApp.Services.Shops;
public interface IStoreCommerceService
{
    Task<List<ShopDirectoryEntry>> GetCheckoutStoresAsync(CancellationToken ct);
    Task<StoreCart> GetStoreCartAsync(int shopId,CancellationToken ct);
    Task<StoreCart> ChangeStoreCartAsync(int shopId,StoreCartChange change,CancellationToken ct);
    Task<StoreBundleOption[]> GetStoreBundleOptionsAsync(int shopId,CancellationToken ct);
    Task<StoreCouponGrant[]> GetClaimedCouponsAsync(int shopId,CancellationToken ct) =>
        Task.FromException<StoreCouponGrant[]>(new NotSupportedException("当前店铺不支持查询活动券。"));
    Task<StoreCouponGrant> ClaimStoreCouponAsync(int shopId,StoreCouponClaim claim,CancellationToken ct) =>
        Task.FromException<StoreCouponGrant>(new NotSupportedException("当前店铺不支持领取活动券。"));
    Task<StoreCart> ChangeStoreCouponAsync(int shopId,StoreCouponChange change,CancellationToken ct);
    Task<StoreOrder> SubmitStoreOrderAsync(int shopId,StoreCheckoutRequest request,CancellationToken ct);
    Task<List<StoreOrder>> GetStoreOrdersAsync(int shopId,CancellationToken ct);
    Task<StoreOrder> CancelStoreOrderAsync(int shopId,Guid requestId,CancellationToken ct);
}
