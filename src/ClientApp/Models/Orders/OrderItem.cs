#nullable enable
using System.Text.Json.Serialization;

namespace eShop.ClientApp.Models.Orders;

public class OrderItem
{
    public long ProductId { get; set; }
    public Guid ProductKey { get; set; }
    public Guid ShopKey { get; set; }
    public int ShopId { get; set; }
    
    public Guid? OrderId { get; set; }

    [JsonPropertyName("unitprice")] 
    public decimal UnitPrice { get; set; }

    [JsonPropertyName("productname")] 
    public string ProductName { get; set; } = string.Empty;

    [JsonPropertyName("pictureurl")] 
    public string PictureUrl { get; set; } = string.Empty;

    [JsonPropertyName("quantity")] 
    public int Quantity { get; set; }

    public decimal Discount { get; set; }
    public long[] AttributeValueIds { get; set; } = Array.Empty<long>();
    public string? CombinationJson { get; set; }
    public string? AttributesJson { get; set; }
    public decimal Total => Quantity * UnitPrice;

    public override string ToString()
    {
        return String.Format("Product Id: {0}, Quantity: {1}", ProductId, Quantity);
    }
}
