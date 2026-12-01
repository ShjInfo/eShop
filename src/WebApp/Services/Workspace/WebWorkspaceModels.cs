using System.Security.Claims;

namespace eShop.WebApp.Services.Workspace;

public enum ShopContextKind { Browse, Operations }

public sealed record WebAccount(string Subject, Guid PersonGuid, string[] Roles, string[] Scopes, bool Active);

// Keep this HTTP contract independent of MAUI controls and the API host's implementation.
public sealed record WebShop(int Id, string Name, string CategoryName, string Address,
    bool CanManage, bool IsStaff = false, string? Role = null, bool SupportsPickup = false,
    bool IsOpen = true, string? BusinessHoursMessage = null, double? Latitude = null, double? Longitude = null)
{
    public bool HistoryOnly { get; init; }
    public bool CanOperate => Role is "Owner" or "Accountant" or "Warehouse" or "Purchaser" or "Cashier" or "Viewer";
    public string RoleCaption => Role switch
    {
        "Owner" => "店主", "Accountant" => "会计", "Warehouse" => "库管", "Purchaser" => "采购员",
        "Cashier" => "收银员", "Viewer" => "只读人员", _ => "无经营权限"
    };
}

public sealed record WebMaintenanceAccess(bool Admin, bool Captain, bool Finance = false);
public sealed record WebShopCapabilities(int SchemaVersion, int FeatureVersion, int WriteMode,
    bool InventoryEnabled, bool OpeningCompleted, string Role);

public sealed record WebWorkspace
{
    public bool SignedIn { get; init; }
    public string DisplayName { get; init; } = "游客";
    public WebShop[] BrowseShops { get; init; } = [];
    public WebShop[] OperationShops { get; init; } = [];
    public WebShop? BrowseShop { get; init; }
    public WebShop? OperationShop { get; init; }
    public bool IsPlatformAdmin { get; init; }
    public bool IsPlatformFinance { get; init; }
    public bool IsCommunityCaptain { get; init; }
    public bool CanMaintain => IsPlatformAdmin || IsPlatformFinance || IsCommunityCaptain;
    public bool CanOperate => OperationShops.Length > 0;
    public string? BrowseError { get; init; }
    public string? OperationsError { get; init; }
    public string? MaintenanceError { get; init; }

    public WebShop? FindAllowed(ShopContextKind kind, int id) =>
        (kind == ShopContextKind.Operations ? OperationShops : BrowseShops).FirstOrDefault(shop => shop.Id == id);
}

public static class WebLocalUrl
{
    public static string Normalize(string? value, string fallback = "/profile")
    {
        // Reject protocol-relative URLs, browser slash normalization and header controls.
        if (string.IsNullOrWhiteSpace(value) || value[0] != '/' || value.StartsWith("//", StringComparison.Ordinal)
            || value.Any(c => c == '\\' || char.IsControl(c))) return fallback;
        var decoded = Uri.UnescapeDataString(value);
        if (decoded.StartsWith("//", StringComparison.Ordinal) || decoded.Any(c => c == '\\' || char.IsControl(c))) return fallback;
        return value;
    }

    public static string Subject(ClaimsPrincipal user) => user.FindFirstValue("sub") ?? "";
}
