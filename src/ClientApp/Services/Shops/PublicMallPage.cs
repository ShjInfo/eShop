namespace eShop.ClientApp.Services.Shops;

public sealed record PublicMallProduct(int ShopId, int ProductId, string Name, decimal Price, string CurrencyCode, bool HasImage)
{
    public eShop.ProductDisplay.ProductDisplayInput Display { get; init; }
}

public sealed record PublicMallPage(PublicMallProduct[] Items, int? NextShopId, int? NextProductId, bool Partial = false);
