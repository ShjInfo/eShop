using eShop.CurrencyDisplay;
namespace eShop.ClientApp.Services.Shops;

public interface ICurrencySettingsService
{
    Task<CurrencyDisplayConfiguration> GetCurrencyDisplayAsync(CancellationToken ct);
    Task<CurrencyDisplayConfiguration> SaveCurrencyDisplayAsync(SaveCurrencyDisplay request,CancellationToken ct);
    Task<ShopCurrencyDisplay> GetShopCurrencyDisplayAsync(int shopId,CancellationToken ct);
    Task<ShopCurrencyDisplay> SetShopCurrencyDisplayAsync(int shopId,string code,CancellationToken ct);
    Task<ShopCurrencyDisplay> ResetShopCurrencyDisplayAsync(int shopId,CancellationToken ct);
    Task<LatestCurrencyRates> FetchLatestCurrencyRatesAsync(string[] codes,CancellationToken ct)=>throw new NotSupportedException();
}
