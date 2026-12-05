#nullable enable
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using eShop.Chat;
using eShop.LocalCommerce;

namespace eShop.ClientApp.Services.Shops;

internal interface ILocalListingService
{
    Task<LocalListing[]> ListLocalListingsAsync(string region, string category, int page, CancellationToken ct);
    Task<LocalListing?> PublicLocalListingAsync(Guid id, CancellationToken ct);
    Task<LocalListing[]> MyLocalListingsAsync(int page, CancellationToken ct);
    Task<LocalListing> PublishLocalListingAsync(LocalListingInput input, CancellationToken ct);
    Task WithdrawLocalListingAsync(Guid id, CancellationToken ct);
    Task<ContactEntry> ContactLocalListingAsync(Guid id, CancellationToken ct);
}

public sealed partial class ShopRegistrationService : ILocalListingService
{
    private const string LocalListingsRoot = "api/local-listings";

    internal async Task<bool> LocalListingsAvailableAsync(CancellationToken ct)
    {
        using var response = await client.GetAsync(PublicUrl($"{LocalListingsRoot}/availability"), ct);
        return response.IsSuccessStatusCode;
    }

    async Task<LocalListing[]> ILocalListingService.ListLocalListingsAsync(string region, string category, int page, CancellationToken ct) =>
        await ReadLocalListingAsync($"?region={Uri.EscapeDataString(region)}&category={Uri.EscapeDataString(category)}&page={page}",
            EShopJsonSerializerContext.Default.LocalListingArray, ct) ?? [];

    Task<LocalListing?> ILocalListingService.PublicLocalListingAsync(Guid id, CancellationToken ct) =>
        ReadLocalListingAsync($"/{id:D}", EShopJsonSerializerContext.Default.LocalListing, ct);

    Task<LocalListing[]> ILocalListingService.MyLocalListingsAsync(int page, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, $"/mine?page={page}", null, EShopJsonSerializerContext.Default.LocalListingArray, ct, LocalListingsRoot);

    Task<LocalListing> ILocalListingService.PublishLocalListingAsync(LocalListingInput input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "", JsonContent.Create(input, EShopJsonSerializerContext.Default.LocalListingInput),
            EShopJsonSerializerContext.Default.LocalListing, ct, LocalListingsRoot);

    async Task ILocalListingService.WithdrawLocalListingAsync(Guid id, CancellationToken ct) =>
        await SendAsync(HttpMethod.Post, $"/{id:D}/withdraw", null, EShopJsonSerializerContext.Default.Boolean, ct, LocalListingsRoot);

    Task<ContactEntry> ILocalListingService.ContactLocalListingAsync(Guid id, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/{id:D}/contact", null, EShopJsonSerializerContext.Default.ContactEntry, ct, LocalListingsRoot);

    private async Task<T?> ReadLocalListingAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken ct) where T : class
    {
        using var response = await client.GetAsync(PublicUrl(LocalListingsRoot + path), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(type, ct);
    }
}
