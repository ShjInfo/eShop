#nullable enable

namespace eShop.ClientApp.Services.Theme;

public static class CurrencyAppearance
{
    public const string DefaultCode = "CNY";

    public static string GetSymbol(string? code) => code?.ToUpperInvariant() switch
    {
        "USD" => "$",
        "EUR" => "€",
        "JPY" => "¥",
        _ => "¥"
    };

    public static void Apply(string? code)
    {
        if (Application.Current is { } application)
        {
            application.Resources["CurrencySymbol"] = GetSymbol(code);
        }
    }
}
