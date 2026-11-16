#nullable enable
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace eShop.ClientApp.Services.Shops;

internal sealed record ShopContactSettings(string? Phone, string? WeChatId, byte[]? Qr,
    bool ShowPhone, bool ShowWechat, Guid? Revision = null);
internal sealed record ShopContactReview(Guid Revision, bool Approved);
internal sealed record ShopContactSubmission(Guid Revision);

[JsonSerializable(typeof(ShopContactSettings))]
[JsonSerializable(typeof(ShopContactReview))]
[JsonSerializable(typeof(ShopContactSubmission))]
internal partial class ShopContactJson : JsonSerializerContext;

public sealed partial class ShopRegistrationService
{
    private static string ContactPath(int id, bool review = false) =>
        $"api/{(review ? "platform/" : "")}shops/{id}/contact";

    internal Task RecordContactAsync(int id, string action) =>
        SendAsync(HttpMethod.Post, $"/actions/{action}", null, ShopContactJson.Default.ShopContactSubmission,
            CancellationToken.None, ContactPath(id));

    internal Task<byte[]> FetchContactQrAsync(int id) =>
        SendAsync<byte[]>(HttpMethod.Get, "/qr", null, null!, CancellationToken.None, ContactPath(id),
            readDownload: (response, ct) => response.Content.ReadAsByteArrayAsync(ct));

    internal Task<ShopContactSettings> LoadContactSettingsAsync(int id, bool review) =>
        SendAsync(HttpMethod.Get, review ? "" : "/settings", null, ShopContactJson.Default.ShopContactSettings,
            CancellationToken.None, ContactPath(id, review));

    internal Task SubmitContactSettingsAsync(int id, ShopContactSettings value) =>
        SendAsync(HttpMethod.Put, "/settings", JsonContent.Create(value, ShopContactJson.Default.ShopContactSettings),
            ShopContactJson.Default.ShopContactSubmission, CancellationToken.None, ContactPath(id));

    internal Task ReviewContactSettingsAsync(int id, ShopContactReview value) =>
        SendAsync(HttpMethod.Post, "/review", JsonContent.Create(value, ShopContactJson.Default.ShopContactReview),
            ShopContactJson.Default.ShopContactSubmission, CancellationToken.None, ContactPath(id, true));
}
