namespace eShop.ClientApp.Services.Map;

/// <summary>
/// 地图厂商。当前生效值由编译符号决定，见 <see cref="MapProviderInfo.Current"/>。
/// </summary>
public enum MapProviderKind
{
    Unknown = 0,
    Amap = 1,
    Google = 2,
    Baidu = 3,
    Tencent = 4,
}

/// <summary>
/// 坐标系。国内厂商各用一套，混用会导致几百米级偏移，这是切换厂商时最常见的坑。
/// </summary>
public enum CoordinateSystem
{
    /// <summary>GPS 原始坐标，国际通用。</summary>
    Wgs84,

    /// <summary>国测局火星坐标，高德、腾讯使用。</summary>
    Gcj02,

    /// <summary>百度坐标，在 GCJ-02 上再加密一次，仅百度使用。</summary>
    Bd09,
}

public static class MapProviderInfo
{
    /// <summary>编译期确定的当前厂商。</summary>
    public static MapProviderKind Current
    {
        get
        {
#if MAP_AMAP
            return MapProviderKind.Amap;
#elif MAP_GOOGLE
            return MapProviderKind.Google;
#elif MAP_BAIDU
            return MapProviderKind.Baidu;
#elif MAP_TENCENT
            return MapProviderKind.Tencent;
#else
            return MapProviderKind.Unknown;
#endif
        }
    }

    /// <summary>当前厂商要求的坐标系。转换在平台 Handler 内完成。</summary>
    public static CoordinateSystem NativeCoordinateSystem =>
        Current switch
        {
            MapProviderKind.Amap => CoordinateSystem.Gcj02,
            MapProviderKind.Tencent => CoordinateSystem.Gcj02,
            MapProviderKind.Baidu => CoordinateSystem.Bd09,
            _ => CoordinateSystem.Wgs84,
        };
}
