namespace EShop.Maui.Amap;

public enum MapProviderKind
{
    Amap = 1,
}

public enum CoordinateSystem
{
    Wgs84,
    Gcj02,
    Bd09,
}

public static class MapProviderInfo
{
    public static MapProviderKind Current => MapProviderKind.Amap;

    public static CoordinateSystem NativeCoordinateSystem => CoordinateSystem.Gcj02;
}
