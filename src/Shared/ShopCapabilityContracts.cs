namespace eShop.Shop.API;

public sealed record ShopCapabilitiesDto(int SchemaVersion, int FeatureVersion,
    int WriteMode, bool InventoryEnabled, bool OpeningCompleted, string Role);
public sealed record ShopMaintenanceRequest(
    [property: System.Text.Json.Serialization.JsonRequired] int Mode, string Reason);
