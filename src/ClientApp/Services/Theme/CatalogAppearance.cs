#nullable enable

namespace eShop.ClientApp.Services.Theme;

public static class CatalogAppearance
{
    public const string SystemColorValue = "System";

    public static void Apply(string? value)
    {
        var application = Application.Current;
        if (application is null)
        {
            return;
        }

        var color = ResolveColor(application.Resources, value);
        application.Resources["CatalogBackgroundColor"] = color;
    }

    private static Color ResolveColor(ResourceDictionary resources, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            string.Equals(value, SystemColorValue, StringComparison.OrdinalIgnoreCase))
        {
            return resources.TryGetValue("ShellBackgroundColor", out var systemColor) && systemColor is Color color
                ? color
                : Colors.White;
        }

        try
        {
            return Color.FromArgb(value);
        }
        catch (ArgumentException)
        {
            return Colors.White;
        }
    }
}
