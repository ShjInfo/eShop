namespace eShop.Coupons;

public sealed record ShopCoupon(long Id, string Code, string Name, bool IsPercentage, decimal Discount, bool Enabled);
