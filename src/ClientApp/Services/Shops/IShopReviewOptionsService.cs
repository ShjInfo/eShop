using eShop.ClientApp.Models.Shops;
namespace eShop.ClientApp.Services.Shops;
public sealed record ShopReviewOptions(List<ApplicationCategoryOption> Categories,List<ApplicationCategoryOption> Storages);
public interface IShopReviewOptionsService
{
    Task<ShopReviewOptions> GetShopReviewOptionsAsync(CancellationToken ct);
}
