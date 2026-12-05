using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using eShop.StoreCommerce;
using eShop.WebApp.Services.Commerce;

namespace eShop.WebApp.UnitTests;

// Synthetic, stateful HTTP authority. No real accounts, inventory, payments or membership writes.
public sealed partial class CommerceBackend
{
    public WebBusinessHours BusinessHours {get;private set;}=new(false,"Asia/Shanghai",[],[]);
    public WebShopLocation ShopLocation { get; private set; } = new(Guid.Parse("66666666-6666-6666-6666-666666666666"), "示例街10号", 30.248, 120.1675, 0);
    public WebMapPromotionSettings MapPromotion {get;private set;}=new(false,0,"","",DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(1));
    public WebCommunityMapPolicy CommunityPolicy {get;private set;}=new();
    public long CommunityVersion {get;private set;}
    public bool CommunitySuppressed {get;private set;}
    public WebCommunityOffice CommunityOffice {get;private set;}=new();
    public eShop.ShopCards.ShopCardStyle CardStyle {get;private set;}=new();
    public eShop.ShopCards.CommunityCardTheme? CardTheme {get;private set;}
    public List<eShop.ShopDesign.ShopDesignDraft> DesignDrafts {get;}=[];
    public eShop.ShopDesign.ShopDesignTarget? DesignTarget {get;private set;}
    public bool DesignAvailable {get;set;}=true;
    public WebStorefront Storefront {get;private set;}=new(Guid.Empty,null,null,"本店公告",null,[]);
    public List<(int Product,byte[] Bytes)> UploadedProductImages {get;}=[];
    public WebMessageCardContact CardContact {get;set;}=new("公开店铺 · 店主",Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),10,null);
    internal static readonly Guid CommunityId=Guid.Parse("77777777-7777-7777-7777-777777777777");
    public static readonly Guid ProductKey = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Red = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public List<(string Subject, int Shop, string Method, string Path)> Calls { get; } = [];
    public List<StoreCartChange> Changes { get; } = [];
    public List<StoreCheckoutRequest> Checkouts { get; } = [];
    public RepeatPurchasePreview? RepeatFixture { get; set; }
    public (Guid Order, PickupSchedule Schedule)? MerchantPickupFixture { get; set; }
    public int RepeatMerges { get; private set; }
    public List<(string Subject, JsonElement Value)> Profiles { get; } = [];
    public List<JsonElement> BusinessGuidanceQuestions {get;}=[];
    public bool ConflictNext { get; set; }
    public int? UnavailableCartShop { get; set; }
    public bool ServeProductImages { get; set; }
    public List<(int Shop,string Query)> ProductImageRequests { get; } = [];
    public bool LoseNextCheckoutResponse { get; set; }
    private readonly Dictionary<(string, int), StoreCart> carts = [];
    private readonly Dictionary<(string, int), List<StoreOrder>> orders = [];
    private readonly Dictionary<string, WebPrivateMessage[]> inboxes = [];
    public WebPrivateMessage[] Inbox(string subject) => inboxes.TryGetValue(subject, out var list) ? list :
        inboxes[subject] = [new WebPrivateMessage(Guid.NewGuid(), Guid.NewGuid(), subject + "的私信", "<script>测试文本</script>", "测试发送人", false, true, DateTime.UtcNow)];
    public StoreCart Cart(string subject, int shop) => carts.TryGetValue((subject, shop), out var value) ? value :
        carts[(subject, shop)] = new StoreCart(4, "CNY", [new StoreCartLine(7, ProductKey, $"店{shop}规格商品", 12.5m, 2, 100, true, false, true)
        { AttributeValueIds = [Red], Attributes = [new(Red, "颜色", "红色")] }]) { Quote = "quote-4", HasPaymentCashier = true };
    public void SetCart(string subject, int shop, StoreCart value) => carts[(subject, shop)] = value;
    public List<StoreOrder> Orders(string subject, int shop) => orders.TryGetValue((subject, shop), out var list) ? list : orders[(subject, shop)] = [];
    public async Task<HttpResponseMessage?> RespondAsync(HttpRequestMessage request)
    {
        if(await RespondChatAsync(request) is {} chat)return chat;
        if(await RespondProductReviewsAsync(request) is {} reviews)return reviews;
        var path = request.RequestUri!.AbsolutePath;
        if(await RespondMaintenanceAsync(request) is {} maintenance)return maintenance;
        if(path=="/api/shop-ai/10/opening"&&request.Method==HttpMethod.Post){
            if(request.Headers.Authorization?.Parameter!="alice")return new(HttpStatusCode.Forbidden);
            var question=await request.Content!.ReadFromJsonAsync<JsonElement>();BusinessGuidanceQuestions.Add(question);
            if(question.GetProperty("field").GetString()=="voucher-entry"){
                var confirmed=question.GetProperty("question").GetString()!.Contains("股东出资");
                return Json(new{advice=confirmed?"已生成两条待核对分录。":"请先确认来款性质。",
                    questions=confirmed?Array.Empty<string>():new[]{"请确认是出资还是借款。"},
                    suggestedEntry=confirmed?new{summary="股东出资到账",lines=new[]{
                        new{accountCode="1002",debit=1000,credit=0},new{accountCode="3101",debit=0,credit=1000}}}:null,
                    rulesVersion="synthetic-rules",notice="隔离样例",shopCharge=0});
            }
            return Json(new{advice="请先核对本店原单。",checks=new[]{"核对实际余额"},steps=Array.Empty<string>(),questions=Array.Empty<string>(),rules=new[]{new{id="SCOPE",title="本店核对规则",text="不能代替实际确认。",source="测试规则"}},source="RulesOnly",rulesVersion="synthetic-rules",notice="未调用模型，未产生 Token 用量。",shopCharge=0});
        }
        if(path.StartsWith("/api/shops/10/design/",StringComparison.Ordinal)){
            if(request.Headers.Authorization?.Parameter!="alice")return new(HttpStatusCode.Forbidden);
            var endpoint=path["/api/shops/10/design/".Length..];
            if(endpoint=="config")return Json(new eShop.ShopDesign.ShopDesignConfig(DesignAvailable,DesignAvailable?"生成前请核对资料发送范围。":"平台尚未开通图像服务。","千问","synthetic-image-model","test-price",0.1m,"CNY","test-rules","test-hash"));
            if(endpoint=="products")return Json(new[]{new eShop.ShopDesign.ShopDesignProduct(7,"本店青茶",true)});
            if(endpoint=="drafts"){
                if(request.Method==HttpMethod.Post){
                    var input=(await request.Content!.ReadFromJsonAsync<eShop.ShopDesign.ShopDesignRequest>())!;
                    if(!input.Consent)return new(HttpStatusCode.BadRequest);
                    if(DesignDrafts.All(d=>d.Id!=input.RequestId))DesignDrafts.Add(new(input.RequestId,input.Kind,input.ProductId,input.Brief,"Ready",null,DateTimeOffset.UtcNow,"synthetic-image-model","test-price",0.1m,0.1m,1,"test-rules","test-hash"));
                    return Json(DesignDrafts.Single(d=>d.Id==input.RequestId));
                }return Json(DesignDrafts.ToArray());
            }
            if(endpoint.EndsWith("/image"))return new(HttpStatusCode.OK){Content=new ByteArrayContent([137,80,78,71,13,10,26,10]){Headers={ContentType=new("image/png")}}};
            if(endpoint.StartsWith("targets/")){
                var parts=endpoint.Split('/');var kind=parts[1];var designProduct=int.Parse(parts[2]);var current=DesignTarget??new(kind,designProduct,Guid.Empty,null);
                if(endpoint.EndsWith("history"))return Json(Array.Empty<eShop.ShopDesign.ShopDesignPublication>());
                if(endpoint.EndsWith("restore")){
                    var input=(await request.Content!.ReadFromJsonAsync<eShop.ShopDesign.ShopDesignPublish>())!;if(!input.Confirmed)return new(HttpStatusCode.BadRequest);if(input.Revision!=current.Revision)return new(HttpStatusCode.Conflict);DesignTarget=current with{Revision=Guid.NewGuid(),ImageId=input.ImageId};return Json(DesignTarget);
                }return Json(current);
            }
            if(endpoint.EndsWith("/publish")){
                var id=Guid.Parse(endpoint.Split('/')[1]);var draft=DesignDrafts.Single(d=>d.Id==id);var current=DesignTarget??new(draft.Kind,draft.ProductId,Guid.Empty,null);var input=(await request.Content!.ReadFromJsonAsync<eShop.ShopDesign.ShopDesignPublish>())!;
                if(!input.Confirmed)return new(HttpStatusCode.BadRequest);if(input.Revision!=current.Revision)return new(HttpStatusCode.Conflict);DesignTarget=current with{Revision=Guid.NewGuid(),ImageId=id};return Json(DesignTarget);
            }
        }
        if(path==$"/api/community-captains/districts/{CommunityId}/map-promotions/10/activities")
        {
            if(request.Headers.Authorization?.Parameter!="captain")return new(HttpStatusCode.Forbidden);
            return Json(new WebCommunityShopActivities(10,"CNY",[new(7,"本区优惠商品",DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(3),false,true,10)],[]));
        }
        if(path=="/api/messages/contact-targets/shops/10")return Json(CardContact);
        if(path=="/api/messages/contact-targets/districts/77777777-7777-7777-7777-777777777777")return Json(CardContact with{DisplayName="公开小区 · 小区团长",ShopId=null,DistrictId=CommunityId});
        if(path=="/api/community-captains"||path=="/api/community-captains/map-promotions"||path==$"/api/community-captains/districts/{CommunityId}/commands")
        {
            if(request.Headers.Authorization?.Parameter!="captain")return new(HttpStatusCode.Forbidden);
            var actor=Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
            WebCommunityMapDistrict District()=>new(CommunityId,"测试小区",true,actor,CommunityVersion,CommunityPolicy,[10],CommunityOffice,CardTheme);
            if(path=="/api/community-captains")return Json(new WebCommunityMapSnapshot(new(actor,"团长",false),[District()]));
            if(path.EndsWith("map-promotions"))return Json(new[]{new WebCommunityPromotionReview(CommunityId,10,"本区店铺",true,7,"促销标题","说明",DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(3),CommunitySuppressed,"测试原因")});
            var input=(await request.Content!.ReadFromJsonAsync<JsonElement>())!;
            if(input.GetProperty("version").GetInt64()!=CommunityVersion)return new(HttpStatusCode.Conflict);
            var communityAction=input.GetProperty("action").GetString();
            if(communityAction=="map-promotion-policy")CommunityPolicy=input.GetProperty("mapPromotionPolicy").Deserialize<WebCommunityMapPolicy>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            else if(communityAction=="office")CommunityOffice=input.GetProperty("office").Deserialize<WebCommunityOffice>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            else if(communityAction=="card-theme")CardTheme=input.GetProperty("cardTheme").Deserialize<eShop.ShopCards.CommunityCardTheme>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
            else CommunitySuppressed=communityAction=="map-promotion-hide";
            CommunityVersion++;return Json(District());
        }
        if(path=="/api/shops/10/map-promotion/settings/products")return Json(new[]{new WebMapPromotionProduct(7,"促销青茶",DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(7),true)});
        if(path=="/api/shops/10/map-promotion/settings/card-style"){
            if(request.Headers.Authorization?.Parameter!="alice")return new(HttpStatusCode.Forbidden);
            if(request.Method==HttpMethod.Put){var style=(await request.Content!.ReadFromJsonAsync<eShop.ShopCards.ShopCardStyle>())!;if(style.Revision!=CardStyle.Revision)return new(HttpStatusCode.Conflict);CardStyle=style with{Revision=style.Revision+1};}
            return Json(CardStyle);
        }
        if(path=="/api/shops/10/map-promotion/settings")
        {
            if(request.Headers.Authorization?.Parameter!="alice")return new(HttpStatusCode.Forbidden);
            if(request.Method==HttpMethod.Put)
            {
                var input=(await request.Content!.ReadFromJsonAsync<WebMapPromotionSettings>())!;
                if(input.Revision!=MapPromotion.Revision)return new(HttpStatusCode.Conflict);
                MapPromotion=input with{Revision=input.Revision+1};
            }
            return Json(MapPromotion);
        }
        if (path == "/api/shops/10/location/settings")
        {
            if (request.Headers.Authorization?.Parameter != "alice") return new(HttpStatusCode.Forbidden);
            if (request.Method == HttpMethod.Put)
            {
                var input = (await request.Content!.ReadFromJsonAsync<WebShopLocation>())!;
                if (input.Revision != ShopLocation.Revision || input.ApplicationId != ShopLocation.ApplicationId) return new(HttpStatusCode.Conflict);
                ShopLocation = input with { Revision = input.Revision + 1 };
            }
            return Json(ShopLocation);
        }
        if (path == "/api/shops/10/business-hours/settings")
        {
            if (request.Method == HttpMethod.Put) BusinessHours=(await request.Content!.ReadFromJsonAsync<WebBusinessHours>())! with {Revision=BusinessHours.Revision+1};
            return Json(BusinessHours);
        }
        var match = Regex.Match(path, @"^/api/hosted-shops/(\d+)/(.*)$");
        var identity = path is "/identity/connect/userinfo" or "/identity/api/identity/account/addresses" or "/identity/api/identity/account/profile";
        var messaging = path == "/api/messages" || path.StartsWith("/api/messages/", StringComparison.Ordinal);
        if (!identity && !messaging && (!match.Success || path.EndsWith("/capabilities", StringComparison.Ordinal))) return null;
        var subject = request.Headers.Authorization?.Parameter ?? "";
        if (request.Headers.Authorization?.Scheme != "Bearer" || subject == "") return new(HttpStatusCode.Unauthorized);
        var shop = match.Success ? int.Parse(match.Groups[1].Value) : 0;
        var route = match.Success ? match.Groups[2].Value : path;
        Calls.Add((subject, shop, request.Method.Method, route));
        if(await RespondOperationsAsync(subject,shop,route,request) is {} business)return business;
        if (messaging)
        {
            return await RespondMessagesAsync(subject, path, request);
        }
        if (identity)
        {
            if (path.EndsWith("userinfo", StringComparison.Ordinal)) return Json(new { name = Profiles.LastOrDefault(p => p.Subject == subject).Value is { ValueKind: JsonValueKind.Object } saved ? saved.GetProperty("nickname").GetString() : $"{subject}真实昵称", email = "test@example.invalid", phone_number = "" });
            if (path.EndsWith("addresses", StringComparison.Ordinal)) return Json(new[] { new WebAddress(Guid.Parse("33333333-3333-3333-3333-333333333333"), "家", subject, "123456", "地址街1号", "城市", "城区", "省", "100000", "中国", true) });
            Profiles.Add((subject, (await request.Content!.ReadFromJsonAsync<JsonElement>()).Clone()));
            return Json(new { message = "已保存" });
        }
        var product = new WebProduct(7, $"店{shop}规格商品", 10, 100, ProductKey, Description: "测试商品说明",
            Variants: new WebProductVariants([new(Red, "颜色", "红色", 2.5m, Required: true)], []));
        if(route.StartsWith("storefront/edit",StringComparison.Ordinal)){
            if(subject!="alice"||shop!=10)return new(HttpStatusCode.Forbidden);
            if(route!="storefront/edit")return new(HttpStatusCode.NotFound);
            if(request.Method==HttpMethod.Put){var input=(await request.Content!.ReadFromJsonAsync<WebStorefrontSave>())!;
                if(input.Revision!=Storefront.Revision)return new(HttpStatusCode.Conflict);
                Storefront=Storefront with{Revision=Guid.NewGuid(),LogoKey=input.LogoUpload is null?input.LogoKey:Guid.NewGuid(),CoverKey=input.CoverUpload is null?input.CoverKey:Guid.NewGuid()};
            }return Json(Storefront);
        }
        if (route == "api/shop") return Json(new WebShopSummary(Guid.NewGuid(), shop, Guid.NewGuid(), $"店{shop}", "", "CNY"));
        if (route == "commerce/points") return Json(new StorePointsAccount(true,shop==10?101:202));
        if (route == "api/catalog/items") return Json(new WebProductPage(0, 12, 1, [product]));
        if (route == "api/catalog/items/7") return Json(product);
        if (route.EndsWith("/pic", StringComparison.Ordinal)) {
            if(request.Method==HttpMethod.Get)ProductImageRequests.Add((shop,request.RequestUri!.Query));
            if(request.Method==HttpMethod.Get&&ServeProductImages)return new(HttpStatusCode.OK){Content=new ByteArrayContent([137,80,78,71,13,10,26,10]){Headers={ContentType=new("image/png")}}};
            if(request.Method==HttpMethod.Put&&subject=="alice"&&shop==10){UploadedProductImages.Add((7,await request.Content!.ReadAsByteArrayAsync()));return Json(product);}
            return new(HttpStatusCode.NotFound);
        }
        if (route == "commerce/bundles") return Json(new[] { new StoreBundleOption(9, "测试组合", 18, 10, [new(7, "商品", 2)]) });
        if (route == "commerce/coupons/history") return Json(new[] { new StoreCouponGrant("OWN-COUPON", DateTime.UtcNow.AddDays(1)) { Name = subject + "的券" } });
        if (route == "commerce/tasks/wallet") return Json(Array.Empty<StoreTaskCoupon>());
        if (route == "commerce/tasks/quote") return Json(3m);
        if (route == "commerce/pickup/entry") return Json(new StorePickupEntry("VALID-ENTRY"));
        if(RepeatFixture is { } repeat && shop == repeat.ShopId &&
            route == $"commerce/orders/{repeat.OrderId:D}/repeat-purchase")
        {
            if (subject != "alice") return new(HttpStatusCode.NotFound);
            if (request.Method == HttpMethod.Get) return Json(repeat);
            var input = await request.Content!.ReadFromJsonAsync<RepeatPurchaseConfirmation>();
            if (input?.Confirmation != repeat.Confirmation) return new(HttpStatusCode.Conflict);
            var current = Cart(subject, shop);
            CurrentRepeatCart(current);
            RepeatFixture = repeat with { Confirmation = null };
            RepeatMerges++;
            return Json(true);

            void CurrentRepeatCart(StoreCart before) => SetCart(subject, shop, new StoreCart(before.Revision + 1, before.CurrencyCode,
                [.. before.Items, new(9, Guid.NewGuid(), "试点纸巾", 15, 1, 12, true, false, true)])
                { HasPaymentCashier = before.HasPaymentCashier });
        }
        if (MerchantPickupFixture is { } merchantPickup && route == $"api/pickup-reschedules/{merchantPickup.Order:D}")
        {
            if (subject != "alice" || shop != 10) return new(HttpStatusCode.NotFound);
            if (request.Method == HttpMethod.Get) return Json(merchantPickup.Schedule);
            var proposal = (await request.Content!.ReadFromJsonAsync<PickupRescheduleProposal>())!;
            var saved = merchantPickup.Schedule with
            {
                CanPropose = false, Changes = [new(proposal.ChangeKey, merchantPickup.Schedule.StartsAt,
                    merchantPickup.Schedule.EndsAt, proposal.StartsAt.UtcDateTime, proposal.EndsAt.UtcDateTime, null)]
            };
            MerchantPickupFixture = (merchantPickup.Order, saved);
            return Json(saved);
        }
        if (route.StartsWith("commerce/orders/", StringComparison.Ordinal) &&
            route.EndsWith("/pickup-reschedule", StringComparison.Ordinal) &&
            Guid.TryParse(route.Split('/')[2], out var pickupOrder))
        {
            var list = Orders(subject, shop);
            var index = list.FindIndex(order => order.RequestId == pickupOrder);
            if (index < 0 || list[index].PickupSchedule is not { } schedule) return new(HttpStatusCode.NotFound);
            var input = await request.Content!.ReadFromJsonAsync<PickupRescheduleDecision>();
            var pending = schedule.Changes.SingleOrDefault(change => change.ChangeKey == input?.ChangeKey && change.Accepted is null);
            if (pending is null || input?.Accepted is not { } accepted) return new(HttpStatusCode.Conflict);
            schedule = schedule with
            {
                StartsAt = accepted ? pending.StartsAt : schedule.StartsAt,
                EndsAt = accepted ? pending.EndsAt : schedule.EndsAt,
                CanDecide = false, Changes = [pending with { Accepted = accepted }]
            };
            list[index] = list[index] with { PickupSchedule = schedule };
            return Json(schedule);
        }
        if (request.Method == HttpMethod.Get && route.StartsWith("commerce/orders/", StringComparison.Ordinal) &&
            Guid.TryParse(route["commerce/orders/".Length..], out var orderRequest))
            return Orders(subject, shop).SingleOrDefault(order => order.RequestId == orderRequest) is { } owned
                ? Json(owned) : new(HttpStatusCode.NotFound);
        if (route == "commerce/orders") return Json(Orders(subject, shop));
        if (route == "commerce/cart")
        {
            if(request.Method==HttpMethod.Get&&shop==UnavailableCartShop)return new(HttpStatusCode.ServiceUnavailable);
            var cart = Cart(subject, shop);
            if (request.Method == HttpMethod.Get) return Json(cart);
            var change = (await request.Content!.ReadFromJsonAsync<StoreCartChange>())!;
            Changes.Add(change);
            if (ConflictNext || change.ExpectedRevision != cart.Revision)
            { ConflictNext = false; return Error("购物车版本冲突，请核对最新报价"); }
            var lines = cart.Items.Where(l => !(l.ProductId == change.ProductId && l.BundleId == change.BundleId && l.AttributeValueIds.SequenceEqual(change.AttributeValueIds))).ToList();
            if (change.Quantity > 0) lines.Add(new StoreCartLine(change.ProductId, ProductKey, product.Name, change.BundleId.HasValue ? 18 : 12.5m, change.Quantity, 100, true, false, true)
            { BundleId = change.BundleId, AttributeValueIds = change.AttributeValueIds });
            var updated = cart with { Revision = cart.Revision + 1, Items = lines, Quote = "quote-" + (cart.Revision + 1) };
            SetCart(subject, shop, updated); return Json(updated);
        }
        if (route == "commerce/cart/coupon")
        {
            var value = (await request.Content!.ReadFromJsonAsync<StoreCouponChange>())!;
            var cart = Cart(subject, shop);
            if (value.ExpectedRevision != cart.Revision) return Error("优惠报价已变化");
            var updated = cart with { Revision = cart.Revision + 1, CouponCode = value.Code, CouponDiscount = value.Code is null ? 0 : 2 };
            SetCart(subject, shop, updated); return Json(updated);
        }
        if (route == "commerce/checkout")
        {
            var value = (await request.Content!.ReadFromJsonAsync<StoreCheckoutRequest>())!;
            Checkouts.Add(value);
            var previous = Orders(subject, shop).FirstOrDefault(o => o.RequestId == value.RequestId);
            if (previous is not null) return Json(previous);
            var cart = Cart(subject, shop);
            if (value.Revision != cart.Revision || value.ExpectedQuote != cart.Quote) return Error("购物车或报价已变化");
            var order = new StoreOrder(value.RequestId, "WEB-" + shop + "-" + subject, value.ExpectedTotal, cart.CurrencyCode, 1, 0, DateTime.UtcNow,
                JsonSerializer.Serialize(value.Shipping))
            { Items = cart.Items.Select(l => new StoreOrderLine(l.ProductId, l.Name, l.UnitPrice, l.Quantity, l.Total)).ToList(),
                CanResumePayment = true, PayUrl = "https://cashier.example.invalid/order/" + value.RequestId };
            Orders(subject, shop).Add(order); SetCart(subject, shop, cart with { Revision = cart.Revision + 1, Items = [] });
            if (LoseNextCheckoutResponse) { LoseNextCheckoutResponse = false; throw new HttpRequestException("synthetic lost response"); }
            return Json(order);
        }
        var action = Regex.Match(route, @"^commerce/(?:orders|payment|pickup)/([0-9a-f-]+)(?:/(cancel))?$");
        if (action.Success)
        {
            var list = Orders(subject, shop); var index = list.FindIndex(o => o.RequestId == Guid.Parse(action.Groups[1].Value));
            if (index < 0) return new(HttpStatusCode.NotFound);
            if (action.Groups[2].Success) list[index] = list[index] with { OrderStatus = 4, CanResumePayment = false };
            return Json(list[index]);
        }
        return new(HttpStatusCode.NotFound);
    }
    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private static HttpResponseMessage Error(string value) => new(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { detail = value }) };
}
