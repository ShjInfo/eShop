namespace eShop.ClientApp.Services.Shops;
public sealed record ShopInstallationFile(string FileName,byte[] Content);
public interface IShopInstallationService
{
    Task<CachedCommonInstallation> DownloadCommonInstallationAsync(CancellationToken ct);
    Task<ShopInstallationFile> DownloadInstallationConfigurationAsync(Guid applicationId,CancellationToken ct);
}
