using System.Net.Http.Headers;
using eShop.StoreCommerce;

namespace eShop.WebApp.Services.Commerce;

public sealed partial class WebStoreClient
{
    public Task<ListingGallery> ListingGalleryAsync(int shop,string kind,string id)=>
        ReadAsync<ListingGallery>(ListingExtrasPath(shop,"galleries",kind,id));

    public Task<(byte[] Bytes,string Mime)> ListingPhotoAsync(int shop,string kind,string id,Guid key)=>
        ReadMediaAsync($"{ListingExtrasPath(shop,"galleries",kind,id)}/{key:D}",allowBmp:true);

    public Task<(byte[] Bytes,string Mime)> ListingSamplePhotoAsync(int shop,string kind,string id,Guid key)=>
        ReadMediaAsync($"{ListingExtrasPath(shop,"galleries",kind,id)}/samples/{key:D}");

    public Task<ListingGallery> SaveListingGalleryAsync(int shop,string kind,string id,SaveListingGallery input)=>
        WriteAsync<ListingGallery>(HttpMethod.Put,ListingExtrasPath(shop,"galleries",kind,id),input);

    public Task<ListingGallery> AddListingSampleAsync(int shop,string kind,string id,Guid image,long revision)=>
        WriteAsync<ListingGallery>(HttpMethod.Post,$"{ListingExtrasPath(shop,"galleries",kind,id)}/samples/{image:D}?revision={revision}",null);

    public async Task UploadListingPhotoAsync(int shop,string kind,string id,Guid key,long revision,byte[] bytes)
    {
        using var request=await RequestAsync(HttpMethod.Put,$"{ListingExtrasPath(shop,"galleries",kind,id)}/{key:D}?revision={revision}");
        request.Content=new ByteArrayContent(bytes);
        request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/octet-stream");
        using var response=await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);
        if(!response.IsSuccessStatusCode)throw await ErrorAsync(response,accessor.HttpContext.RequestAborted);
    }

    public Task<ListingServiceAgreement> ListingAgreementAsync(int shop,string kind,string id)=>
        ReadAsync<ListingServiceAgreement>(ListingExtrasPath(shop,"service-agreements",kind,id));

    public Task<ListingServiceAgreement> SaveListingAgreementAsync(int shop,string kind,string id,SaveListingServiceAgreement input)=>
        WriteAsync<ListingServiceAgreement>(HttpMethod.Put,ListingExtrasPath(shop,"service-agreements",kind,id),input);

    private static string ListingExtrasPath(int shop,string section,string kind,string id)=>
        $"{Root(shop)}/api/listing-templates/{section}/{Uri.EscapeDataString(kind)}/{Uri.EscapeDataString(id)}";
}
