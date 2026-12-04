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

    internal Task<ListingTrialOffer> ListingTrialAsync(int shop,string category,Guid draft,Guid? quote) =>
        ReadAsync<ListingTrialOffer>($"{Root(shop)}/commerce/listing-trials/{category}/{draft:D}"+(quote is {} key?$"?quoteKey={key:D}":""));

    internal Task<(byte[] Bytes,string Mime)> ListingTrialCoverAsync(int shop,string category,Guid draft) =>
        ReadMediaAsync($"{Root(shop)}/commerce/sample-services/{category}/{draft:D}/cover",allowBmp:true);

    internal Task ConfirmListingTrialQuoteAsync(int shop,string category,Guid quote,decimal expectedTotal) =>
        WriteAsync<System.Text.Json.JsonElement>(HttpMethod.Post,$"{ListingTrialQuotePath(shop,category,quote)}/approve",new{expectedTotal});

    internal Task<StoreOrder> CheckoutListingTrialAsync(int shop,string category,Guid draft,Guid? quote,ListingTrialCheckout command) =>
        WriteAsync<StoreOrder>(HttpMethod.Post,quote is {} key?$"{ListingTrialQuotePath(shop,category,key)}/checkout":
            $"{Root(shop)}/commerce/listing-trials/{category}/{draft:D}/checkout",command);

    private string ListingTrialQuotePath(int shop,string category,Guid quote) =>
        $"{Root(shop)}/commerce/{(category=="S22"?"document-quotes":"occasion-quotes")}/{quote:D}";
}
