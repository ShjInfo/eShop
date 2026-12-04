using System.Text;
using System.Text.Json.Nodes;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    internal Task<OrderAfterSaleView> GetOrderAfterSaleAsync(int shop, Guid order, OrderAfterSaleRole role, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.OrderAfterSaleView,
            ct, OrderAfterSale.ViewPath(shop,order,role), shopOperation:true);

    public Task<ServiceFulfillmentOrder> GetServiceFulfillmentAsync(int shop, Guid order, bool worker, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.ServiceFulfillmentOrder,
            ct, ServiceFulfillment.ViewPath(shop, order, worker), shopOperation: true);

    public Task<ServiceBoardingPickup> GetBoardingPickupAsync(int shop, Guid order, Guid transfer, bool confirm, CancellationToken ct) =>
        SendAsync(confirm ? HttpMethod.Post : HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.ServiceBoardingPickup,
            ct, ServiceFulfillment.BoardingPickupPath(shop, order, transfer), shopOperation: true);

    internal async Task SendServiceFulfillmentAsync(HttpMethod method, string path, JsonObject payload, CancellationToken ct) =>
        await SendAsync<string>(method, "", new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
            null, ct, path, shopOperation: true, readDownload: (response, token) => response.Content.ReadAsStringAsync(token));

    internal Task<(string Name, byte[] Bytes)> DownloadServiceFulfillmentAsync(string path, CancellationToken ct) =>
        SendAsync<(string Name, byte[] Bytes)>(HttpMethod.Get, "", null, null, ct, path, shopOperation: true,
            readDownload: async (response, token) => (response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "履约凭据",
                await response.Content.ReadAsByteArrayAsync(token)));
}
