using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services.Shops;

public interface IPlatformActivityService
{
    Task<PlatformActivityPage> GetActivitiesAsync(int page,int pageSize,CancellationToken ct);
}
