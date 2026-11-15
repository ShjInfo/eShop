namespace eShop.ClientApp.Services.Shops;

public interface IHostedShopService
{
    Task CheckHostedShopAsync(int shopId,CancellationToken ct);
}
