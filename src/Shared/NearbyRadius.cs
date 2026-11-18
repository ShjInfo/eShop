namespace eShop.Nearby;

internal static class NearbyRadius
{
    public const int Default = 1000;
    public static IReadOnlyList<int> Options { get; } = Array.AsReadOnly<int>([200, 500, 1000, 3000]);

    public static (double Latitude, double Longitude) Span(double latitude, int meters)
    {
        var latitudeSpan = 2d * meters / 111_195;
        var longitudeScale = Math.Max(0.01, Math.Cos(latitude * Math.PI / 180));
        return (latitudeSpan, latitudeSpan / longitudeScale);
    }
}
