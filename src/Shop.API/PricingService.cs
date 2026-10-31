namespace eShop.Shop.API;

public sealed record PricingLineRequest(Guid ProductKey, Guid ShopId, decimal UnitPrice, int Quantity, long[] AttributeValueIds, string? CombinationJson = null);
public sealed record PricingRequest(string CurrencyCode, List<PricingLineRequest> Items, long[] CheckoutAttributeValueIds, decimal GiftCardAmount = 0, decimal RewardPointsAmount = 0, decimal FreightAmount = 0);
public sealed record PricingLineResult(Guid ProductKey, int Quantity, decimal BaseUnitPrice, decimal AttributeAdjustment, decimal CombinationAdjustment, decimal TierPriceDiscount, decimal DiscountAmount, decimal UnitPrice, decimal LineTotal);
public sealed record PricingResult(string CurrencyCode, decimal Subtotal, decimal AttributeAmount, decimal TierPriceDiscountAmount, decimal DiscountAmount, decimal CheckoutAttributeAmount, decimal GiftCardAmount, decimal RewardPointsAmount, decimal FreightAmount, decimal PayableAmount, List<PricingLineResult> Lines);
public sealed record CatalogPriceResponse(decimal Price);
