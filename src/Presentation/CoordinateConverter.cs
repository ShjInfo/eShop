// 本项目未全局启用 nullable 上下文，而根目录 Directory.Build.props 设置了
// TreatWarningsAsErrors=true。若不显式开启，文件内的可空标注会触发 CS8632 并使构建失败。
#nullable enable

namespace EShop.Maui.Amap;

/// <summary>
/// WGS-84 / GCJ-02 / BD-09 三套坐标系互转。
///
/// 为什么必须转：手机 GPS 输出的是 WGS-84，而高德、腾讯用 GCJ-02，百度用 BD-09。
/// 直接拿 GPS 坐标投到高德地图上，国内会偏移 100~700 米（俗称"火星偏移"）。
///
/// 约定：<see cref="GeoPoint"/> 里始终存 WGS-84，转换只在平台 Handler
/// 或外部唤起时发生一次。业务层不要提前转，否则二次偏移。
/// </summary>
public static class CoordinateConverter
{
    /// <summary>克拉索夫斯基椭球长半轴，GCJ-02 加密算法固定参数。</summary>
    private const double SemiMajorAxis = 6378245.0;

    /// <summary>椭球偏心率平方，GCJ-02 加密算法固定参数。</summary>
    private const double EccentricitySquared = 0.00669342162296594323;

    /// <summary>BD-09 与 GCJ-02 互转用的常量 π 变换值。</summary>
    private const double XPi = Math.PI * 3000.0 / 180.0;

    /// <summary>
    /// 判断坐标是否在中国境外。GCJ-02 加密只对中国境内坐标生效，
    /// 境外必须原样返回，否则会把正常坐标改错。
    /// 注意这是国测局算法配套的粗略矩形判定，边界地区存在误差，属算法本身特性。
    /// </summary>
    public static bool IsOutsideChina(double latitude, double longitude) =>
        longitude < 72.004 || longitude > 137.8347 || latitude < 0.8293 || latitude > 55.8271;

    /// <summary>WGS-84 → GCJ-02。高德、腾讯地图使用。</summary>
    public static (double Latitude, double Longitude) Wgs84ToGcj02(double latitude, double longitude)
    {
        if (IsOutsideChina(latitude, longitude))
        {
            return (latitude, longitude);
        }

        var deltaLat = TransformLatitude(longitude - 105.0, latitude - 35.0);
        var deltaLon = TransformLongitude(longitude - 105.0, latitude - 35.0);

        var radLat = latitude / 180.0 * Math.PI;
        var magic = Math.Sin(radLat);
        magic = 1 - EccentricitySquared * magic * magic;
        var sqrtMagic = Math.Sqrt(magic);

        deltaLat = deltaLat * 180.0 / (SemiMajorAxis * (1 - EccentricitySquared) / (magic * sqrtMagic) * Math.PI);
        deltaLon = deltaLon * 180.0 / (SemiMajorAxis / sqrtMagic * Math.Cos(radLat) * Math.PI);

        return (latitude + deltaLat, longitude + deltaLon);
    }

    /// <summary>
    /// GCJ-02 → WGS-84。国测局未公开逆算法，此处用一次正向偏移量做近似反推，
    /// 精度约 1~2 米，满足打点与导航唤起场景；测绘级需求请改用厂商逆地理编码接口。
    /// </summary>
    public static (double Latitude, double Longitude) Gcj02ToWgs84(double latitude, double longitude)
    {
        if (IsOutsideChina(latitude, longitude))
        {
            return (latitude, longitude);
        }

        var (gcjLat, gcjLon) = Wgs84ToGcj02(latitude, longitude);
        return (latitude * 2 - gcjLat, longitude * 2 - gcjLon);
    }

    /// <summary>WGS-84 → BD-09。百度地图使用。</summary>
    public static (double Latitude, double Longitude) Wgs84ToBd09(double latitude, double longitude)
    {
        var (gcjLat, gcjLon) = Wgs84ToGcj02(latitude, longitude);
        return Gcj02ToBd09(gcjLat, gcjLon);
    }

    /// <summary>GCJ-02 → BD-09。</summary>
    public static (double Latitude, double Longitude) Gcj02ToBd09(double latitude, double longitude)
    {
        var z = Math.Sqrt(longitude * longitude + latitude * latitude) + 0.00002 * Math.Sin(latitude * XPi);
        var theta = Math.Atan2(latitude, longitude) + 0.000003 * Math.Cos(longitude * XPi);

        return (z * Math.Sin(theta) + 0.006, z * Math.Cos(theta) + 0.0065);
    }

    /// <summary>BD-09 → GCJ-02。</summary>
    public static (double Latitude, double Longitude) Bd09ToGcj02(double latitude, double longitude)
    {
        var x = longitude - 0.0065;
        var y = latitude - 0.006;

        var z = Math.Sqrt(x * x + y * y) - 0.00002 * Math.Sin(y * XPi);
        var theta = Math.Atan2(y, x) - 0.000003 * Math.Cos(x * XPi);

        return (z * Math.Sin(theta), z * Math.Cos(theta));
    }

    /// <summary>
    /// 按目标坐标系做一次转换，供 Handler 统一调用，避免各处散写 switch。
    /// </summary>
    public static (double Latitude, double Longitude) FromWgs84(
        double latitude,
        double longitude,
        CoordinateSystem target) =>
        target switch
        {
            CoordinateSystem.Gcj02 => Wgs84ToGcj02(latitude, longitude),
            CoordinateSystem.Bd09 => Wgs84ToBd09(latitude, longitude),
            _ => (latitude, longitude),
        };

    private static double TransformLatitude(double x, double y)
    {
        var ret = -100.0 + 2.0 * x + 3.0 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * Math.Sqrt(Math.Abs(x));
        ret += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
        ret += (20.0 * Math.Sin(y * Math.PI) + 40.0 * Math.Sin(y / 3.0 * Math.PI)) * 2.0 / 3.0;
        ret += (160.0 * Math.Sin(y / 12.0 * Math.PI) + 320 * Math.Sin(y * Math.PI / 30.0)) * 2.0 / 3.0;
        return ret;
    }

    private static double TransformLongitude(double x, double y)
    {
        var ret = 300.0 + x + 2.0 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * Math.Sqrt(Math.Abs(x));
        ret += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
        ret += (20.0 * Math.Sin(x * Math.PI) + 40.0 * Math.Sin(x / 3.0 * Math.PI)) * 2.0 / 3.0;
        ret += (150.0 * Math.Sin(x / 12.0 * Math.PI) + 300.0 * Math.Sin(x / 30.0 * Math.PI)) * 2.0 / 3.0;
        return ret;
    }
}
