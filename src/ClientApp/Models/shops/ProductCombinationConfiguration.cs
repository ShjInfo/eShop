#nullable enable
namespace eShop.ClientApp.Models.Shops;
public sealed class ProductCombinationConfiguration { public long Id { get; set; } public Guid ProductKey { get; set; } public string AttributesJson { get; set; } = "{}"; public decimal? OverriddenPrice { get; set; } public decimal? StockQuantity { get; set; } public string? Sku { get; set; } public bool IsEnabled { get; set; } = true; }
