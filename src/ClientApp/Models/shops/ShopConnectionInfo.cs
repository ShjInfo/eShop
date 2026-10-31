namespace eShop.ClientApp.Models.Shops;

public sealed class ShopConnectionInfo
{
    public Guid ShopInstanceKey { get; set; }
    public int GlobalShopId { get; set; }
    public Guid OwnerGlobalPersonId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string PlatformBaseUrl { get; set; } = string.Empty;
    public string DefaultCurrencyCode { get; set; } = "CNY";
    public long? ShopCategoryId { get; set; }
}

public sealed class ShopCategoryOption { public long Id { get; set; } public string Name { get; set; } = string.Empty; }
public sealed class ShopUpdateRequest { public string Name { get; set; } = string.Empty; public long? ShopCategoryId { get; set; } }
public sealed class PricingQuoteRequest { public string CurrencyCode { get; set; } = "CNY"; public string CouponCode { get; set; } public Guid? GiftCardKey { get; set; } public decimal RewardPointsAmount { get; set; } public List<PricingQuoteItem> Items { get; set; } = new(); }
public sealed class PricingQuoteItem { public Guid ProductKey { get; set; } public Guid ShopKey { get; set; } public decimal UnitPrice { get; set; } public int Quantity { get; set; } }
public sealed class PricingQuoteResult { public decimal Subtotal { get; set; } public decimal TierPriceDiscountAmount { get; set; } public decimal DiscountAmount { get; set; } public decimal GiftCardAmount { get; set; } public decimal RewardPointsAmount { get; set; } public decimal FreightAmount { get; set; } public decimal PayableAmount { get; set; } }

