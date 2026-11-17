using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace eShop.ClientApp.Services.Shops;

public sealed record StorefrontProduct(int Id, string Name, decimal Price)
{
    public string Display => $"{Name}  {Price:0.00}";
}

public sealed record StorefrontView(Guid Revision, Guid? LogoKey, Guid? CoverKey, string? Announcement,
    string? ThemeColor, StorefrontProduct[] Featured, bool Hidden = false, string? ModerationReason = null);

internal sealed record StorefrontSave(Guid Revision, string? Announcement, string? ThemeColor, int[] FeaturedProductIds,
    Guid? LogoKey, Guid? CoverKey, byte[]? LogoUpload, byte[]? CoverUpload);
internal sealed record StorefrontModeration(Guid Revision, bool Hidden, string Reason);

public sealed partial class ShopRegistrationService
{
    internal Task<StorefrontView> ReadStorefrontAsync(int shop, bool edit, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, edit ? "/edit" : "", null, StorefrontJsonContext.Default.StorefrontView,
            ct, $"api/hosted-shops/{shop}/storefront", shopOperation: true);

    internal Task<StorefrontView> SaveStorefrontAsync(int shop, StorefrontSave input, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, "/edit", JsonContent.Create(input, StorefrontJsonContext.Default.StorefrontSave),
            StorefrontJsonContext.Default.StorefrontView, ct, $"api/hosted-shops/{shop}/storefront", shopOperation: true);

    internal string StorefrontImageUrl(int shop, Guid key) =>
        PublicUrl($"api/hosted-shops/{shop}/storefront/images/{key:D}");

    internal Task<byte[]> ReadStorefrontImageAsync(int shop, Guid key, CancellationToken ct) =>
        SendAsync<byte[]>(HttpMethod.Get, $"/edit/images/{key:D}", null, null, ct,
            $"api/hosted-shops/{shop}/storefront", shopOperation: true,
            readDownload: (response, token) => response.Content.ReadAsByteArrayAsync(token));

    internal Task<StorefrontView> ReadStorefrontModerationAsync(int shop, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "", null, StorefrontJsonContext.Default.StorefrontView, ct,
            $"api/platform/shop-management/{shop}/storefront", shopOperation: true);

    internal Task<StorefrontView> ModerateStorefrontAsync(int shop, StorefrontModeration input, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, "", JsonContent.Create(input, StorefrontJsonContext.Default.StorefrontModeration),
            StorefrontJsonContext.Default.StorefrontView, ct, $"api/platform/shop-management/{shop}/storefront", shopOperation: true);

    internal Task<byte[]> ReadModerationImageAsync(int shop, Guid key, CancellationToken ct) =>
        SendAsync<byte[]>(HttpMethod.Get, $"/images/{key:D}", null, null, ct,
            $"api/platform/shop-management/{shop}/storefront", shopOperation: true,
            readDownload: (response, token) => response.Content.ReadAsByteArrayAsync(token));
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(StorefrontView))]
[JsonSerializable(typeof(StorefrontSave))]
[JsonSerializable(typeof(StorefrontModeration))]
internal partial class StorefrontJsonContext : JsonSerializerContext;
