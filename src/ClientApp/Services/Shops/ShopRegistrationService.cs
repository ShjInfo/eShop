using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService(
    HttpClient client, ISettingsService settings, IIdentityService identity,InstallationPackageCache installationCache=null, QuotaService quota=null) : IShopSupplierService, ICurrencySettingsService, IStoreCommerceService, IShopWorkspaceService, IHostedShopService, IShopRegistrationService, IShopApplicationService, IShopManagementService, ICustomerManagementService, IPlatformActivityService, IPlatformLogService, IPlatformMessageService, IShopApplicationLocationService, IShopReviewOptionsService, IShopInstallationService, IShopCategoryManagementService, IProductTagService, ICustomerRoleService, INearbyShopService
{
    public Task<eShop.Bundles.ShopBundle[]> GetBundlesAsync(int shopId, CancellationToken ct)
        => SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.ShopBundleArray, ct, $"api/hosted-shops/{shopId}/api/bundles");

    public Task<eShop.Bundles.ShopBundle> SaveBundleAsync(int shopId, eShop.Bundles.ShopBundle bundle, CancellationToken ct)
        => SendAsync(bundle.Id == 0 ? HttpMethod.Post : HttpMethod.Put, bundle.Id == 0 ? "" : $"/{bundle.Id}",
            JsonContent.Create(bundle, EShopJsonSerializerContext.Default.ShopBundle), EShopJsonSerializerContext.Default.ShopBundle,
            ct, $"api/hosted-shops/{shopId}/api/bundles");

    public async Task DeleteBundleAsync(int shopId, long id, CancellationToken ct)
        => await SendAsync(HttpMethod.Delete, $"/{id}", null, EShopJsonSerializerContext.Default.Boolean, ct, $"api/hosted-shops/{shopId}/api/bundles");

    public Task<eShop.Coupons.ShopCoupon[]> GetCouponsAsync(int shopId, CancellationToken ct)
        => SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.ShopCouponArray, ct, $"api/hosted-shops/{shopId}/api/coupons");

    public Task<eShop.Coupons.ShopCoupon> SaveCouponAsync(int shopId, eShop.Coupons.ShopCoupon coupon, CancellationToken ct)
        => SendAsync(coupon.Id == 0 ? HttpMethod.Post : HttpMethod.Put, coupon.Id == 0 ? "" : $"/{coupon.Id}",
            JsonContent.Create(coupon, EShopJsonSerializerContext.Default.ShopCoupon), EShopJsonSerializerContext.Default.ShopCoupon,
            ct, $"api/hosted-shops/{shopId}/api/coupons");

    public async Task DeleteCouponAsync(int shopId, long id, CancellationToken ct)
        => await SendAsync(HttpMethod.Delete, $"/{id}", null, EShopJsonSerializerContext.Default.Boolean, ct, $"api/hosted-shops/{shopId}/api/coupons");

    public Task<List<eShop.Suppliers.SupplierOption>> GetSupplierOptionsAsync(int shopId,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"/options",null,EShopJsonSerializerContext.Default.ListSupplierOption,ct,$"api/hosted-shops/{shopId}/api/catalog/suppliers");
    public Task<eShop.Suppliers.SupplierPage> GetSuppliersAsync(int shopId,string search,int page,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,$"?search={Uri.EscapeDataString(search??"")}&pageIndex={page}&pageSize=20",null,EShopJsonSerializerContext.Default.SupplierPage,ct,$"api/hosted-shops/{shopId}/api/catalog/suppliers");
    public Task<eShop.Suppliers.ShopSupplier> GetSupplierAsync(int shopId,long id,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,$"/{id}",null,EShopJsonSerializerContext.Default.ShopSupplier,ct,$"api/hosted-shops/{shopId}/api/catalog/suppliers");
    public Task<eShop.Suppliers.ShopSupplier> SaveSupplierAsync(int shopId,long? id,eShop.Suppliers.SaveSupplier request,CancellationToken ct)
        =>SendAsync(id.HasValue?HttpMethod.Put:HttpMethod.Post,id.HasValue?$"/{id}":"",JsonContent.Create(request,EShopJsonSerializerContext.Default.SaveSupplier),EShopJsonSerializerContext.Default.ShopSupplier,ct,$"api/hosted-shops/{shopId}/api/catalog/suppliers");
    public async Task DeleteSupplierAsync(int shopId,long id,long revision,CancellationToken ct)
        =>await SendAsync(HttpMethod.Delete,$"/{id}?revision={revision}",null,EShopJsonSerializerContext.Default.Boolean,ct,$"api/hosted-shops/{shopId}/api/catalog/suppliers");
    public async Task<eShop.Suppliers.SupplierDocumentUpdate> UploadSupplierDocumentAsync(int shopId,long id,string kind,long revision,string fileName,byte[] bytes,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Put,PublicUrl($"api/hosted-shops/{shopId}/api/catalog/suppliers/{id}/documents/{Uri.EscapeDataString(kind)}")){Content=new ByteArrayContent(bytes)};
        request.Headers.TryAddWithoutValidation("X-Supplier-Revision",revision.ToString(System.Globalization.CultureInfo.InvariantCulture));request.Headers.TryAddWithoutValidation("X-File-Name",Uri.EscapeDataString(fileName));
        var token=await identity.GetAuthTokenAsync();if(string.IsNullOrWhiteSpace(token))throw new InvalidOperationException("请先登录。");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);request.Headers.TryAddWithoutValidation("X-Machine-Id",settings.MachineId);
        using var response=await SendWithSessionRefreshAsync(request,token,ct);await EnsureSupplierResponseAsync(response,ct);
        return await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.SupplierDocumentUpdate,ct)??throw new InvalidOperationException("资质材料上传失败。");
    }
    public async Task<SupplierDocumentContent> GetSupplierDocumentAsync(int shopId,long id,string kind,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,PublicUrl($"api/hosted-shops/{shopId}/api/catalog/suppliers/{id}/documents/{Uri.EscapeDataString(kind)}"));
        var token=await identity.GetAuthTokenAsync();if(string.IsNullOrWhiteSpace(token))throw new InvalidOperationException("请先登录。");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);request.Headers.TryAddWithoutValidation("X-Machine-Id",settings.MachineId);
        using var response=await SendWithSessionRefreshAsync(request,token,ct);await EnsureSupplierResponseAsync(response,ct);
        return new(await response.Content.ReadAsByteArrayAsync(ct),response.Content.Headers.ContentType?.MediaType??"application/octet-stream");
    }
    private static async Task EnsureSupplierResponseAsync(HttpResponseMessage response,CancellationToken ct)
    {
        if(response.IsSuccessStatusCode)return;var message=$"供货商资料操作失败（HTTP {(int)response.StatusCode}）。";
        try{using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));if(json.RootElement.TryGetProperty("detail",out var detail))message=detail.GetString()??message;}catch(JsonException){}
        throw new InvalidOperationException(message);
    }
    public async Task<eShop.CurrencyDisplay.CurrencyDisplayConfiguration> GetCurrencyDisplayAsync(CancellationToken ct)
    {
        using var response=await client.GetAsync(PublicUrl("api/currency-display"),ct);response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.CurrencyDisplayConfiguration,ct)??throw new InvalidOperationException("货币配置加载失败。");
    }
    public Task<eShop.CurrencyDisplay.CurrencyDisplayConfiguration> SaveCurrencyDisplayAsync(eShop.CurrencyDisplay.SaveCurrencyDisplay request,CancellationToken ct)
        =>SendAsync(HttpMethod.Put,"",JsonContent.Create(request,EShopJsonSerializerContext.Default.SaveCurrencyDisplay),EShopJsonSerializerContext.Default.CurrencyDisplayConfiguration,ct,"api/platform/currency-display");
    public Task<eShop.CurrencyDisplay.ShopCurrencyDisplay> GetShopCurrencyDisplayAsync(int shopId,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"",null,EShopJsonSerializerContext.Default.ShopCurrencyDisplay,ct,$"api/shops/{shopId}/currency-display");
    public Task<eShop.CurrencyDisplay.ShopCurrencyDisplay> ResetShopCurrencyDisplayAsync(int shopId,CancellationToken ct)
        =>SendAsync(HttpMethod.Delete,"",null,EShopJsonSerializerContext.Default.ShopCurrencyDisplay,ct,$"api/shops/{shopId}/currency-display");
    public Task<eShop.CurrencyDisplay.LatestCurrencyRates> FetchLatestCurrencyRatesAsync(string[] codes,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/latest-rates",JsonContent.Create(new eShop.CurrencyDisplay.FetchCurrencyRates(codes),EShopJsonSerializerContext.Default.FetchCurrencyRates),EShopJsonSerializerContext.Default.LatestCurrencyRates,ct,"api/platform/currency-display");
    public Task<eShop.CurrencyDisplay.ShopCurrencyDisplay> SetShopCurrencyDisplayAsync(int shopId,string code,CancellationToken ct)
        =>SendAsync(HttpMethod.Put,"",JsonContent.Create(new eShop.CurrencyDisplay.SelectShopCurrency(code),EShopJsonSerializerContext.Default.SelectShopCurrency),EShopJsonSerializerContext.Default.ShopCurrencyDisplay,ct,$"api/shops/{shopId}/currency-display");
    public Task<List<ShopDirectoryEntry>> GetCheckoutStoresAsync(CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"?history=true",null,EShopJsonSerializerContext.Default.ListShopDirectoryEntry,ct,"api/shops/directory");
    public Task<eShop.StoreCommerce.StoreAttributeDefinition[]> GetAttributeDefinitionsAsync(int shopId, CancellationToken ct)
        => SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.StoreAttributeDefinitionArray,
            ct, $"api/hosted-shops/{shopId}/api/attribute-definitions");

    public Task<eShop.StoreCommerce.StoreAttributeDefinition> SaveAttributeDefinitionAsync(int shopId, long? id, eShop.StoreCommerce.StoreAttributeInput input, CancellationToken ct)
        => SendAsync(id.HasValue ? HttpMethod.Put : HttpMethod.Post, id.HasValue ? $"/{id}" : "",
            JsonContent.Create(input, EShopJsonSerializerContext.Default.StoreAttributeInput),
            EShopJsonSerializerContext.Default.StoreAttributeDefinition, ct, $"api/hosted-shops/{shopId}/api/attribute-definitions");

    public async Task DeleteAttributeDefinitionAsync(int shopId, long id, CancellationToken ct)
        => await SendAsync(HttpMethod.Delete, $"/{id}", null, EShopJsonSerializerContext.Default.Boolean,
            ct, $"api/hosted-shops/{shopId}/api/attribute-definitions");

    public Task<eShop.StoreCommerce.StoreReviewPage> GetProductReviewsAsync(int shopId, int productId, int page, CancellationToken ct)
        => SendAsync(HttpMethod.Get, $"/products/{productId}/reviews?page={page}", null,
            EShopJsonSerializerContext.Default.StoreReviewPage, ct, $"api/hosted-shops/{shopId}/commerce");

    public async Task<eShop.StoreCommerce.StoreReviewPage> GetPublicProductReviewsAsync(int shopId,int productId,int page,CancellationToken ct)
    {
        using var response=await client.GetAsync(PublicUrl($"api/public/mall/shops/{shopId}/products/{productId}/reviews?page={page}"),ct);
        await EnsureSupplierResponseAsync(response,ct);
        return await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.StoreReviewPage,ct)
            ?? throw new InvalidOperationException("商品评价暂时无法读取。");
    }

    public Task<eShop.StoreCommerce.StoreReviewPage> GetManagedReviewsAsync(int shopId, int page, CancellationToken ct,
        string productName, int? rating, bool? replied, DateTimeOffset? from, DateTimeOffset? until, bool oldestFirst, int pageSize)
        => SendAsync(HttpMethod.Get, $"?page={page}&pageSize={pageSize}&productName={Uri.EscapeDataString(productName ?? "")}"
            + (rating.HasValue ? $"&rating={rating.Value}" : "")
            + (replied is { } hasReply ? (hasReply ? "&replied=true" : "&replied=false") : "")
            + (from is { } start ? $"&from={Uri.EscapeDataString(start.ToString("O"))}" : "")
            + (until is { } end ? $"&until={Uri.EscapeDataString(end.ToString("O"))}" : "")
            + (oldestFirst ? "&oldestFirst=true" : ""), null,
            EShopJsonSerializerContext.Default.StoreReviewPage, ct, $"api/hosted-shops/{shopId}/api/reviews");

    public Task<eShop.StoreCommerce.StoreProductReview> SaveReviewReplyAsync(int shopId, Guid reviewId, eShop.StoreCommerce.StoreReviewReplyInput reply, CancellationToken ct)
        => SendAsync(HttpMethod.Put, $"/{reviewId}/reply", JsonContent.Create(reply, EShopJsonSerializerContext.Default.StoreReviewReplyInput),
            EShopJsonSerializerContext.Default.StoreProductReview, ct, $"api/hosted-shops/{shopId}/api/reviews");

    public Task<eShop.StoreCommerce.StoreProductReview> DeleteReviewReplyAsync(int shopId, Guid reviewId, CancellationToken ct)
        => SendAsync(HttpMethod.Delete, $"/{reviewId}/reply", null,
            EShopJsonSerializerContext.Default.StoreProductReview, ct, $"api/hosted-shops/{shopId}/api/reviews");

    public Task<eShop.StoreCommerce.StoreProductReview> SaveProductReviewAsync(int shopId, int productId, eShop.StoreCommerce.StoreReviewInput review, CancellationToken ct)
        => SendAsync(HttpMethod.Put, $"/products/{productId}/reviews", JsonContent.Create(review, EShopJsonSerializerContext.Default.StoreReviewInput),
            EShopJsonSerializerContext.Default.StoreProductReview, ct, $"api/hosted-shops/{shopId}/commerce");

    public async Task<eShop.StoreCommerce.StoreCart> GetStoreCartAsync(int shopId,CancellationToken ct)
        => CartPictures(shopId,await SendAsync(HttpMethod.Get,"/cart",null,EShopJsonSerializerContext.Default.StoreCart,ct,$"api/hosted-shops/{shopId}/commerce"));
    public async Task<eShop.StoreCommerce.StoreCart> ChangeStoreCartAsync(int shopId,eShop.StoreCommerce.StoreCartChange change,CancellationToken ct)
        => CartPictures(shopId,await SendAsync(HttpMethod.Put,"/cart",JsonContent.Create(change,EShopJsonSerializerContext.Default.StoreCartChange),EShopJsonSerializerContext.Default.StoreCart,ct,$"api/hosted-shops/{shopId}/commerce"));
    private eShop.StoreCommerce.StoreCart CartPictures(int shopId,eShop.StoreCommerce.StoreCart cart) => cart with {
        Items=cart.Items.Select(line=>line with {PictureUrl=StoreProductPicture(shopId,line.ProductId,line.Components)}).ToList() };
    private string StoreProductPicture(int shopId,int productId,eShop.StoreCommerce.StoreBundleComponent[] components)
        => (productId>0?productId:components.FirstOrDefault()?.ProductId) is >0 and var id
            ? PublicUrl($"api/hosted-shops/{shopId}/api/catalog/items/{id}/pic") : null;
    public async Task<eShop.StoreCommerce.StoreBundleOption[]> GetStoreBundleOptionsAsync(int shopId,CancellationToken ct)
    {using var response=await client.GetAsync(PublicUrl($"api/public/mall/shops/{shopId}/bundles"),ct);response.EnsureSuccessStatusCode();return await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.StoreBundleOptionArray,ct)??[];}
    public Task<Guid> CreateTaskInviteAsync(int shopId,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/tasks/invite",null,EShopJsonSerializerContext.Default.Guid,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<bool> BindTaskInviteAsync(int shopId,Guid code,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,$"/tasks/invite/{code:D}",null,EShopJsonSerializerContext.Default.Boolean,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<eShop.StoreCommerce.StoreTaskStatus[]> GetTasksAsync(int shopId,bool signIn,CancellationToken ct)
        =>SendAsync(signIn?HttpMethod.Post:HttpMethod.Get,signIn?"/tasks/sign-in":"/tasks",null,
            EShopJsonSerializerContext.Default.StoreTaskStatusArray,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<eShop.StoreCommerce.StoreTaskCoupon[]> GetTaskWalletAsync(int shopId,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"/tasks/wallet",null,EShopJsonSerializerContext.Default.StoreTaskCouponArray,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<decimal> QuoteTaskCouponAsync(int shopId,eShop.StoreCommerce.StoreTaskCouponQuote quote,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/tasks/quote",JsonContent.Create(quote,EShopJsonSerializerContext.Default.StoreTaskCouponQuote),
            EShopJsonSerializerContext.Default.Decimal,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<eShop.StoreCommerce.StoreCouponGrant[]> GetClaimedCouponsAsync(int shopId,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"/coupons",null,EShopJsonSerializerContext.Default.StoreCouponGrantArray,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<eShop.StoreCommerce.StoreCouponGrant[]> GetCouponWalletAsync(int shopId,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"/coupons/history",null,EShopJsonSerializerContext.Default.StoreCouponGrantArray,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<eShop.StoreCommerce.StoreCouponGrant> ClaimStoreCouponAsync(int shopId,eShop.StoreCommerce.StoreCouponClaim claim,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/coupons/claim",JsonContent.Create(claim,EShopJsonSerializerContext.Default.StoreCouponClaim),
            EShopJsonSerializerContext.Default.StoreCouponGrant,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<eShop.StoreCommerce.StoreCart> ChangeStoreCouponAsync(int shopId,eShop.StoreCommerce.StoreCouponChange change,CancellationToken ct)
        =>SendAsync(HttpMethod.Put,"/cart/coupon",JsonContent.Create(change,EShopJsonSerializerContext.Default.StoreCouponChange),EShopJsonSerializerContext.Default.StoreCart,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<eShop.StoreCommerce.StoreOrder> SubmitStoreOrderAsync(int shopId,eShop.StoreCommerce.StoreCheckoutRequest request,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/checkout",JsonContent.Create(request,EShopJsonSerializerContext.Default.StoreCheckoutRequest),EShopJsonSerializerContext.Default.StoreOrder,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<eShop.StoreCommerce.StorePickupEntry> ValidatePickupEntryAsync(int shop,eShop.StoreCommerce.StorePickupEntry request,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/pickup/entry",JsonContent.Create(request,EShopJsonSerializerContext.Default.StorePickupEntry),EShopJsonSerializerContext.Default.StorePickupEntry,ct,$"api/hosted-shops/{shop}/commerce");
    public Task<eShop.StoreCommerce.StorePickupEntry> RotatePickupEntryAsync(int shop,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/pickup/entry/rotate",null,EShopJsonSerializerContext.Default.StorePickupEntry,ct,$"api/hosted-shops/{shop}/commerce");
    public Task<eShop.StoreCommerce.StorePickupProduct> FindPickupProductAsync(int shop,eShop.StoreCommerce.StorePickupBarcode request,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/pickup/product",JsonContent.Create(request,EShopJsonSerializerContext.Default.StorePickupBarcode),EShopJsonSerializerContext.Default.StorePickupProduct,ct,$"api/hosted-shops/{shop}/commerce");
    public Task<eShop.StoreCommerce.StoreOrder> CancelPaidPickupAsync(int shop,Guid id,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,$"/pickup/{id:D}/cancel",null,EShopJsonSerializerContext.Default.StoreOrder,ct,$"api/hosted-shops/{shop}/commerce");
    public Task<eShop.StoreCommerce.StoreOrder> ResumeStorePaymentAsync(int shopId,Guid requestId,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,$"/payment/{requestId}",null,EShopJsonSerializerContext.Default.StoreOrder,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<eShop.StoreCommerce.StorePointsAccount> GetStorePointsAsync(int shopId,CancellationToken ct)=>SendAsync(HttpMethod.Get,"/points",null,EShopJsonSerializerContext.Default.StorePointsAccount,ct,$"api/hosted-shops/{shopId}/commerce");
    internal Task<eShop.StoreCommerce.RepeatPurchasePreview> ReadRepeatPurchaseAsync(int shop, Guid order, CancellationToken ct)
        => SendAsync(HttpMethod.Get, $"/orders/{order:D}/repeat-purchase", null,
            EShopJsonSerializerContext.Default.RepeatPurchasePreview, ct, $"api/hosted-shops/{shop}/commerce", shopOperation: true);

    internal Task<bool> AddRepeatPurchaseAsync(int shop, Guid order, eShop.StoreCommerce.RepeatPurchaseConfirmation input, CancellationToken ct)
        => SendAsync(HttpMethod.Post, $"/orders/{order:D}/repeat-purchase",
            JsonContent.Create(input, EShopJsonSerializerContext.Default.RepeatPurchaseConfirmation),
            EShopJsonSerializerContext.Default.Boolean, ct, $"api/hosted-shops/{shop}/commerce", shopOperation: true);

    internal Task<eShop.StoreCommerce.PickupSchedule> DecidePickupScheduleAsync(int shop, Guid id,
        eShop.StoreCommerce.PickupRescheduleDecision input, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/orders/{id:D}/pickup-reschedule",
            JsonContent.Create(input, EShopJsonSerializerContext.Default.PickupRescheduleDecision),
            EShopJsonSerializerContext.Default.PickupSchedule, ct, $"api/hosted-shops/{shop}/commerce", shopOperation: true);

    internal Task<eShop.StoreCommerce.TradeReminderFeed> GetTradeRemindersAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.TradeReminderFeed, ct, "api/trade-reminders");

    internal Task<eShop.StoreCommerce.StoreOrder> GetTradeReminderOrderAsync(int shop, Guid id, CancellationToken ct)
        => SendAsync(HttpMethod.Get, $"/orders/{id:D}", null, EShopJsonSerializerContext.Default.StoreOrder, ct, $"api/hosted-shops/{shop}/commerce");

    public async Task<List<eShop.StoreCommerce.StoreOrder>> GetStoreOrdersAsync(int shopId,CancellationToken ct)
    {
        var orders = await SendAsync(HttpMethod.Get,"/orders",null,EShopJsonSerializerContext.Default.ListStoreOrder,ct,$"api/hosted-shops/{shopId}/commerce");
        return orders.Select(order => order with { Items = order.Items.Select(item => item with {
            PictureUrl = StoreProductPicture(shopId,item.ProductId,item.Components)
        }).ToList() }).ToList();
    }
    public Task<eShop.StoreCommerce.StoreOrder> CancelStoreOrderAsync(int shopId,Guid requestId,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,$"/orders/{requestId}/cancel",null,EShopJsonSerializerContext.Default.StoreOrder,ct,$"api/hosted-shops/{shopId}/commerce");
    public Task<List<ShopDirectoryEntry>> GetStoreDirectoryAsync(bool owned,CancellationToken ct) =>
        ReadDirectoryAsync($"?owned={owned.ToString().ToLowerInvariant()}", ct);
    public Task<List<ShopDirectoryEntry>> SearchStoreDirectoryAsync(string search,CancellationToken ct)
    {
        var term=search?.Trim();
        return string.IsNullOrEmpty(term)
            ? GetStoreDirectoryAsync(false,ct)
            : ReadDirectoryAsync($"?owned=false&search={Uri.EscapeDataString(term)}",ct);
    }
    public async Task<ShopDirectoryEntry> GetStoreDirectoryEntryAsync(int shopId, CancellationToken ct) =>
        (await ReadDirectoryAsync($"?shopId={shopId}", ct)).FirstOrDefault(row => row.Id == shopId);
    public async Task<ShopDirectoryEntry?> GetPublicStoreDirectoryEntryAsync(int shopId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(shopId);
        using var response=await client.GetAsync(PublicUrl($"api/public/cards/shops/{shopId}"),ct);
        if(response.StatusCode==HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();
        var shop=await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.ShopDirectoryEntry,ct);
        if(shop is null||shop.Id!=shopId)throw new InvalidOperationException("店铺公开资料无效，请稍后重试。");
        return shop with { CanManage=false,IsStaff=false,Role=null };
    }
    private async Task<List<ShopDirectoryEntry>> ReadDirectoryAsync(string query, CancellationToken ct)
    {
        var entries = await SendAsync(HttpMethod.Get, query, null,
            EShopJsonSerializerContext.Default.ListShopDirectoryEntry, ct, "api/shops/directory");
        return entries.Select(shop => shop with
        {
            CoverImageUrl = shop.CoverImageUrl == $"/platform-admin-api/api/shops/{shop.Id}/cover"
                ? PublicUrl($"api/shops/{shop.Id}/cover")
                : null
        }).ToList();
    }
    public Task<ShopMetadataFacetPage> GetShopMetadataAsync(int shopId,string kind,string search,int pageIndex,int pageSize,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,$"?search={Uri.EscapeDataString(search??"")}&pageIndex={pageIndex}&pageSize={pageSize}",null,
            EShopJsonSerializerContext.Default.ShopMetadataFacetPage,ct,$"api/hosted-shops/{shopId}/api/catalog/metadata/{Uri.EscapeDataString(kind)}");
    public Task<ShopMetadataFacet> SaveShopMetadataAsync(int shopId,string kind,long? id,string name,CancellationToken ct)
        =>SaveShopMetadataAsync(shopId,kind,id,name,null,ct);
    public Task<ShopMetadataFacet> SaveShopMetadataAsync(int shopId,string kind,long? id,string name,long? parentId,CancellationToken ct)
        =>SendAsync(id.HasValue?HttpMethod.Put:HttpMethod.Post,id.HasValue?$"/{id.Value}":"",
            JsonContent.Create(new ShopMetadataEdit(name,parentId),EShopJsonSerializerContext.Default.ShopMetadataEdit),
            EShopJsonSerializerContext.Default.ShopMetadataFacet,ct,$"api/hosted-shops/{shopId}/api/catalog/metadata/{Uri.EscapeDataString(kind)}");
    public Task<ShopCategoryCopyResult> CopyShopCategoryTreeAsync(int shopId,ShopCategoryCopyRequest request,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/copy-tree",JsonContent.Create(request,EShopJsonSerializerContext.Default.ShopCategoryCopyRequest),EShopJsonSerializerContext.Default.ShopCategoryCopyResult,ct,$"api/hosted-shops/{shopId}/api/catalog/metadata/categories");
    public async Task DeleteShopMetadataAsync(int shopId,string kind,long id,CancellationToken ct)
        =>await SendAsync(HttpMethod.Delete,$"/{id}",null,EShopJsonSerializerContext.Default.Boolean,ct,$"api/hosted-shops/{shopId}/api/catalog/metadata/{Uri.EscapeDataString(kind)}");
    public async Task<byte[]> GetStoreProductPhotoAsync(int shopId,int productId,bool management,CancellationToken ct)
    {
        if(!management){using var photo=await client.GetAsync(PublicUrl($"api/shops/{shopId}/local-discovery/image/{productId}"),ct);if(photo.StatusCode==HttpStatusCode.NotFound)return null;photo.EnsureSuccessStatusCode();return await photo.Content.ReadAsByteArrayAsync(ct);}
        using var request=new HttpRequestMessage(HttpMethod.Get,PublicUrl($"api/hosted-shops/{shopId}/api/catalog/items/{productId}/pic?includeUnpublished={management.ToString().ToLowerInvariant()}"));
        var token=await identity.GetAuthTokenAsync();request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        request.Headers.TryAddWithoutValidation("X-Machine-Id",settings.MachineId);
        using var response=await SendWithSessionRefreshAsync(request,token,ct);
        if(response.StatusCode==HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }
    public Task<List<ProductGalleryImage>> GetProductGalleryAsync(int shopId,int productId,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"",null,EShopJsonSerializerContext.Default.ListProductGalleryImage,ct,$"api/hosted-shops/{shopId}/api/catalog/items/{productId}/images");
    public async Task<List<ProductGalleryImage>> GetPublishedProductGalleryAsync(int shopId,int productId,CancellationToken ct)
    {using var response=await client.GetAsync(PublicUrl($"api/public/mall/shops/{shopId}/products/{productId}"),ct);response.EnsureSuccessStatusCode();using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));return json.RootElement.TryGetProperty("images",out var images)?images.Deserialize(EShopJsonSerializerContext.Default.ListProductGalleryImage)??[]:[];}
    public async Task<byte[]> GetPublishedProductGalleryPhotoAsync(int shopId,int productId,Guid imageKey,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,PublicUrl($"api/shops/{shopId}/local-discovery/image/{productId}/{imageKey}"));
        using var response=await client.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();return await response.Content.ReadAsByteArrayAsync(ct);
    }
    public async Task<byte[]> GetProductGalleryPhotoAsync(int shopId,int productId,Guid imageKey,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,PublicUrl($"api/hosted-shops/{shopId}/api/catalog/items/{productId}/images/{imageKey}"));
        var token=await identity.GetAuthTokenAsync();request.Headers.Authorization=new("Bearer",token);request.Headers.TryAddWithoutValidation("X-Machine-Id",settings.MachineId);
        using var response=await SendWithSessionRefreshAsync(request,token,ct);response.EnsureSuccessStatusCode();return await response.Content.ReadAsByteArrayAsync(ct);
    }
    public async Task UploadProductGalleryPhotoAsync(int shopId,int productId,Guid imageKey,byte[] bytes,CancellationToken ct)
    {
        if(bytes.Length>10*1024*1024)throw new InvalidOperationException("每张图片不能超过 10 MB。");
        using var request=new HttpRequestMessage(HttpMethod.Put,PublicUrl($"api/hosted-shops/{shopId}/api/catalog/items/{productId}/images/{imageKey}")){Content=new ByteArrayContent(bytes)};
        request.Content.Headers.ContentType=new("application/octet-stream");
        var token=await identity.GetAuthTokenAsync();request.Headers.Authorization=new("Bearer",token);request.Headers.TryAddWithoutValidation("X-Machine-Id",settings.MachineId);
        using var response=await SendWithSessionRefreshAsync(request,token,ct);response.EnsureSuccessStatusCode();
    }
    public async Task SaveProductGalleryAsync(int shopId,int productId,ProductGallerySelection selection,CancellationToken ct)
        =>await SendAsync(HttpMethod.Put,"",JsonContent.Create(selection,EShopJsonSerializerContext.Default.ProductGallerySelection),EShopJsonSerializerContext.Default.Boolean,ct,$"api/hosted-shops/{shopId}/api/catalog/items/{productId}/images");
    public async Task<byte[]> GetPlatformTemplatePhotoAsync(int templateId,CancellationToken ct)
    {
        if(templateId<=0)throw new ArgumentOutOfRangeException(nameof(templateId));
        var endpoint=settings.GatewayCatalogEndpointBase?.TrimEnd('/');
        if(string.IsNullOrWhiteSpace(endpoint))throw new InvalidOperationException("平台商品地址未配置。");
        using var request=new HttpRequestMessage(HttpMethod.Get,$"{endpoint}/api/catalog/items/{templateId}/pic?api-version=2.0");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.StatusCode==HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();
        const int limit=10*1024*1024;
        if(response.Content.Headers.ContentLength>limit)throw new InvalidOperationException("模板图片不能超过 10 MB。");
        await using var input=await response.Content.ReadAsStreamAsync(ct);
        using var output=new MemoryStream();var buffer=new byte[81920];int count;
        while((count=await input.ReadAsync(buffer,ct))>0)
        {
            if(output.Length+count>limit)throw new InvalidOperationException("模板图片不能超过 10 MB。");
            output.Write(buffer,0,count);
        }
        if(output.Length==0)throw new InvalidOperationException("模板图片内容为空，请稍后重试。");
        return output.ToArray();
    }
    public async Task UploadStoreProductPhotoAsync(int shopId,int productId,byte[] bytes,CancellationToken ct)
    {
        if(bytes.Length>10*1024*1024)throw new InvalidOperationException("商品图片不能超过 10 MB。");
        using var request=new HttpRequestMessage(HttpMethod.Put,PublicUrl($"api/hosted-shops/{shopId}/api/catalog/items/{productId}/pic")){Content=new ByteArrayContent(bytes)};
        request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add("X-Image-Variant","catalog");request.Headers.TryAddWithoutValidation("X-Machine-Id",settings.MachineId);
        var token=await identity.GetAuthTokenAsync();request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        using var response=await SendWithSessionRefreshAsync(request,token,ct);
        if(!response.IsSuccessStatusCode)throw new InvalidOperationException("商品图片上传失败，请确认图片格式及本店管理权限。");
    }
    public async Task<ShopPublicNavigation> GetPublicShopNavigationAsync(int shopId,CancellationToken ct)
    {
        using var response=await client.GetAsync(PublicUrl($"api/public/mall/shops/{shopId}/navigation"),ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.ShopPublicNavigation,ct)??new([],[]);
    }
    public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct)
        =>GetStoreProductsAsync(shopId,management,page,search,ct,null);
    public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published)
        =>GetStoreProductsAsync(shopId,management,page,search,ct,published,null,null,null);
    public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published,string category,string brand,string tag)
        =>GetStoreProductsAsync(shopId,management,page,search,ct,published,category,brand,tag,null);
    public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published,string category,string brand,string tag,int? productId)
        =>GetStoreProductsAsync(shopId,management,page,search,ct,published,category,brand,tag,productId,null);
    public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published,string category,string brand,string tag,int? productId,long? supplierId)
        =>!management?ReadPublicStoreProductsAsync(shopId,page,search,category,brand,productId,ct):SendAsync(HttpMethod.Get,$"?pageIndex={page}&pageSize=20&includeUnpublished={management.ToString().ToLowerInvariant()}&name={Uri.EscapeDataString(search??"")}"+(published.HasValue?$"&published={published.Value.ToString().ToLowerInvariant()}":"")
            +(category is not null?$"&category={Uri.EscapeDataString(category)}":"")+(brand is not null?$"&brand={Uri.EscapeDataString(brand)}":"")+(tag is not null?$"&tag={Uri.EscapeDataString(tag)}":"")+(productId.HasValue?$"&productId={productId.Value}":"")+(supplierId.HasValue?$"&supplierId={supplierId.Value}":""),null,EShopJsonSerializerContext.Default.ShopProductPage,ct,$"api/hosted-shops/{shopId}/api/catalog/items");
    private async Task<ShopProductPage> ReadPublicStoreProductsAsync(int shop,int page,string search,string category,string brand,int? product,CancellationToken ct){
        var url=PublicUrl($"api/public/mall/shops/{shop}/catalog?pageIndex={page}&pageSize=20&name={Uri.EscapeDataString(search??"")}"+(category is null?"":$"&category={Uri.EscapeDataString(category)}")+(brand is null?"":$"&brand={Uri.EscapeDataString(brand)}")+(product.HasValue?$"&productId={product.Value}":""));
        using var response=await client.GetAsync(url,ct);response.EnsureSuccessStatusCode();return await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.ShopProductPage,ct)??throw new InvalidOperationException("本店商品暂时无法读取。");
    }
    public Task<ShopProductCapabilities> GetProductCapabilitiesAsync(int shopId, CancellationToken ct)
        => SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.ShopProductCapabilities, ct,
            $"api/hosted-shops/{shopId}/api/shop/capabilities");
    public Task<ShopProduct> SaveStoreProductAsync(int shopId,ShopProduct product,CancellationToken ct)
        =>SendAsync(product.Id==0?HttpMethod.Post:HttpMethod.Put,product.Id==0?"":$"/{product.Id}",JsonContent.Create(product,EShopJsonSerializerContext.Default.ShopProduct),EShopJsonSerializerContext.Default.ShopProduct,ct,$"api/hosted-shops/{shopId}/api/catalog/items");
    public async Task DeleteStoreProductAsync(int shopId,int productId,CancellationToken ct)
        =>await SendAsync(HttpMethod.Delete,$"/{productId}",null,EShopJsonSerializerContext.Default.Boolean,ct,$"api/hosted-shops/{shopId}/api/catalog/items");
    public async Task UnpublishStoreProductAsync(int shopId,int productId,CancellationToken ct)
        =>await SendAsync(HttpMethod.Post,$"/{productId}/unpublish",null,EShopJsonSerializerContext.Default.Boolean,ct,$"api/hosted-shops/{shopId}/api/catalog/items");
    public async Task PublishStoreProductAsync(int shopId,int productId,CancellationToken ct)
        =>await SendAsync(HttpMethod.Post,$"/{productId}/publish",null,EShopJsonSerializerContext.Default.Boolean,ct,$"api/hosted-shops/{shopId}/api/catalog/items");
    public async Task CheckHostedShopAsync(int shopId,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,PublicUrl($"api/hosted-shops/{shopId}/health"));
        var token=await identity.GetAuthTokenAsync();
        if(string.IsNullOrWhiteSpace(token))throw new InvalidOperationException("请先登录。");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        request.Headers.TryAddWithoutValidation("X-Machine-Id",settings.MachineId);
        using var response=await SendWithSessionRefreshAsync(request,token,ct);
        if(!response.IsSuccessStatusCode)throw new InvalidOperationException("店铺服务尚未就绪或连接失败，请刷新状态后重试；持续失败请联系平台。");
        using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if(json.RootElement.GetProperty("shopId").GetInt32()!=shopId||json.RootElement.GetProperty("status").GetString()!="Healthy")
            throw new InvalidOperationException("店铺服务返回的身份不匹配，请联系平台。");
    }
    public Task<List<CustomerRoleSummary>> GetCustomerRolesAsync(CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"",null,EShopJsonSerializerContext.Default.ListCustomerRoleSummary,ct,"api/platform/customer-roles");
    public Task<ProductTagPage> GetProductTagsAsync(string search,int page,int pageSize,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,$"?search={Uri.EscapeDataString(search??"")}&page={page}&pageSize={pageSize}",null,
            EShopJsonSerializerContext.Default.ProductTagPage,ct,"api/platform/product-tags");
    public Task<List<ManagedShopCategory>> GetShopCategoriesAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get,"/",null,EShopJsonSerializerContext.Default.ListManagedShopCategory,ct,"api/platform/shop-categories");
    public Task<ManagedShopCategory> UpdateShopCategoryAsync(int id,UpdateShopCategory request,CancellationToken ct)
        => SendAsync(HttpMethod.Put,$"/{id}",JsonContent.Create(request,EShopJsonSerializerContext.Default.UpdateShopCategory),EShopJsonSerializerContext.Default.ManagedShopCategory,ct,"api/platform/shop-categories");

    public async Task<CachedCommonInstallation> DownloadCommonInstallationAsync(CancellationToken ct)
    {
        var release=await client.GetFromJsonAsync(PublicUrl("api/shop-installation/releases/current"),EShopJsonSerializerContext.Default.InstallationRelease,ct)
            ??throw new InvalidOperationException("未找到可下载的通用安装包。");
        var cache=installationCache??new InstallationPackageCache(Path.Combine(FileSystem.CacheDirectory,"common-installers"));
        return await cache.GetAsync(release,async(output,token)=>
        {
            using var response=await client.GetAsync(PublicUrl($"api/shop-installation/releases/{release.Id}/package"),HttpCompletionOption.ResponseHeadersRead,token);
            response.EnsureSuccessStatusCode();
            await using var input=await response.Content.ReadAsStreamAsync(token);
            var buffer=new byte[81920];long length=0;int count;
            while((count=await input.ReadAsync(buffer,token))>0)
            {
                length+=count;if(length>release.Length)throw new InvalidOperationException("通用安装包大小与发布信息不符。");
                await output.WriteAsync(buffer.AsMemory(0,count),token);
            }
        },ct);
    }
    public async Task<ShopInstallationFile> DownloadInstallationConfigurationAsync(Guid applicationId,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,PublicUrl($"api/shop-applications/{applicationId}/installation-config"));
        var token=await identity.GetAuthTokenAsync();
        if(string.IsNullOrWhiteSpace(token))throw new InvalidOperationException("请先登录。");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        request.Headers.TryAddWithoutValidation("X-Machine-Id",settings.MachineId);
        using var response=await SendWithSessionRefreshAsync(request,token,ct);
        if(!response.IsSuccessStatusCode)
        {
            var message="配置文件领取失败，请确认申请已通过且账号为本店申请人。";
            try{using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if(json.RootElement.TryGetProperty("detail",out var detail))message=detail.GetString()??message;}catch(JsonException){}
            throw new InvalidOperationException(message);
        }
        if(response.Content.Headers.ContentType?.MediaType!="application/json")throw new InvalidOperationException("服务未返回有效的店铺配置文件。");
        var name=response.Content.Headers.ContentDisposition?.FileNameStar??response.Content.Headers.ContentDisposition?.FileName?.Trim('"')??"shop-installation.json";
        return new(Path.GetFileName(name),await response.Content.ReadAsByteArrayAsync(ct));
    }
    public Task<ShopReviewOptions> GetShopReviewOptionsAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get,"/review-options",null,EShopJsonSerializerContext.Default.ShopReviewOptions,ct,"api/platform/shop-applications");
    public Task<ApplicationReviewIssues> GetApplicationReviewIssuesAsync(Guid id,CancellationToken ct)
        => SendAsync(HttpMethod.Get,$"/{id}/review-issues",null,EShopJsonSerializerContext.Default.ApplicationReviewIssues,ct,"api/platform/shop-applications");
    public Task<ShopApplicationSummary> ChangeApplicationLocationAsync(Guid id,ChangeApplicationLocation request,CancellationToken ct)
        => SendAsync(HttpMethod.Put,$"/{id}/location",JsonContent.Create(request,EShopJsonSerializerContext.Default.ChangeApplicationLocation),EShopJsonSerializerContext.Default.ShopApplicationSummary,ct,"api/platform/shop-applications");
    public Task<List<PlatformMessage>> GetApplicationMessagesAsync(Guid applicationId,CancellationToken ct)
        => SendAsync(HttpMethod.Get,$"/shop-applications/{applicationId}",null,EShopJsonSerializerContext.Default.ListPlatformMessage,ct,"api/messages");
    public Task<MessageContacts> GetContactsAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get,"/contacts",null,EShopJsonSerializerContext.Default.MessageContacts,ct,"api/messages");
    public Task<UnreadMessageCount> ClearInboxAsync(ClearMessageInbox request,CancellationToken ct)
        => SendAsync(HttpMethod.Post,"/inbox/clear",JsonContent.Create(request,EShopJsonSerializerContext.Default.ClearMessageInbox),EShopJsonSerializerContext.Default.UnreadMessageCount,ct,"api/messages");
    public Task<MessageSettings> GetMessageSettingsAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get,"/settings",null,EShopJsonSerializerContext.Default.MessageSettings,ct,"api/messages");
    public Task<MessageSettings> SetMessageSettingsAsync(MessageSettings request,CancellationToken ct)
        => SendAsync(HttpMethod.Put,"/settings",JsonContent.Create(request,EShopJsonSerializerContext.Default.MessageSettings),EShopJsonSerializerContext.Default.MessageSettings,ct,"api/messages");
    public Task<MessageAttachmentFile> GetAttachmentAsync(Guid id,CancellationToken ct)
        => SendAsync(HttpMethod.Get,$"/attachments/{id}",null,EShopJsonSerializerContext.Default.MessageAttachmentFile,ct,"api/messages");
    public Task<bool> SendMessageAsync(SendPlatformMessage request, CancellationToken ct)
        => SendAsync(HttpMethod.Post,"",JsonContent.Create(request,EShopJsonSerializerContext.Default.SendPlatformMessage),EShopJsonSerializerContext.Default.Boolean,ct,"api/messages");
    public Task<UnreadMessageCount> GetUnreadMessageCountAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get,"/unread-count",null,EShopJsonSerializerContext.Default.UnreadMessageCount,ct,"api/messages");
    public Task<List<PlatformMessage>> GetMessagesAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get,"",null,EShopJsonSerializerContext.Default.ListPlatformMessage,ct,"api/messages");
    public Task<List<PlatformMessage>> GetMessageThreadAsync(Guid threadId,CancellationToken ct)
        => SendAsync(HttpMethod.Get,$"/threads/{threadId}",null,EShopJsonSerializerContext.Default.ListPlatformMessage,ct,"api/messages");
    public Task<UnreadMessageCount> ReadMessageThreadAsync(Guid threadId,CancellationToken ct)
        => SendAsync(HttpMethod.Put,$"/threads/{threadId}/read",null,EShopJsonSerializerContext.Default.UnreadMessageCount,ct,"api/messages");
    public Task<bool> ReplyMessageAsync(Guid id,ReplyPlatformMessage request,CancellationToken ct)
        => SendAsync(HttpMethod.Post,$"/{id}/replies",JsonContent.Create(request,EShopJsonSerializerContext.Default.ReplyPlatformMessage),EShopJsonSerializerContext.Default.Boolean,ct,"api/messages");
    public Task<List<ManagedShop>> GetManagedShopsAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.ListManagedShop, ct, "api/platform/shop-management");
    public Task<List<ShopDistrictOption>> GetShopDistrictOptionsAsync(CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"/districts",null,EShopJsonSerializerContext.Default.ListShopDistrictOption,ct,"api/platform/shop-management");
    public Task<PlatformCustomerPage> GetCustomersAsync(int page,int pageSize,CancellationToken ct)
        =>SendAsync(HttpMethod.Get, $"?page={page}&pageSize={pageSize}", null, EShopJsonSerializerContext.Default.PlatformCustomerPage, ct, "api/platform/customers");
    public Task<CustomerRoleEditor> GetCustomerRoleEditorAsync(string userId,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,$"/accounts/{Uri.EscapeDataString(userId)}/roles",null,EShopJsonSerializerContext.Default.CustomerRoleEditor,ct,"api/platform/customers");
    public Task<CustomerRoleEditor> SaveCustomerRolesAsync(string userId,CustomerRolesChange request,CancellationToken ct)
        =>SendAsync(HttpMethod.Put,$"/accounts/{Uri.EscapeDataString(userId)}/roles",JsonContent.Create(request,EShopJsonSerializerContext.Default.CustomerRolesChange),EShopJsonSerializerContext.Default.CustomerRoleEditor,ct,"api/platform/customers");

    public Task<CustomerPasswordResetResult> ResetCustomerPasswordAsync(string userId,CustomerPasswordResetAuthorization request,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,$"/accounts/{Uri.EscapeDataString(userId)}/reset-password",JsonContent.Create(request,EShopJsonSerializerContext.Default.CustomerPasswordResetAuthorization),
            EShopJsonSerializerContext.Default.CustomerPasswordResetResult,ct,"api/platform/customers");

    public Task<PlatformActivityPage> GetActivitiesAsync(int page,int pageSize,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,$"?page={page}&pageSize={pageSize}",null,EShopJsonSerializerContext.Default.PlatformActivityPage,ct,"api/platform/activity-logs");

    public Task<PlatformLogPage> GetLogsAsync(int page,int pageSize,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,$"?page={page}&pageSize={pageSize}",null,EShopJsonSerializerContext.Default.PlatformLogPage,ct,"api/platform/logs");
    public Task<CustomerStatusResult> ChangeCustomerStatusAsync(string userId,CustomerStatusChange request,CancellationToken ct)
        =>SendAsync(HttpMethod.Put,$"/accounts/{Uri.EscapeDataString(userId)}/status",JsonContent.Create(request,EShopJsonSerializerContext.Default.CustomerStatusChange),
            EShopJsonSerializerContext.Default.CustomerStatusResult,ct,"api/platform/customers");
    public Task<ManagedShop> GetManagedShopAsync(int id, CancellationToken ct)
        => SendAsync(HttpMethod.Get, $"/{id}", null, EShopJsonSerializerContext.Default.ManagedShop, ct, "api/platform/shop-management");
    public Task<ManagedShop> ChangeShopStatusAsync(int id, ChangeShopStatusRequest request, CancellationToken ct)
        => SendAsync(HttpMethod.Put, $"/{id}/status", JsonContent.Create(request, EShopJsonSerializerContext.Default.ChangeShopStatusRequest), EShopJsonSerializerContext.Default.ManagedShop, ct, "api/platform/shop-management");
    public Task<ShopApplicationCheckResult> CheckApplicationAsync(ShopApplicationCheckRequest request,CancellationToken ct)
        => SendAsync(HttpMethod.Post,"/validate",JsonContent.Create(request,EShopJsonSerializerContext.Default.ShopApplicationCheckRequest),EShopJsonSerializerContext.Default.ShopApplicationCheckResult,ct,"api/shop-applications");
    public Task<ShopApplicationDraft> GetDraftAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get,"/draft",null,EShopJsonSerializerContext.Default.ShopApplicationDraft,ct,"api/shop-applications");
    public Task<ShopApplicationDraft> SaveDraftAsync(SaveShopApplicationDraftRequest request,CancellationToken ct)
        => SendAsync(HttpMethod.Put,"/draft",JsonContent.Create(request,EShopJsonSerializerContext.Default.SaveShopApplicationDraftRequest),EShopJsonSerializerContext.Default.ShopApplicationDraft,ct,"api/shop-applications");
    public string PublicUrl(string path)
    {
        var endpoint = settings.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(endpoint)) endpoint = LocalBackendEndpoints.Gateway;
        return $"{endpoint.TrimEnd('/')}/platform-admin-api/{path.TrimStart('/')}";
    }
    public async Task<PublicMallPage> GetPublicMallProductsAsync(int? afterShop, int? afterProduct, string search, string category, CancellationToken ct)
    {
        var path = $"api/public/mall/products?q={Uri.EscapeDataString(search ?? "")}&category={Uri.EscapeDataString(category ?? "")}";
        if (afterShop.HasValue) path += $"&afterShop={afterShop.Value}&afterProduct={afterProduct ?? 0}";
        using var response = await client.GetAsync(PublicUrl(path), ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.PublicMallPage, ct)
            ?? throw new InvalidOperationException("商城商品暂时无法读取。");
    }
    public Task<ShopApplicationFile> GetAgreementArchiveAsync(Guid id,string kind,CancellationToken ct)
        => SendAsync(HttpMethod.Get,$"/{id}/agreement-archive/{Uri.EscapeDataString(kind)}",null,EShopJsonSerializerContext.Default.ShopApplicationFile,ct,"api/shop-applications");
    public Task<ShopApplicationImage> GetApplicationImageAsync(Guid id, string kind, CancellationToken ct)
        => SendAsync(HttpMethod.Get,$"/{id}/images/{Uri.EscapeDataString(kind)}",null,EShopJsonSerializerContext.Default.ShopApplicationImage,ct,"api/shop-applications");
    public Task<ShopApplicationOptions> GetOptionsAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get,"/options",null,EShopJsonSerializerContext.Default.ShopApplicationOptions,ct,"api/shop-applications");
    public Task<string> UploadAgreementAsync(UploadShopAgreementRequest request, CancellationToken ct)
        => SendAsync(HttpMethod.Post,"",JsonContent.Create(request,EShopJsonSerializerContext.Default.UploadShopAgreementRequest),EShopJsonSerializerContext.Default.String,ct,"api/platform/shop-agreement");
    public Task<List<ShopApplicationSummary>> GetApplicationsAsync(bool forReview, CancellationToken ct)
        => SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.ListShopApplicationSummary, ct,
            forReview ? "api/platform/shop-applications" : "api/shop-applications");

    public Task<ShopApplicationSummary> SubmitApplicationAsync(SubmitShopApplicationRequest request, CancellationToken ct)
        => SendAsync(HttpMethod.Post, "", JsonContent.Create(request, EShopJsonSerializerContext.Default.SubmitShopApplicationRequest),
            EShopJsonSerializerContext.Default.ShopApplicationSummary, ct, "api/shop-applications");

    public Task<ShopApplicationSummary> ReviewApplicationAsync(Guid id, ReviewShopApplicationRequest request, bool approve, CancellationToken ct)
        => SendAsync(HttpMethod.Post, $"/{id}/{(approve ? "approve" : "reject")}",
            JsonContent.Create(request, EShopJsonSerializerContext.Default.ReviewShopApplicationRequest),
            EShopJsonSerializerContext.Default.ShopApplicationSummary, ct, "api/platform/shop-applications");

    public Task<List<PlatformShopSummary>> GetShopsAsync(CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Get, "", null, EShopJsonSerializerContext.Default.ListPlatformShopSummary, cancellationToken);

    public Task<PlatformShopSummary> RegisterAsync(RegisterShopRequest request, CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Post, "", JsonContent.Create(request, EShopJsonSerializerContext.Default.RegisterShopRequest),
            EShopJsonSerializerContext.Default.PlatformShopSummary, cancellationToken);

    public Task<PlatformShopSummary> GetShopAsync(int id, CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Get, $"/{id}", null, EShopJsonSerializerContext.Default.PlatformShopSummary, cancellationToken);

    public async Task<NearbyShopPage> GetNearbyAsync(double latitude, double longitude, int radiusMeters,
        string? category, NearbySort sort, int take, int skip, CancellationToken cancellationToken, bool publicListing = false)
    {
        var query = $"?lat={latitude.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}"
            + $"&lng={longitude.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}"
            + $"&radiusMeters={radiusMeters}&take={take}&skip={skip}"
            + $"&sort={(sort == NearbySort.Rating ? "rating" : "distance")}";
        if (!string.IsNullOrWhiteSpace(category))
            query += $"&categoryId={Uri.EscapeDataString(category)}";
        var gateway = settings.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(gateway)) gateway = LocalBackendEndpoints.Gateway;
        NearbyShopPage page;
        if (publicListing)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{gateway.TrimEnd('/')}/platform-admin-api/api/shops/nearby/public{query}");
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new InvalidOperationException("附近店铺查询较频繁，请稍后重试。");
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("暂时无法加载附近店铺，请稍后重试。");
            page = await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.NearbyShopPage, cancellationToken)
                ?? throw new InvalidOperationException("附近店铺服务未返回有效数据。");
        }
        else
        {
            page = await SendAsync(HttpMethod.Get, query, null,
                EShopJsonSerializerContext.Default.NearbyShopPage, cancellationToken, "api/shops/nearby");
        }
        return page with
        {
            Items = page.Items?.Select(shop => shop with
            {
                CoverImageUrl = shop.CoverImageUrl == $"/platform-admin-api/api/shops/{shop.Id}/cover"
                    ? gateway.TrimEnd('/') + shop.CoverImageUrl : null
            }).ToArray() ?? []
        };
    }

    public Task<ShopProvisioningStart> ProvisionAsync(int id, CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Post, $"/{id}/provision", null, EShopJsonSerializerContext.Default.ShopProvisioningStart, cancellationToken);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, HttpContent content,
        JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken, string root = "api/platform/shops", bool direct = false,
        string operationKey = null, bool shopOperation = false,
        Func<HttpResponseMessage, CancellationToken, Task<T>> readDownload = null)
    {
        var endpoint = settings.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(endpoint))
            endpoint = LocalBackendEndpoints.Gateway;
        var servicePrefix = direct ? "" : "platform-admin-api/";
        using var request = new HttpRequestMessage(method, $"{endpoint.TrimEnd('/')}/{servicePrefix}{root}{path}");
        if (operationKey is not null) request.Headers.Add("Idempotency-Key", operationKey);
        request.Content = content;
        var token = await identity.GetAuthTokenAsync();
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("请先登录。旧登录会话需重新登录以获取当前操作权限。");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("X-Machine-Id", settings.MachineId);
        var completion = readDownload is null ? HttpCompletionOption.ResponseContentRead : HttpCompletionOption.ResponseHeadersRead;
        using var response = await SendWithSessionRefreshAsync(request, token, cancellationToken, completion);
        if (root == "api/shops/nearby")
        {
            quota?.Observe(response, "nearby", token);
            if (QuotaService.RequiresUpgrade(response)) throw QuotaService.CreateUpgradeError(response);
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("登录会话续期后仍未通过验证，请重新登录。");
        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode == HttpStatusCode.Forbidden && root == "api/messages" ? "当前账号无权查看或回复该消息。" : response.StatusCode == HttpStatusCode.Forbidden
                ? root == "api/shop-applications"
                    ? "当前账号没有申请店铺权限，请使用已注册账号。"
                    : root.StartsWith("api/hosted-shops/",StringComparison.Ordinal)?"当前账号无权执行本店操作，请刷新登录状态后重试。":"当前账号未通过平台管理权限检查，请核对管理员人员关联及其有效权限。"
                : $"操作失败（HTTP {(int)response.StatusCode}），请稍后重试。";
            if (shopOperation)
                message = response.StatusCode switch
                {
                    HttpStatusCode.Forbidden => "当前账号无权访问本店或执行此操作。",
                    HttpStatusCode.Locked => "店铺暂处于只读模式，请刷新状态。",
                    HttpStatusCode.ServiceUnavailable => "暂时无法连接店铺服务，请稍后重试。",
                    _ => message
                };
            var deletionBlocked=false;
            if(root.StartsWith("api/personal-ledger-",StringComparison.Ordinal)&&response.StatusCode==HttpStatusCode.Forbidden)
                message="当前账号不能使用个人记账指导，请使用正式登录账号。";
            string operationProblemType = null;
            try
            {
                using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                deletionBlocked=method==HttpMethod.Delete&&response.StatusCode==HttpStatusCode.Conflict
                    &&root.StartsWith("api/hosted-shops/",StringComparison.Ordinal)
                    &&problem.RootElement.TryGetProperty("type",out var problemType)
                    &&problemType.GetString()=="urn:eshop:product-deletion-conflict";
                if (shopOperation && problem.RootElement.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
                    operationProblemType = type.GetString();
                if(problem.RootElement.TryGetProperty("issues",out var issues)&&issues.ValueKind==JsonValueKind.Array)
                    throw new ShopApplicationValidationException(issues.Deserialize(EShopJsonSerializerContext.Default.ListShopApplicationIssue) ?? []);
                if (problem.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                    message = detail.GetString();
            }
            catch (JsonException) { }
            if (shopOperation) throw new ShopOperationsRequestException(response.StatusCode, message, operationProblemType);
            if(root=="api/messages"&&method==HttpMethod.Post&&path=="")throw new MessageDeliveryException(response.StatusCode,message);
            if(root==ChatsRoot)throw new ChatRequestException(response.StatusCode,message);
            if(deletionBlocked)throw new ShopProductDeletionBlockedException(message);
            throw new InvalidOperationException(message);
        }
        if (readDownload is not null)
            return await readDownload(response, cancellationToken);
        if(response.StatusCode==HttpStatusCode.NoContent)return default;
        return await response.Content.ReadFromJsonAsync(typeInfo, cancellationToken)
            ?? throw new InvalidOperationException("服务未返回有效结果，请查询店铺列表确认操作状态。");
    }

    private async Task<HttpResponseMessage> SendWithSessionRefreshAsync(HttpRequestMessage request, string token, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        var response = await client.SendAsync(request, completion, ct);
        if (response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) return response;
        try
        {
            // Only authentication/authorization rejections are safe to replay. Never retry an
            // uncertain registration or review response, which might have committed already.
            await identity.RefreshSessionAsync();
            ct.ThrowIfCancellationRequested();
            var renewedToken = await identity.GetAuthTokenAsync();
            if (string.IsNullOrWhiteSpace(renewedToken) || renewedToken == token) return response;
            using var retry = new HttpRequestMessage(request.Method, request.RequestUri);
            retry.Content = request.Content;
            request.Content = null;
            retry.Headers.Authorization = new AuthenticationHeaderValue("Bearer", renewedToken);
            retry.Headers.TryAddWithoutValidation("X-Machine-Id", settings.MachineId);
            if (request.Headers.TryGetValues("Idempotency-Key", out var keys))
                retry.Headers.TryAddWithoutValidation("Idempotency-Key", keys);
            response.Dispose();
            return await client.SendAsync(retry, completion, ct);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}
