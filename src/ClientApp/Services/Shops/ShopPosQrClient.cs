namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    internal Task<byte[]> DownloadPosQrAsync(ShopOperationsTarget shop, long id, CancellationToken ct) =>
        SendAsync<byte[]>(HttpMethod.Get, $"/pos/payment-qrs/{id}/image", null, null, ct,
            shop.Direct ? "api/shop" : $"api/hosted-shops/{shop.Id}/api/shop", shop.Direct, shopOperation: true,
            readDownload: (response, token) => response.Content.ReadAsByteArrayAsync(token));
}
