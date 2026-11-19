namespace eShop.ClientApp.Models.Catalog;

// A detail belongs to its product's shop, independently of later global shop changes.
public sealed record CatalogDetailHeader(int ShopId, string Name, ImageSource Logo, Color Accent);
