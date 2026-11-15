namespace eShop.ClientApp.Services.Settings;

internal static class LocalBackendEndpoints
{
    public static string Identity => $"https://{IdentityHost}:5243";
    public static string Gateway => $"http://{HttpHost}:11632";
    public static string Basket => $"http://{HttpHost}:5221";

    private static string IdentityHost => UseAndroidUsbLoopback ? "localhost" : PlatformHost;
    private static string HttpHost => UseAndroidUsbLoopback ? "127.0.0.1" : PlatformHost;
    private static string PlatformHost => DeviceInfo.Platform == DevicePlatform.Android ? "10.0.2.2" : "localhost";

    private static bool UseAndroidUsbLoopback =>
#if ANDROID && DEBUG
        DeviceInfo.Current.DeviceType == DeviceType.Physical;
#else
        false;
#endif
}
