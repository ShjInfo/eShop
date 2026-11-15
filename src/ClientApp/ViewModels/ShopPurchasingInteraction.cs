namespace eShop.ClientApp.ViewModels;

public sealed class ShopPurchasingAttempt
{
    private string _payload;
    private Guid _key = Guid.NewGuid();

    public Guid KeyFor(string payload)
    {
        if (_payload is not null && !string.Equals(_payload, payload, StringComparison.Ordinal))
            _key = Guid.NewGuid();
        _payload = payload;
        return _key;
    }
}

public static class ShopPurchasingAccess
{
    public static bool CanPurchase(string role) => role is "Owner" or "Purchaser";
    public static bool CanHandleStock(string role) => role is "Owner" or "Warehouse";
    public static bool CanApprove(string role) => role == "Owner";
    public static bool WritesEnabled(bool inventoryEnabled, int writeMode) => inventoryEnabled && writeMode == 0;
}

