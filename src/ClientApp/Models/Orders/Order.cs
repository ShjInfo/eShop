using System.Text.Json.Serialization;

namespace eShop.ClientApp.Models.Orders;

public class Order
{
    public Order()
    {
        SequenceNumber = 1;
        OrderItems = new List<OrderItem>();
    }

    [JsonPropertyName("addressId")] public Guid? AddressId { get; set; }
    [JsonPropertyName("userId")]
    public string UserId { get; set; }
    
    [JsonPropertyName("userName")]
    public string UserName { get; set; }
    
    public int SequenceNumber { get; set; }

    [JsonPropertyName("date")] public DateTime OrderDate { get; set; }

    [JsonPropertyName("status")] public string OrderStatus { get; set; }

    [JsonPropertyName("city")] public string ShippingCity { get; set; }

    [JsonPropertyName("street")] public string ShippingStreet { get; set; }

    [JsonPropertyName("state")] public string ShippingState { get; set; }

    [JsonPropertyName("country")] public string ShippingCountry { get; set; }

    [JsonPropertyName("zipCode")] public string ShippingZipCode { get; set; }

    public int CardTypeId { get; set; }

    public string CardNumber { get; set; }

    public string CardHolderName { get; set; }

    public DateTime CardExpiration { get; set; }

    public string CardSecurityNumber { get; set; }

    [JsonPropertyName("items")]
    public List<OrderItem> OrderItems { get; set; }

    public long[] CheckoutAttributeValueIds { get; set; } = Array.Empty<long>();

    [JsonPropertyName("total")] public decimal Total { get; set; }

    [JsonPropertyName("ordernumber")] public int OrderNumber { get; set; }
}

public sealed class ShopOrderSummary
{
    public int ShopId { get; set; }
    public Guid ShopKey { get; set; }
    public List<OrderItem> Items { get; set; } = new();
    public decimal Subtotal => Items.Sum(x => x.Total);
    public decimal TierPriceDiscount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal GiftCardAmount { get; set; }
    public decimal RewardPointsAmount { get; set; }
    public decimal FreightAmount { get; set; }
    public decimal PayableAmount => Subtotal - TierPriceDiscount - DiscountAmount - GiftCardAmount - RewardPointsAmount + FreightAmount;
}
