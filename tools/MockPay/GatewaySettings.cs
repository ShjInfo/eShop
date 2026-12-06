using System.Net;

namespace MockPay;

internal sealed record GatewaySettings(Uri BaseUrl, Uri CallbackOrigin, IPAddress BindAddress, int RetryCount,bool RequireSignedRefunds,
    IReadOnlyDictionary<long, string> Secrets)
{
    internal static GatewaySettings Read(IConfiguration config)
    {
        var baseUrl = ReadOrigin(config["MockPay:BaseUrl"] ?? "http://127.0.0.1:5680");
        var callbackOrigin = ReadOrigin(config["MockPay:CallbackOrigin"]);
        var bindAddress = config["MockPay:BindAddress"] is { Length: > 0 } bind
            ? IPAddress.Parse(bind)
            : baseUrl.Host == "localhost" ? IPAddress.Loopback : IPAddress.Parse(baseUrl.Host);
        var retryCount = config.GetValue("MockPay:RetryCount", 3);
        var secrets = config.GetSection("MockPay:Shops").GetChildren().ToDictionary(
            shop => long.TryParse(shop.Key, out var id) && id > 0 ? id : throw new InvalidOperationException("Invalid shop ID."),
            shop => shop.Value is { Length: >= 32 } secret ? secret : throw new InvalidOperationException("Shop secret too short."));
        if (secrets.Count == 0 && config["MockPay:Secret"] is { Length: >= 32 } secret)
            secrets.Add(config.GetValue("MockPay:ShopId", 1L), secret);
        if (secrets.Count == 0 || secrets.Keys.Any(id => id <= 0) || retryCount is < 0 or > 3 || baseUrl.Port == callbackOrigin.Port)
            throw new InvalidOperationException("Configure a shop secret, a distinct callback port and 0–3 retries.");
        return new(baseUrl, callbackOrigin, bindAddress, retryCount, config.GetValue<bool>("MockPay:RequireSignedRefunds"), secrets);
    }

    private static Uri ReadOrigin(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var origin) || origin.Scheme != "http" ||
            origin.Host is not ("localhost" or "127.0.0.1") || origin.AbsolutePath != "/" ||
            origin.UserInfo.Length != 0 || origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new InvalidOperationException("MockPay URLs must be HTTP loopback origins.");
        return origin;
    }
}
