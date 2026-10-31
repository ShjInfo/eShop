// 项目未全局启用 nullable，而 TreatWarningsAsErrors=true，故按文件开启以避免 CS8632。
#nullable enable

namespace EShop.Maui.Amap;

/// <summary>
/// 一个地理坐标点。<b>约定：此处永远存放 WGS-84（GPS 原始）坐标</b>，
/// 到 GCJ-02（高德/腾讯）或 BD-09（百度）的转换由平台 Handler 负责，
/// 业务层不要自行转换，否则会二次偏移。
/// </summary>
public readonly record struct GeoPoint(double Latitude, double Longitude)
{
    public static readonly GeoPoint Zero = new(0, 0);
}

/// <summary>
/// 地图可视区域。Delta 为经纬度跨度，语义与 MAUI 官方 MapSpan 一致。
/// </summary>
public record MapRegion(GeoPoint Center, double LatitudeDelta, double LongitudeDelta)
{
    public static MapRegion FromCenter(GeoPoint center, double delta = 0.01) =>
        new(center, delta, delta);
}

/// <summary>
/// 地图上的一个标注点。
/// </summary>
public sealed class MapPin
{
    public string? Label { get; init; }

    public string? Address { get; init; }

    /// <summary>WGS-84 坐标。</summary>
    public GeoPoint Location { get; init; }

    /// <summary>业务侧回填用的标识，Handler 触发点击事件时原样带回。</summary>
    public object? Tag { get; init; }
}
