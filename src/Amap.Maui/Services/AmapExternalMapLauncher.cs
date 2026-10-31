#nullable enable

using EShop.Maui.Amap;

namespace EShop.Maui.Amap;

/// <summary>
/// 唤起系统里已安装的地图 App 去展示某个点。
///
/// 存在的理由：MAUI 官方的 <c>Location.OpenMapsAsync()</c> 在 Android 上发的是
/// <c>geo:</c> intent，由系统解析成 Google Maps；国内设备没有 GMS 时会直接失败。
/// 这里改为按厂商拼 scheme，并在未安装客户端时降级到厂商 H5 页面。
///
/// 注意：<b>默认的 Google 路径不使用本类</b>，MapView.xaml.cs 里的 OpenMapsAsync 保持原样。
/// </summary>
public static class ExternalMapLauncher
{
    private const string SourceApplication = "eShop";

    /// <summary>
    /// 高德在 Apple 平台用 iosamap:// scheme、在 Android 用 androidamap://，
    /// 两者参数名也不同。这里在编译期定下来，避免运行时反复判断。
    /// </summary>
    private static readonly bool IsApplePlatform =
#if IOS || MACCATALYST
        true;
#else
        false;
#endif

    /// <summary>
    /// 打开一个标注点。入参必须是 WGS-84 坐标，内部按当前厂商转换后再拼 URL。
    /// </summary>
    public static async Task OpenPinAsync(GeoPoint wgs84, string? title = null, string? address = null)
    {
        var name = string.IsNullOrWhiteSpace(title) ? (string.IsNullOrWhiteSpace(address) ? "目标位置" : address) : title;

        var uri = BuildUri(wgs84, name);

        try
        {
            await Launcher.Default.OpenAsync(uri).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Android 11+ 有包可见性限制：若 manifest 的 <queries> 未声明目标 App，
            // 客户端 scheme 会抛 ActivityNotFoundException。此时降级到 H5，保证功能不断。
            await Launcher.Default
                .OpenAsync(BuildWebFallbackUri(wgs84, name))
                .ConfigureAwait(false);
        }
    }

    private static Uri BuildUri(GeoPoint wgs84, string name)
    {
        var encodedName = Uri.EscapeDataString(name);

        return BuildAmapUri(wgs84, encodedName);
    }

    private static Uri BuildAmapUri(GeoPoint wgs84, string encodedName)
    {
        var scheme = IsApplePlatform ? "iosamap" : "androidamap";
        var gcj = CoordinateConverter.FromWgs84(wgs84.Latitude, wgs84.Longitude, CoordinateSystem.Gcj02);

        return new Uri(
            $"{scheme}://viewMap?sourceApplication={SourceApplication}&poiname={encodedName}&lat={gcj.Latitude.ToString("R")}&lon={gcj.Longitude.ToString("R")}&dev=0");
    }

    /// <summary>
    /// 厂商 H5 兜底页。高德 URI API 的 marker 接口无需 Key，且带 callnative=1 时
    /// 页面自身会再尝试唤起客户端，比直接跳浏览器体验好。
    /// </summary>
    private static Uri BuildWebFallbackUri(GeoPoint wgs84, string name)
    {
        var gcj = CoordinateConverter.FromWgs84(wgs84.Latitude, wgs84.Longitude, CoordinateSystem.Gcj02);
        var encodedName = Uri.EscapeDataString(name);

        // 注意高德 H5 的 position 参数顺序是「经度,纬度」，与客户端 scheme 相反，容易写错。
        return new Uri(
            $"https://uri.amap.com/marker?position={gcj.Longitude.ToString("R")},{gcj.Latitude.ToString("R")}&name={encodedName}&coordinate=gaode&callnative=1");
    }

    private static string Format(GeoPoint wgs84, CoordinateSystem target)
    {
        var (lat, lon) = CoordinateConverter.FromWgs84(wgs84.Latitude, wgs84.Longitude, target);
        return $"{lat.ToString("R")},{lon.ToString("R")}";
    }
}
