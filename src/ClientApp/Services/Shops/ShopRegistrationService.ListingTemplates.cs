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
}
