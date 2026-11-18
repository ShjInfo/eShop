using System.Reflection;

namespace eShop.ClientApp.Services.Settings;

internal static class LocalBackendEndpoints
{
    private static readonly string PublishedIdentity = ReadBuildEndpoint("EshopIdentityBase");
    private static readonly string PublishedGateway = ReadBuildEndpoint("EshopApiBase");
    private static readonly string PublishedBasket = ReadBuildEndpoint("EshopBasketBase");

    public static string Identity => PublishedIdentity ?? $"https://{PlatformHost}:5243";
    public static string Gateway => PublishedGateway ?? $"http://{PlatformHost}:11632";
    public static string Basket => PublishedBasket ?? $"http://{PlatformHost}:5221";

    public static string ResolveSavedDefault(string saved, string fallback) =>
        UseAndroidDeviceLoopback &&
        saved.Equals(fallback.Replace("localhost", "10.0.2.2", StringComparison.Ordinal), StringComparison.Ordinal)
            ? fallback
            : saved;

    private static string ReadBuildEndpoint(string key)
    {
        var value = typeof(LocalBackendEndpoints).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == key)?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string PlatformHost =>
        DeviceInfo.Platform == DevicePlatform.Android && DeviceInfo.Current.DeviceType == DeviceType.Virtual
            ? "10.0.2.2"
            : "localhost";

    private static bool UseAndroidDeviceLoopback =>
        DeviceInfo.Platform == DevicePlatform.Android && DeviceInfo.Current.DeviceType != DeviceType.Virtual;
}
