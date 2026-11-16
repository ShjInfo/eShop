namespace eShop.ClientApp.Services.Settings;

internal static class LocalBackendEndpoints
{
    public static string Identity => $"https://{PlatformHost}:5243";
    public static string Gateway => $"http://{PlatformHost}:11632";
    public static string Basket => $"http://{PlatformHost}:5221";

    public static string ResolveSavedDefault(string saved, string fallback) =>
        UseAndroidDeviceLoopback &&
        saved.Equals(fallback.Replace("localhost", "10.0.2.2", StringComparison.Ordinal), StringComparison.Ordinal)
            ? fallback
            : saved;

    private static string PlatformHost =>
        DeviceInfo.Platform == DevicePlatform.Android && DeviceInfo.Current.DeviceType == DeviceType.Virtual
            ? "10.0.2.2"
            : "localhost";

    private static bool UseAndroidDeviceLoopback =>
        DeviceInfo.Platform == DevicePlatform.Android && DeviceInfo.Current.DeviceType != DeviceType.Virtual;
}
