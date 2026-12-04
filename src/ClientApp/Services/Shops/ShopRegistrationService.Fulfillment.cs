using System.Text;
using System.Text.Json.Nodes;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    public Task<ServiceFulfillmentOrder> GetServiceFulfillmentAsync(int shop, Guid order, bool worker, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/fulfillment", null, EShopJsonSerializerContext.Default.ServiceFulfillmentOrder,
            ct, ServiceFulfillment.Root(shop, order, worker), shopOperation: true);

    internal async Task SendServiceFulfillmentAsync(string path, JsonObject payload, CancellationToken ct) =>
        await SendAsync<string>(HttpMethod.Post, "", new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
            null, ct, path, shopOperation: true, readDownload: (response, token) => response.Content.ReadAsStringAsync(token));

    internal Task<(string Name, byte[] Bytes)> DownloadServiceFulfillmentAsync(string path, CancellationToken ct) =>
        SendAsync<(string Name, byte[] Bytes)>(HttpMethod.Get, "", null, null, ct, path, shopOperation: true,
            readDownload: async (response, token) => (response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "履约凭据",
                await response.Content.ReadAsByteArrayAsync(token)));
}
