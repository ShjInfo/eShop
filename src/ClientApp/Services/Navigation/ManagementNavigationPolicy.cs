#nullable enable
namespace eShop.ClientApp.Services.Navigation;

public enum ManagementTab
{
    None,
    Maintenance,
    Operations
}

public static class ManagementNavigationPolicy
{
    public static ManagementTab GetTab(IEnumerable<string>? roles)
    {
        var values = roles ?? Enumerable.Empty<string>();
        if (values.Any(IsPlatformAdministrator)) return ManagementTab.Maintenance;
        if (values.Any(IsShopAdministrator)) return ManagementTab.Operations;
        return ManagementTab.None;
    }

    private static bool IsPlatformAdministrator(string role) => string.Equals(role, "PlatformAdministrators", StringComparison.OrdinalIgnoreCase);

    private static bool IsShopAdministrator(string role) =>
        string.Equals(role, "ShopAdministrators", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, "ShopAdministrator", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, "shop_admin", StringComparison.OrdinalIgnoreCase);
}
