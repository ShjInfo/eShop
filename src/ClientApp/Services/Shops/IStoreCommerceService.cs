using eShop.StoreCommerce;
namespace eShop.ClientApp.Services.Shops;
public interface IStoreCommerceService
{
    Task<StorePointsAccount> GetStorePointsAsync(int shopId,CancellationToken ct)=>Task.FromResult(new StorePointsAccount(false,0));
    Task<StorePickupEntry> ValidatePickupEntryAsync(int shop,StorePickupEntry request,CancellationToken ct)
        => throw new NotSupportedException();
    Task<StorePickupEntry> RotatePickupEntryAsync(int shop,CancellationToken ct)
        => throw new NotSupportedException();
    Task<StorePickupProduct> FindPickupProductAsync(int shop,StorePickupBarcode request,CancellationToken ct)
        => throw new NotSupportedException();
    Task<StoreOrder> CancelPaidPickupAsync(int shop,Guid id,CancellationToken ct)
        => throw new NotSupportedException();
    Task<List<ShopDirectoryEntry>> GetCheckoutStoresAsync(CancellationToken ct);
    Task<StoreCart> GetStoreCartAsync(int shopId,CancellationToken ct);
    Task<StoreCart> ChangeStoreCartAsync(int shopId,StoreCartChange change,CancellationToken ct);
    Task<StoreBundleOption[]> GetStoreBundleOptionsAsync(int shopId,CancellationToken ct);
    Task<Guid> CreateTaskInviteAsync(int shopId,CancellationToken ct) =>
        Task.FromException<Guid>(new NotSupportedException("当前店铺未开放邀请。"));
    Task<bool> BindTaskInviteAsync(int shopId,Guid code,CancellationToken ct) =>
        Task.FromException<bool>(new NotSupportedException("当前店铺未开放邀请。"));
    Task<StoreTaskStatus[]> GetTasksAsync(int shopId,bool signIn,CancellationToken ct) =>
        Task.FromException<StoreTaskStatus[]>(new NotSupportedException("当前店铺未开放任务。"));
    Task<StoreTaskCoupon[]> GetTaskWalletAsync(int shopId,CancellationToken ct) =>
        Task.FromException<StoreTaskCoupon[]>(new NotSupportedException("当前店铺未开放任务券包。"));
    Task<decimal> QuoteTaskCouponAsync(int shopId,StoreTaskCouponQuote quote,CancellationToken ct) =>
        Task.FromException<decimal>(new NotSupportedException("当前店铺未开放任务券。"));
    Task<StoreCouponGrant[]> GetClaimedCouponsAsync(int shopId,CancellationToken ct) =>
        Task.FromException<StoreCouponGrant[]>(new NotSupportedException("当前店铺不支持查询活动券。"));
    Task<StoreCouponGrant[]> GetCouponWalletAsync(int shopId,CancellationToken ct) => GetClaimedCouponsAsync(shopId,ct);
    Task<StoreCouponGrant> ClaimStoreCouponAsync(int shopId,StoreCouponClaim claim,CancellationToken ct) =>
        Task.FromException<StoreCouponGrant>(new NotSupportedException("当前店铺不支持领取活动券。"));
    Task<StoreCart> ChangeStoreCouponAsync(int shopId,StoreCouponChange change,CancellationToken ct);
    Task<StoreOrder> SubmitStoreOrderAsync(int shopId,StoreCheckoutRequest request,CancellationToken ct);
    Task<StoreOrder> ResumeStorePaymentAsync(int shopId,Guid requestId,CancellationToken ct);
    Task<List<StoreOrder>> GetStoreOrdersAsync(int shopId,CancellationToken ct);
    Task<StoreOrder> CancelStoreOrderAsync(int shopId,Guid requestId,CancellationToken ct);
}
