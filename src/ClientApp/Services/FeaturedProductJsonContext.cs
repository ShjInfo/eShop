using System.Text.Json.Serialization;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Services;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(FeaturedProduct[]))]
internal partial class FeaturedProductJsonContext : JsonSerializerContext;
