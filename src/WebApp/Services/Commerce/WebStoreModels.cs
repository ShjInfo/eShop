using System.ComponentModel.DataAnnotations;
using eShop.StoreCommerce;

namespace eShop.WebApp.Services.Commerce;

public sealed record WebProductPage(int PageIndex, int PageSize, long Count, WebProduct[] Data);
public sealed record WebVariantValue(Guid Id, string Attribute, string Value, decimal PriceAdjustment,
    int Kind = 0, long? DefinitionId = null, bool Required = false, int Control = 0, Guid? ImageKey = null)
{
    public string Caption => Kind == 2 ? Value == "true" ? "是" : "否" : Value;
}
public sealed record WebVariantCombination(Guid[] ValueIds, decimal PriceAdjustment);
public sealed record WebQuantityPrice(int MinimumQuantity, decimal UnitPrice);
public sealed record WebProductOffer(bool IsPercentage, decimal Discount, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
public sealed record WebProductVariants(WebVariantValue[] Values, WebVariantCombination[] Combinations,
    WebQuantityPrice[]? QuantityPrices = null, WebProductOffer? Offer = null,
    bool? AllowsCoupons = null, bool? AllowsComments = null, bool? AllowsRatings = null);
public sealed record WebProduct(int Id, string Name, decimal Price, int AvailableStock, Guid ProductKey,
    bool Published = true, string? Description = null, WebProductVariants? Variants = null,
    string? CatalogTypeName = null, string? CatalogBrandName = null, string[]? Tags = null)
{
    public decimal ReferencePrice(DateTimeOffset now) => Variants?.Offer is { } offer && now >= offer.StartsAt && now < offer.EndsAt
        ? offer.IsPercentage ? decimal.Round(Price * (1 - offer.Discount / 100), 4, MidpointRounding.AwayFromZero) : Math.Max(0, Price - offer.Discount)
        : Price;
}

public sealed record WebShopSummary(Guid ShopInstanceKey, int GlobalShopId, Guid OwnerGlobalPersonId, string Name,
    string PlatformBaseUrl, string DefaultCurrencyCode);
public sealed record WebStoreScope(string Subject, int ShopId, string ShopName, bool Active = true);
public sealed record WebLineIdentity(int ProductId, long? BundleId, Guid[] AttributeValueIds, Guid ProductKey);
public sealed record WebStoreIntent(string Subject, int ShopId, string Purpose, long Revision, DateTimeOffset Expires,
    WebLineIdentity[]? Lines = null, int ProductId = 0, Guid ProductKey = default, StoreCheckoutRequest? Checkout = null,
    Guid OrderId = default, string? CurrencyCode = null);

public sealed class WebProductInput
{
    public string Token { get; set; } = "";
    public int Quantity { get; set; } = 1;
    public Dictionary<string, string> Options { get; set; } = [];
}
public sealed class WebProductReviewInput
{
    public string Token { get; set; } = "";
    public string? Comment { get; set; }
    public int? Rating { get; set; }
}
public sealed class WebCartInput
{
    public string Token { get; set; } = "";
    public string Action { get; set; } = "";
    // Keep raw form text: a failed integer binding must never turn into quantity 0 (remove).
    public List<string> Quantities { get; set; } = [];
    public string? CouponCode { get; set; }
}
public sealed class WebCheckoutInput
{
    public string Token { get; set; } = "";
    public string Action { get; set; } = "review";
    public string Recipient { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Address { get; set; } = "";
    public string? SavedAddress { get; set; }
    public string Points { get; set; } = "";
    public string? GrantCode { get; set; }
    public bool Pickup { get; set; }
    public string? PickupEntryCode { get; set; }
    public string Confirmation { get; set; } = "";
}
public sealed class WebOrderInput
{
    public string Token { get; set; } = "";
    public string Action { get; set; } = "";
    public bool ConfirmCancel { get; set; }
}
public sealed class WebProfileInput
{
    public string Token { get; set; } = "";
    [Required(ErrorMessage = "请填写昵称。"), MaxLength(100, ErrorMessage = "昵称最多 100 字。")]
    public string Nickname { get; set; } = "";
    [EmailAddress(ErrorMessage = "请填写正确的邮箱。"), MaxLength(256)] public string? Email { get; set; }
    [MaxLength(30, ErrorMessage = "联系电话最多 30 位。")]
    public string? PhoneNumber { get; set; }
}
public sealed record WebAddress(Guid Id, string Name, string RecipientName, string Phone, string Street,
    string City, string County, string State, string ZipCode, string Country, bool IsDefault)
{
    public string FullAddress => string.Join(" ", new[] { Country, State, City, County, Street, ZipCode }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

public sealed record WebPrivateMessage(Guid Id, Guid ThreadId, string Subject, string Text, string FromName,
    bool IsRead, bool IsIncoming, DateTime CreatedOnUtc)
{
    public Guid? ContactId { get; init; }
    public bool IsSystem { get; init; }
    public bool IsGroupBuying { get; init; }
    public bool CanReply => IsIncoming && !IsGroupBuying;
    public WebMessageAttachment[] Attachments { get; init; } = [];
    public string TimeText => DateTime.SpecifyKind(CreatedOnUtc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
public sealed record WebMessageAttachment(Guid Id, string FileName, long Size);

public static class WebStoreDisplay
{
    // Keep amounts in the backend's settlement currency. Never silently label every shop price as CNY.
    public static string Money(decimal amount, string currency) => $"{amount:N2} {currency}";
    public static string ProductUrl(int shop, int product) => $"/store/{shop}/product/{product}";
    public static string ImageUrl(int shop, int product) => $"/store/{shop}/image/{product}";
    public static string OrderUrl(int shop, Guid request) => $"/user/orders/{shop}/{request:D}";
}
