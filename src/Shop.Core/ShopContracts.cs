namespace eShop.Shop.API;
public sealed record ShopUpdateRequest(string? Name, long? ShopCategoryId);
public sealed record FeedbackReplyRequest(string Reply);
public sealed record InventoryAdjustmentRequest(decimal Quantity, int TransactionType, string? IdempotencyKey, string? Description);
public sealed record DispatchShipmentRequest(string TrackingNumber, DateTime? DeliveryDateUtc);
public sealed record PricingQuoteRequest(string CurrencyCode, string? CouponCode, Guid? GiftCardKey, decimal RewardPointsAmount, List<PricingQuoteItem> Items);
public sealed record PricingQuoteItem(Guid ProductKey, Guid ShopKey, decimal UnitPrice, int Quantity);

