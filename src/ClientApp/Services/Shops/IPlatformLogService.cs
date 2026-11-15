using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services.Shops;

public interface IPlatformLogService
{
    Task<PlatformLogPage> GetLogsAsync(int page,int pageSize,CancellationToken ct);
}
