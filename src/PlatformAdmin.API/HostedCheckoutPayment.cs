using System.Net.Http.Json;
using System.Text.Json;
using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

internal static class HostedCheckoutPayment
{
    internal const string ConfigurationKey = "Payments:Gateway:BaseUrl";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    internal static Uri? ReadBaseUrl(IConfiguration config, IHostEnvironment environment)
    {
        var value = config[ConfigurationKey];
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.AbsolutePath != "/" ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0 ||
            (uri.Scheme != Uri.UriSchemeHttps && (uri.Scheme != Uri.UriSchemeHttp || !uri.IsLoopback)) ||
            (environment.IsProduction() && uri.IsLoopback))
            throw new InvalidOperationException($"{ConfigurationKey} must be an HTTPS origin or a development loopback HTTP origin.");
        return uri;
    }

    internal static Uri? BaseUrl(HttpContext context) => ReadBaseUrl(
        context.RequestServices.GetRequiredService<IConfiguration>(),
        context.RequestServices.GetRequiredService<IHostEnvironment>());

    internal static StoreOrder MarkPayable(StoreOrder order, Uri? baseUrl) => order with
    {
        CanResumePayment = baseUrl is not null && order.CanCancel && order.StockPaymentDeadline > DateTime.UtcNow
    };

    internal static async Task<StoreOrder> StartAsync(HostedShopCommerce shop, int shopId, StoreOrder order, Uri? baseUrl,
        ILogger logger, CancellationToken ct)
    {
        order = MarkPayable(order, baseUrl);
        if (!order.CanResumePayment) return order;

        var shopKey = await shop.GetPaymentShopKeyAsync(ct);
        try
        {
            using var response = await Client.PostAsJsonAsync(new Uri(baseUrl!, "/api/payments"), new
            {
                ShopId = shopId, ShopKey = shopKey, OrderKey = order.RequestId, Amount = order.Total,
                order.CurrencyCode, ExpiresAt = order.StockPaymentDeadline
            }, ct);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<Session>(ct);
            if (result is { PaymentId: var id, PayUrl: { IsAbsoluteUri: true } url } && id != Guid.Empty &&
                url.UserInfo.Length == 0 && url.GetLeftPart(UriPartial.Authority) == baseUrl!.GetLeftPart(UriPartial.Authority))
                return order with { PayUrl = url.AbsoluteUri };
            logger.LogWarning("Payment gateway returned an invalid session for order {OrderKey}.", order.RequestId);
        }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException or NotSupportedException)
        {
            logger.LogWarning("Payment gateway unavailable for order {OrderKey}: {ErrorType}.",
                order.RequestId, error.GetType().Name);
        }
        return order;
    }

    private sealed record Session(Guid PaymentId, Uri PayUrl);
}
