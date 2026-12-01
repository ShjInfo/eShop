using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
namespace eShop.ClientApp.Views;

// This modal leaves the original product and browsing shop intact underneath it.
public sealed class ProductOwnerChatPage(ShopRegistrationService service,CustomerContext customers,CustomerContext.Scope scope,int shop,int product,string name)
    : ContactDirectoryPage(service,customers,scope,shop:shop,product:product,productName:name);
