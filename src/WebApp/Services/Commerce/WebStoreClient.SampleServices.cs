using eShop.StoreCommerce;

namespace eShop.WebApp.Services.Commerce;

internal sealed record WebLaundryOffer(string Title,string Category,decimal Price,int MaxUnits,long Revision);

public sealed partial class WebStoreClient
{
    internal Task<WebLaundryOffer> LaundryOfferAsync(int shop,Guid draft) =>
        ReadAsync<WebLaundryOffer>($"{Root(shop)}/commerce/sample-services/S29/{draft:D}");

    internal Task<(byte[] Bytes,string Mime)> LaundryCoverAsync(int shop,Guid draft) =>
        ReadMediaAsync($"{Root(shop)}/commerce/sample-services/S29/{draft:D}/cover",allowBmp:true);

    internal Task<StoreOrder> CheckoutLaundryAsync(int shop,Guid draft,object command) =>
        WriteAsync<StoreOrder>(HttpMethod.Post,$"{Root(shop)}/commerce/sample-services/S29/{draft:D}/checkout",command);
}
