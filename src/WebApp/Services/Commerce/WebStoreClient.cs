using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using eShop.StoreCommerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Authentication;

namespace eShop.WebApp.Services.Commerce;

public sealed partial class WebStoreClient(IHttpClientFactory clients, IHttpContextAccessor accessor)
{
    public Task<StoreReviewPage> ProductReviewsAsync(int shop,int product,int page=0)=>ReadAsync<StoreReviewPage>($"{Root(shop)}/commerce/products/{product}/reviews?page={page}");
    public Task<StoreProductReview> SaveProductReviewAsync(int shop,int product,StoreReviewInput review)=>WriteAsync<StoreProductReview>(HttpMethod.Put,$"{Root(shop)}/commerce/products/{product}/reviews",review);
    public Task<StorePointsAccount> PointsAsync(int shop)=>ReadAsync<StorePointsAccount>($"{Root(shop)}/commerce/points");
    public Task<eShop.ShopDesign.ShopDesignConfig> DesignConfigAsync(int shop)=>ReadAsync<eShop.ShopDesign.ShopDesignConfig>($"api/shops/{shop}/design/config");
    public Task<eShop.ShopDesign.ShopDesignDraft[]> DesignDraftsAsync(int shop)=>ReadAsync<eShop.ShopDesign.ShopDesignDraft[]>($"api/shops/{shop}/design/drafts");
    public Task<eShop.ShopDesign.ShopDesignProduct[]> DesignProductsAsync(int shop,string? search)=>ReadAsync<eShop.ShopDesign.ShopDesignProduct[]>($"api/shops/{shop}/design/products?search={Uri.EscapeDataString(search??"")}");
    public Task<eShop.ShopDesign.ShopDesignDraft> QueueDesignAsync(int shop,eShop.ShopDesign.ShopDesignRequest input)=>WriteAsync<eShop.ShopDesign.ShopDesignDraft>(HttpMethod.Post,$"api/shops/{shop}/design/drafts",input);
    public Task<eShop.ShopDesign.ShopDesignTarget> DesignTargetAsync(int shop,string kind,int product)=>ReadAsync<eShop.ShopDesign.ShopDesignTarget>($"api/shops/{shop}/design/targets/{kind}/{product}");
    public Task<eShop.ShopDesign.ShopDesignPublication[]> DesignHistoryAsync(int shop,string kind,int product)=>ReadAsync<eShop.ShopDesign.ShopDesignPublication[]>($"api/shops/{shop}/design/targets/{kind}/{product}/history");
    public Task<eShop.ShopDesign.ShopDesignTarget> PublishDesignAsync(int shop,Guid id,eShop.ShopDesign.ShopDesignPublish input)=>WriteAsync<eShop.ShopDesign.ShopDesignTarget>(HttpMethod.Post,$"api/shops/{shop}/design/drafts/{id}/publish",input);
    public Task<eShop.ShopDesign.ShopDesignTarget> RestoreDesignAsync(int shop,string kind,int product,eShop.ShopDesign.ShopDesignPublish input)=>WriteAsync<eShop.ShopDesign.ShopDesignTarget>(HttpMethod.Post,$"api/shops/{shop}/design/targets/{kind}/{product}/restore",input);
    public async Task<(byte[] Bytes,string Mime)> DesignImageAsync(int shop,Guid id){
        using var request=await RequestAsync(HttpMethod.Get,$"api/shops/{shop}/design/drafts/{id}/image");
        using var reply=await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);
        if(!reply.IsSuccessStatusCode)throw await ErrorAsync(reply,accessor.HttpContext.RequestAborted);
        if(reply.Content.Headers.ContentType?.MediaType!="image/png")throw new WebWorkspaceException(HttpStatusCode.BadGateway,"图片格式无效。");
        return(await reply.Content.ReadAsByteArrayAsync(accessor.HttpContext.RequestAborted),"image/png");
    }
    public Task<ListingEditTemplate[]> ListingTemplatesAsync(int shop)=>ReadAsync<ListingEditTemplate[]>($"{Root(shop)}/api/listing-templates");
    public Task<ListingEditDraftPage> ListingDraftsAsync(int shop,int page)=>
        ReadAsync<ListingEditDraftPage>($"{Root(shop)}/api/listing-templates/drafts?page={page}");
    public Task<ListingEditDraft> ListingDraftAsync(int shop,Guid key)=>
        ReadAsync<ListingEditDraft>($"{Root(shop)}/api/listing-templates/drafts/{key:D}");
    public Task<ListingEditDraft> SaveListingDraftAsync(int shop,Guid key,SaveListingEditDraft input)=>
        WriteAsync<ListingEditDraft>(HttpMethod.Put,$"{Root(shop)}/api/listing-templates/drafts/{key:D}",input);
    private static string Root(int shop) => $"api/hosted-shops/{shop}";
    public Task<PickupSchedule> MerchantPickupScheduleAsync(int shop, Guid order) =>
        ReadAsync<PickupSchedule>($"{Root(shop)}/api/pickup-reschedules/{order:D}");
    public Task<PickupSchedule> ProposePickupScheduleAsync(int shop, Guid order, PickupRescheduleProposal proposal) =>
        WriteAsync<PickupSchedule>(HttpMethod.Post, $"{Root(shop)}/api/pickup-reschedules/{order:D}", proposal);
    public Task<PickupSchedule> DecidePickupScheduleAsync(int shop, Guid order, PickupRescheduleDecision decision) =>
        WriteAsync<PickupSchedule>(HttpMethod.Post, $"{Root(shop)}/commerce/orders/{order:D}/pickup-reschedule", decision);
    internal async Task<System.Text.Json.Nodes.JsonNode?> MaintenanceAsync(string path,HttpMethod? method=null,System.Text.Json.Nodes.JsonNode? body=null,string? key=null){
        var catalog=path.StartsWith("catalog:",StringComparison.Ordinal);var relative=catalog?path[8..]:path;
        if(!relative.StartsWith("api/",StringComparison.Ordinal)||relative.Contains("..",StringComparison.Ordinal)||relative.Contains('\\'))throw new InvalidOperationException("维护接口配置无效。");
        using var request=await RequestAsync(method??HttpMethod.Get,relative);if(body is not null)request.Content=JsonContent.Create(body);if(key is not null)request.Headers.Add("Idempotency-Key",key);
        using var response=await clients.CreateClient(catalog?"WebTemplateCatalog":"WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);
        if(!response.IsSuccessStatusCode)throw await ErrorAsync(response,accessor.HttpContext.RequestAborted);
        if(response.StatusCode==HttpStatusCode.NoContent||response.Content.Headers.ContentLength==0)return null;
        return System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync(accessor.HttpContext.RequestAborted));
    }
    internal async Task<(byte[] Bytes,string Mime)> MaintenanceFileAsync(string path, HttpMethod? method = null){
        if(!path.StartsWith("api/",StringComparison.Ordinal)||path.Contains("..",StringComparison.Ordinal))throw new InvalidOperationException("维护附件接口无效。");
        using var request=await RequestAsync(method ?? HttpMethod.Get,path);using var reply=await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);
        if(!reply.IsSuccessStatusCode)throw await ErrorAsync(reply,accessor.HttpContext.RequestAborted);
        return(await reply.Content.ReadAsByteArrayAsync(accessor.HttpContext.RequestAborted),reply.Content.Headers.ContentType?.ToString()??"application/octet-stream");
    }
    internal async Task<(byte[] Bytes,string Mime,string? Name)> OperationFileAsync(int shop,string path){
        if(!path.StartsWith("api/",StringComparison.Ordinal)||path.Contains("..",StringComparison.Ordinal))throw new InvalidOperationException("附件接口配置无效。");
        using var request=await RequestAsync(HttpMethod.Get,$"{Root(shop)}/{path}");
        using var reply=await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);
        if(!reply.IsSuccessStatusCode)throw await ErrorAsync(reply,accessor.HttpContext.RequestAborted);
        return(await reply.Content.ReadAsByteArrayAsync(accessor.HttpContext.RequestAborted),reply.Content.Headers.ContentType?.ToString()??"application/octet-stream",reply.Content.Headers.ContentDisposition?.FileNameStar??reply.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
    }
    internal async Task<System.Text.Json.Nodes.JsonNode?> SupplierDocumentAsync(int shop,string path,eShop.WebApp.Services.Operations.WebSupplierDocument file){
        using var request=await RequestAsync(HttpMethod.Put,$"{Root(shop)}/{path}/{file.Kind}");request.Content=new ByteArrayContent(file.Data);request.Content.Headers.ContentType=new MediaTypeHeaderValue(file.ContentType);
        request.Headers.Add("X-Supplier-Revision",file.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture));request.Headers.Add("X-File-Name",Uri.EscapeDataString(file.FileName));
        using var response=await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);if(!response.IsSuccessStatusCode)throw await ErrorAsync(response,accessor.HttpContext.RequestAborted);
        return System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync(accessor.HttpContext.RequestAborted));
    }
    internal async Task<System.Text.Json.Nodes.JsonNode?> OperationAsync(int shop,string path,HttpMethod? method=null,System.Text.Json.Nodes.JsonNode? body=null,string? key=null){
        var platform=path.StartsWith("@api/",StringComparison.Ordinal);if((!platform&&!path.StartsWith("api/",StringComparison.Ordinal))||path.Contains("..",StringComparison.Ordinal))throw new InvalidOperationException("经营接口配置无效。");
        using var request=await RequestAsync(method??HttpMethod.Get,platform?path[1..]:$"{Root(shop)}/{path}");
        if(key is not null)request.Headers.Add("Idempotency-Key",key);
        if(body is not null)request.Content=JsonContent.Create(body);
        using var reply=await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);
        if(!reply.IsSuccessStatusCode)throw await ErrorAsync(reply,accessor.HttpContext.RequestAborted);
        if(reply.StatusCode==HttpStatusCode.NoContent||reply.Content.Headers.ContentLength==0)return null;
        return System.Text.Json.Nodes.JsonNode.Parse(await reply.Content.ReadAsStringAsync(accessor.HttpContext.RequestAborted));
    }
    public Task<WebStorefrontFeaturedOption[]> FeaturedOptionsAsync(int shop,string? search)=>ReadAsync<WebStorefrontFeaturedOption[]>($"{Root(shop)}/storefront/edit/featured-products?search={Uri.EscapeDataString(search??"")}");
    public Task<WebStorefront> SaveFeaturedAsync(int shop,WebStorefrontFeaturedSave input)=>WriteAsync<WebStorefront>(HttpMethod.Put,$"{Root(shop)}/storefront/edit/featured-products",input);
    public Task<WebStorefront> StorefrontAsync(int shop)=>ReadAsync<WebStorefront>($"{Root(shop)}/storefront/edit");
    public Task<WebStorefront> SaveStorefrontAsync(int shop,WebStorefrontSave input)=>WriteAsync<WebStorefront>(HttpMethod.Put,$"{Root(shop)}/storefront/edit",input);
    public Task<WebProduct> OperationProductAsync(int shop,int product)=>ReadAsync<WebProduct>($"{Root(shop)}/api/catalog/items/{product}?includeUnpublished=true");
    public Task<eShop.Shop.API.ProductGalleryImage[]> GalleryAsync(int shop,int product)=>ReadAsync<eShop.Shop.API.ProductGalleryImage[]>($"{Root(shop)}/api/catalog/items/{product}/images");
    public Task<bool> GallerySelectionAsync(int shop,int product,eShop.Shop.API.ProductGallerySelection input)=>WriteAsync<bool>(HttpMethod.Put,$"{Root(shop)}/api/catalog/items/{product}/images",input);
    public Task<(byte[] Bytes,string Mime)> GalleryImageAsync(int shop,int product,Guid image)=>ReadMediaAsync($"{Root(shop)}/api/catalog/items/{product}/images/{image}");
    public async Task UploadGalleryAsync(int shop,int product,Guid key,byte[] bytes,string mime){
        using var request=await RequestAsync(HttpMethod.Put,$"{Root(shop)}/api/catalog/items/{product}/images/{key}");request.Content=new ByteArrayContent(bytes);request.Content.Headers.ContentType=new MediaTypeHeaderValue(mime);
        using var reply=await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);if(!reply.IsSuccessStatusCode)throw await ErrorAsync(reply,accessor.HttpContext.RequestAborted);
    }
    public Task<(byte[] Bytes,string Mime)> OperationImageAsync(int shop,int product)=>ReadMediaAsync($"{Root(shop)}/api/catalog/items/{product}/pic?includeUnpublished=true");
    public Task<(byte[] Bytes,string Mime)> StorefrontImageAsync(int shop,Guid key)=>ReadMediaAsync($"{Root(shop)}/storefront/edit/images/{key}");
    public async Task UploadProductImageAsync(int shop,int product,byte[] bytes,string mime){
        using var request=await RequestAsync(HttpMethod.Put,$"{Root(shop)}/api/catalog/items/{product}/pic");request.Headers.Add("X-Image-Variant","catalog");
        request.Content=new ByteArrayContent(bytes);request.Content.Headers.ContentType=new MediaTypeHeaderValue(mime);
        using var reply=await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);
        if(!reply.IsSuccessStatusCode)throw await ErrorAsync(reply,accessor.HttpContext.RequestAborted);
    }
    private async Task<(byte[] Bytes,string Mime)> ReadMediaAsync(string path,bool allowBmp=false){
        using var request=await RequestAsync(HttpMethod.Get,path);using var reply=await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);
        if(!reply.IsSuccessStatusCode)throw await ErrorAsync(reply,accessor.HttpContext.RequestAborted);
        var mime=reply.Content.Headers.ContentType?.MediaType;
        if(mime is not("image/png" or "image/jpeg" or "image/webp" or "image/gif")&&!(allowBmp&&mime=="image/bmp"))throw new WebWorkspaceException(HttpStatusCode.BadGateway,"图片格式暂不支持。");
        return(await reply.Content.ReadAsByteArrayAsync(accessor.HttpContext.RequestAborted),mime!);
    }
    public Task<eShop.ShopCards.ShopCardStyle> CardStyleAsync(int shop)=>ReadAsync<eShop.ShopCards.ShopCardStyle>($"api/shops/{shop}/map-promotion/settings/card-style");
    public Task<eShop.ShopCards.ShopCardStyle> SaveCardStyleAsync(int shop,eShop.ShopCards.ShopCardStyle style)=>WriteAsync<eShop.ShopCards.ShopCardStyle>(HttpMethod.Put,$"api/shops/{shop}/map-promotion/settings/card-style",style);
    public Task<WebCommunityMapDistrict> SaveCardThemeAsync(Guid district,long version,eShop.ShopCards.CommunityCardTheme? theme)=>WriteAsync<WebCommunityMapDistrict>(HttpMethod.Post,$"api/community-captains/districts/{district}/commands",new{Action="card-theme",Version=version,CardTheme=theme});
    public Task<WebCommunityMapSnapshot> CommunityMapRulesAsync()=>ReadAsync<WebCommunityMapSnapshot>("api/community-captains");
    public Task<WebCommunityMapDistrict> SaveCommunityOfficeAsync(Guid district,long version,WebCommunityOffice office)=>WriteAsync<WebCommunityMapDistrict>(HttpMethod.Post,$"api/community-captains/districts/{district}/commands",new{Action="office",Version=version,Office=office});
    public Task<WebCommunityPromotionReview[]> CommunityPromotionReviewsAsync()=>ReadAsync<WebCommunityPromotionReview[]>("api/community-captains/map-promotions");
    public Task<WebCommunityShopActivities> CommunityShopActivitiesAsync(Guid district,int shop)=>ReadAsync<WebCommunityShopActivities>($"api/community-captains/districts/{district}/map-promotions/{shop}/activities");
    public Task<WebCommunityMapDistrict> SuperviseCommunityPromotionAsync(Guid district,long version,int shop,bool suppress,string reason)=>WriteAsync<WebCommunityMapDistrict>(HttpMethod.Post,$"api/community-captains/districts/{district}/commands",new{Action=suppress?"map-promotion-hide":"map-promotion-restore",Version=version,ShopId=shop,Text=reason});
    public async Task<(byte[] Bytes,string Mime)> CommunityPromotionImageAsync(Guid district,int shop,int product)
    {
        using var request=await RequestAsync(HttpMethod.Get,$"api/community-captains/districts/{district}/map-promotions/{shop}/image/{product}");
        using var reply=await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);
        if(!reply.IsSuccessStatusCode)throw await ErrorAsync(reply,accessor.HttpContext.RequestAborted);
        var mime=reply.Content.Headers.ContentType?.MediaType;
        if(mime is not("image/png" or "image/jpeg" or "image/webp"))throw new WebWorkspaceException(HttpStatusCode.BadGateway,"图片格式暂不支持。");
        return(await reply.Content.ReadAsByteArrayAsync(accessor.HttpContext.RequestAborted),mime);
    }
    public Task<WebCommunityMapDistrict> SaveCommunityMapRuleAsync(Guid district,long version,int display,int interval)=>WriteAsync<WebCommunityMapDistrict>(HttpMethod.Post,$"api/community-captains/districts/{district}/commands",new{Action="map-promotion-policy",Version=version,MapPromotionPolicy=new WebCommunityMapPolicy(display,interval)});
    public Task<WebMapPromotionSettings> MapPromotionSettingsAsync(int shop) => ReadAsync<WebMapPromotionSettings>($"api/shops/{shop}/map-promotion/settings");
    public Task<WebMapPromotionProduct[]> MapPromotionProductsAsync(int shop) => ReadAsync<WebMapPromotionProduct[]>($"api/shops/{shop}/map-promotion/settings/products");
    public Task<WebMapPromotionSettings> SaveMapPromotionSettingsAsync(int shop,WebMapPromotionSettings input) => WriteAsync<WebMapPromotionSettings>(HttpMethod.Put,$"api/shops/{shop}/map-promotion/settings",input);
    public Task<WebShopLocation> ShopLocationAsync(int shop) => ReadAsync<WebShopLocation>($"api/shops/{shop}/location/settings");
    public Task<WebShopLocation> SaveShopLocationAsync(int shop, WebShopLocation input) => WriteAsync<WebShopLocation>(HttpMethod.Put, $"api/shops/{shop}/location/settings", input);
    public Task<WebBusinessHours> BusinessHoursAsync(int shop) => ReadAsync<WebBusinessHours>($"api/shops/{shop}/business-hours/settings");
    public Task<WebBusinessHours> SaveBusinessHoursAsync(int shop, WebBusinessHours hours) => WriteAsync<WebBusinessHours>(HttpMethod.Put,$"api/shops/{shop}/business-hours/settings",hours);
    public Task<WebProductPage> ProductsAsync(int shop, int page, string? search, string? category = null) =>
        ReadAsync<WebProductPage>($"{Root(shop)}/api/catalog/items?pageIndex={page}&pageSize=12&includeUnpublished=false&name={Uri.EscapeDataString(search ?? "")}" +
            (string.IsNullOrWhiteSpace(category) ? "" : $"&category={Uri.EscapeDataString(category)}"));
    public Task<WebProduct> ProductAsync(int shop, int product) => ReadAsync<WebProduct>($"{Root(shop)}/api/catalog/items/{product}?includeUnpublished=false");
    public Task<WebShopSummary> ShopAsync(int shop) => ReadAsync<WebShopSummary>($"{Root(shop)}/api/shop");
    public Task<StoreCart> CartAsync(int shop) => ReadAsync<StoreCart>($"{Root(shop)}/commerce/cart");
    public Task<StoreBundleOption[]> BundlesAsync(int shop) => ReadAsync<StoreBundleOption[]>($"{Root(shop)}/commerce/bundles");
    public Task<StoreCart> ChangeAsync(int shop, StoreCartChange request) => WriteAsync<StoreCart>(HttpMethod.Put, $"{Root(shop)}/commerce/cart", request);
    public Task<StoreCart> CouponAsync(int shop, StoreCouponChange request) => WriteAsync<StoreCart>(HttpMethod.Put, $"{Root(shop)}/commerce/cart/coupon", request);
    public Task<decimal> GrantQuoteAsync(int shop, StoreTaskCouponQuote request) => WriteAsync<decimal>(HttpMethod.Post, $"{Root(shop)}/commerce/tasks/quote", request);
    public Task<StorePickupEntry> ValidatePickupAsync(int shop, StorePickupEntry request) => WriteAsync<StorePickupEntry>(HttpMethod.Post, $"{Root(shop)}/commerce/pickup/entry", request);
    public Task<StoreOrder> CheckoutAsync(int shop, StoreCheckoutRequest request) => WriteAsync<StoreOrder>(HttpMethod.Post, $"{Root(shop)}/commerce/checkout", request);
    public Task<RepeatPurchasePreview> RepeatPurchaseAsync(int shop, Guid order) =>
        ReadAsync<RepeatPurchasePreview>($"{Root(shop)}/commerce/orders/{order:D}/repeat-purchase");
    public Task<bool> AddRepeatPurchaseAsync(int shop, Guid order, RepeatPurchaseConfirmation input) =>
        WriteAsync<bool>(HttpMethod.Post, $"{Root(shop)}/commerce/orders/{order:D}/repeat-purchase", input);
    public Task<TradeReminderFeed> TradeRemindersAsync() =>
        ReadAsync<TradeReminderFeed>("api/trade-reminders", "WebPlatform");
    public Task<StoreOrder> OrderAsync(int shop, Guid request) =>
        ReadAsync<StoreOrder>($"{Root(shop)}/commerce/orders/{request:D}");
    public Task<List<StoreOrder>> OrdersAsync(int shop) => ReadAsync<List<StoreOrder>>($"{Root(shop)}/commerce/orders");
    public Task<StoreOrder> CancelAsync(int shop, Guid id) => WriteAsync<StoreOrder>(HttpMethod.Post, $"{Root(shop)}/commerce/orders/{id:D}/cancel", null);
    public Task<StoreOrder> ResumeAsync(int shop, Guid id) => WriteAsync<StoreOrder>(HttpMethod.Post, $"{Root(shop)}/commerce/payment/{id:D}", null);
    public Task<StoreOrder> CancelPickupAsync(int shop, Guid id) => WriteAsync<StoreOrder>(HttpMethod.Post, $"{Root(shop)}/commerce/pickup/{id:D}/cancel", null);
    public Task<StoreCouponGrant[]> WalletAsync(int shop) => ReadAsync<StoreCouponGrant[]>($"{Root(shop)}/commerce/coupons/history");
    public Task<StoreTaskCoupon[]> TaskWalletAsync(int shop) => ReadAsync<StoreTaskCoupon[]>($"{Root(shop)}/commerce/tasks/wallet");
    public Task<WebAddress[]> AddressesAsync() => ReadAsync<WebAddress[]>("api/identity/account/addresses", "WebIdentity");
    public Task<JsonElement> ProfileAsync() => ReadAsync<JsonElement>("connect/userinfo", "WebIdentity");
    public Task<JsonElement> SaveProfileAsync(WebProfileInput input) => WriteAsync<JsonElement>(HttpMethod.Post, "api/identity/account/profile",
        new { input.Nickname, input.Email, input.PhoneNumber }, "WebIdentityWrite");
    public Task<WebShop[]> HistoryShopsAsync() => ReadAsync<WebShop[]>("api/shops/directory?history=true");
    public Task<WebPrivateMessage[]> MessagesAsync(Guid? thread = null) => ReadAsync<WebPrivateMessage[]>(
        thread.HasValue ? $"api/messages/threads/{thread:D}" : "api/messages");
    public Task<WebMessageSettings> MessageSettingsAsync() => ReadAsync<WebMessageSettings>("api/messages/settings");
    public Task<WebMessageContacts> MessageContactsAsync() => ReadAsync<WebMessageContacts>("api/messages/contacts");
    public Task<WebMessageCardContact> MessageCardContactAsync(int? shop,Guid? district)=>ReadAsync<WebMessageCardContact>(shop.HasValue?$"api/messages/contact-targets/shops/{shop}":$"api/messages/contact-targets/districts/{district:D}");
    public Task<WebMessageFile> MessageFileAsync(Guid id) => ReadAsync<WebMessageFile>($"api/messages/attachments/{id:D}");
    public Task<bool> SendMessageAsync(WebSendMessage value) => WriteAsync<bool>(HttpMethod.Post, "api/messages", value);
    public Task<bool> ReplyMessageAsync(Guid parent, WebReplyMessage value) => WriteAsync<bool>(HttpMethod.Post, $"api/messages/{parent:D}/replies", value);
    public Task<WebUnreadMessages> ReadMessagesAsync(Guid thread) => WriteAsync<WebUnreadMessages>(HttpMethod.Put, $"api/messages/threads/{thread:D}/read", null);
    public Task<WebUnreadMessages> UnreadMessagesAsync() => ReadAsync<WebUnreadMessages>("api/messages/unread-count");

    public Task<eShop.Community.CommunityServiceSnapshot> CustomerCommunityServiceAsync() =>
        ReadAsync<eShop.Community.CommunityServiceSnapshot>("api/community-captains/customer-service", "WebPlatform");

    public Task<eShop.Community.CommunityDistrict> SubmitCustomerCommunityServiceAsync(Guid district, eShop.Community.CommunityCommand command) =>
        WriteAsync<eShop.Community.CommunityDistrict>(HttpMethod.Post, $"api/community-captains/customer-service/{district:D}", command, "WebPlatform");

    private Task<T> ReadAsync<T>(string path, string client = "WebCommerce") => SendAsync<T>(HttpMethod.Get, path, null, client);
    private Task<T> WriteAsync<T>(HttpMethod method, string path, object? value, string client = "WebCommerce") => SendAsync<T>(method, path, value, client);

    private async Task<HttpRequestMessage> RequestAsync(HttpMethod method, string path)
    {
        var http = accessor.HttpContext ?? throw new InvalidOperationException("商城请求须在当前网页请求中执行。");
        var token = await http.GetTokenAsync("access_token");
        if (string.IsNullOrWhiteSpace(token)) throw new WebWorkspaceException(HttpStatusCode.Unauthorized, "请先登录。");
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }
    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? value, string client)
    {
        var ct = accessor.HttpContext!.RequestAborted;
        using var request = await RequestAsync(method, path);
        if (value is not null) request.Content = JsonContent.Create(value);
        using var response = await clients.CreateClient(client).SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw await ErrorAsync(response, ct);
        try { return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new JsonException(); }
        catch (JsonException) { throw new WebWorkspaceException(HttpStatusCode.BadGateway, "服务返回的数据不完整，请刷新核对。"); }
    }

    public async Task<(byte[] Bytes, string Mime)> ImageAsync(int shop, int product)
    {
        using var request = await RequestAsync(HttpMethod.Get, $"{Root(shop)}/api/catalog/items/{product}/pic?includeUnpublished=false");
        using var response = await clients.CreateClient("WebCommerce").SendAsync(request, accessor.HttpContext!.RequestAborted);
        if (!response.IsSuccessStatusCode) throw await ErrorAsync(response, accessor.HttpContext.RequestAborted);
        var mime = response.Content.Headers.ContentType?.MediaType;
        if (mime is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif"))
            throw new WebWorkspaceException(HttpStatusCode.BadGateway, "图片格式暂不支持。");
        return (await response.Content.ReadAsByteArrayAsync(accessor.HttpContext.RequestAborted), mime);
    }

    private static async Task<WebWorkspaceException> ErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "登录已失效，请重新登录。", HttpStatusCode.Forbidden => "当前账号不能办理本店这项业务。",
            HttpStatusCode.NotFound => "记录不存在或已不可用。", HttpStatusCode.Conflict => "业务状态已变化，请刷新核对后重试。",
            _ => "服务暂不可用，请稍后重试。"
        };
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.String) message = root.GetString() ?? message;
            else if (root.ValueKind == JsonValueKind.Object)
                foreach (var key in new[] { "detail", "message", "title" })
                    if (root.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    { message = item.GetString()!; break; }
        }
        catch (JsonException) { }
        return new WebWorkspaceException(response.StatusCode, message.Length > 800 ? message[..800] : message);
    }
}
