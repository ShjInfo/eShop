using System.Net.Http.Json;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    private static string ListingTemplateRoot(int shopId)=>$"api/hosted-shops/{shopId}/api/listing-templates";

    public Task<ListingEditTemplate[]> GetListingTemplatesAsync(int shopId,CancellationToken ct)=>
        SendAsync(HttpMethod.Get,"",null,EShopJsonSerializerContext.Default.ListingEditTemplateArray,ct,ListingTemplateRoot(shopId));

    public Task<ListingEditDraftPage> GetListingDraftsAsync(int shopId,int page,CancellationToken ct)=>
        SendAsync(HttpMethod.Get,$"/drafts?page={page}",null,EShopJsonSerializerContext.Default.ListingEditDraftPage,ct,ListingTemplateRoot(shopId));

    public Task<ListingEditDraft> GetListingDraftAsync(int shopId,Guid key,CancellationToken ct)=>
        SendAsync(HttpMethod.Get,$"/drafts/{key:D}",null,EShopJsonSerializerContext.Default.ListingEditDraft,ct,ListingTemplateRoot(shopId));

    public Task<ListingEditDraft> SaveListingDraftAsync(int shopId,Guid key,SaveListingEditDraft draft,CancellationToken ct)=>
        SendAsync(HttpMethod.Put,$"/drafts/{key:D}",JsonContent.Create(draft,EShopJsonSerializerContext.Default.SaveListingEditDraft),
            EShopJsonSerializerContext.Default.ListingEditDraft,ct,ListingTemplateRoot(shopId));

    private static string ListingGalleryRoot(int shopId, string kind, string id) =>
        ListingTemplateRoot(shopId) + $"/galleries/{Uri.EscapeDataString(kind)}/{Uri.EscapeDataString(id)}";

    public Task<ListingGallery> GetListingGalleryAsync(int shopId, string kind, string id, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.ListingGallery, ct, ListingGalleryRoot(shopId, kind, id));

    public Task<ListingGallery> AddListingSampleAsync(int shopId, string kind, string id, Guid key, long revision, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/samples/{key:D}?revision={revision}", null,
            EShopJsonSerializerContext.Default.ListingGallery, ct, ListingGalleryRoot(shopId, kind, id));

    public Task<ListingGallery> SaveListingGalleryAsync(int shopId, string kind, string id, SaveListingGallery selection, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, "", JsonContent.Create(selection, EShopJsonSerializerContext.Default.SaveListingGallery),
            EShopJsonSerializerContext.Default.ListingGallery, ct, ListingGalleryRoot(shopId, kind, id));

    public Task<ListingGallery> UploadListingImageAsync(int shopId, string kind, string id, Guid key, long revision, byte[] bytes, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, $"/{key:D}?revision={revision}", new ByteArrayContent(bytes),
            EShopJsonSerializerContext.Default.ListingGallery, ct, ListingGalleryRoot(shopId, kind, id));

    public Task<byte[]> GetListingImageAsync(int shopId, string kind, string id, Guid key, bool sample, CancellationToken ct) =>
        SendAsync<byte[]>(HttpMethod.Get, sample ? $"/samples/{key:D}" : $"/{key:D}", null, null, ct,
            ListingGalleryRoot(shopId, kind, id), readDownload: (response, token) => response.Content.ReadAsByteArrayAsync(token));
}
