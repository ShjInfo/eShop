namespace eShop.Bundles;

public sealed record ShopBundleLine(int ProductId, int Quantity, string ProductName = "");
public sealed record ShopBundle(long Id, string Name, decimal TotalPrice, ShopBundleLine[] Lines);
