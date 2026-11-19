namespace eShop.ClientApp.Messages;

// Invalidate the selected shop's cached cards after its merchant saves promotions or bundles.
public sealed record ShopCatalogChangedMessage(int ShopId);
