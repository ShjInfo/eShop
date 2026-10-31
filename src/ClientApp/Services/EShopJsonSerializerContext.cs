using System.Text.Json.Serialization;
using eShop.ClientApp.Models.Basket;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Models.Orders;
using eShop.ClientApp.Models.Token;
using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services;

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(CancelOrderCommand))]
[JsonSerializable(typeof(List<GuestBasketEntry>))]
[JsonSerializable(typeof(CatalogBrand))]
[JsonSerializable(typeof(IEnumerable<CatalogBrand>))]
[JsonSerializable(typeof(CatalogItem))]
[JsonSerializable(typeof(CatalogRoot))]
[JsonSerializable(typeof(CatalogType))]
[JsonSerializable(typeof(IEnumerable<CatalogType>))]
[JsonSerializable(typeof(ShopConnectionInfo))]
[JsonSerializable(typeof(List<FilterGroupConfiguration>))]
[JsonSerializable(typeof(Models.Orders.Order))]
[JsonSerializable(typeof(IEnumerable<Models.Orders.Order>))]
[JsonSerializable(typeof(Models.Location.Location))]
[JsonSerializable(typeof(UserToken))]
[JsonSerializable(typeof(Models.User.PasswordResetRequest))]
[JsonSerializable(typeof(Models.User.PasswordResetResponse))]
[JsonSerializable(typeof(Models.User.ChangePasswordRequest))]
[JsonSerializable(typeof(Models.User.ChangePasswordResponse))]
[JsonSerializable(typeof(ViewModels.UpdateUsernameRequest))]
[JsonSerializable(typeof(ViewModels.UpdateUsernameResponse))]
[JsonSerializable(typeof(ViewModels.UpdateProfileRequest))]
[JsonSerializable(typeof(ViewModels.UpdateProfileResponse))]
internal partial class EShopJsonSerializerContext : JsonSerializerContext
{
}
