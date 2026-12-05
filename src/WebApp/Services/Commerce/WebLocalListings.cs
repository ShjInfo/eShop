using eShop.Chat;
using eShop.LocalCommerce;
using eShop.WebApp.Services.Workspace;
using System.Net;

namespace eShop.WebApp.Services.Commerce;

public sealed partial class WebStoreClient
{
    private const string ListingsRoot = "api/local-listings";

    public Task<LocalListing[]?> LocalListingsAsync(string region, string category, int page, CancellationToken ct) =>
        WebPublicCards.ReadAsync<LocalListing[]>(clients,
            $"{ListingsRoot}?region={Uri.EscapeDataString(region)}&category={Uri.EscapeDataString(category)}&page={page}", ct);

    public Task<LocalListing?> PublicLocalListingAsync(Guid id, CancellationToken ct) =>
        WebPublicCards.ReadAsync<LocalListing>(clients, $"{ListingsRoot}/{id:D}", ct);

    public Task<LocalListing[]> MyLocalListingsAsync(int page) =>
        ReadAsync<LocalListing[]>($"{ListingsRoot}/mine?page={page}");

    public Task<LocalListing> PublishLocalListingAsync(LocalListingInput input) =>
        WriteAsync<LocalListing>(HttpMethod.Post, ListingsRoot, input);

    public async Task WithdrawLocalListingAsync(Guid id)
    {
        using var request = await RequestAsync(HttpMethod.Post, $"{ListingsRoot}/{id:D}/withdraw");
        using var response = await clients.CreateClient("WebCommerce").SendAsync(request, accessor.HttpContext!.RequestAborted);
        if (response.StatusCode != HttpStatusCode.NoContent)
            throw await ErrorAsync(response, accessor.HttpContext.RequestAborted);
    }

    public Task<ContactEntry> ContactLocalListingAsync(Guid id) =>
        WriteAsync<ContactEntry>(HttpMethod.Post, $"{ListingsRoot}/{id:D}/contact", null);
}
