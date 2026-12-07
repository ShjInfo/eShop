using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using eShop.WebApp.Components;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace eShop.WebApp.UnitTests;

// Entirely synthetic accounts, data and sign-in endpoints. This host is never included in WebApp.
public sealed class WorkspaceTestHost : IAsyncDisposable
{
    public WebApplication App { get; }
    public WorkspaceBackend Backend { get; }
    private readonly string? ownedDraftRoot;
    private WorkspaceTestHost(WebApplication app, WorkspaceBackend backend, string? ownedRoot) { App = app; Backend = backend; ownedDraftRoot = ownedRoot; }

    public static async Task<WorkspaceTestHost> StartAsync(bool preview = false, string? webRoot = null, string? draftRoot = null,
        WorkspaceBackend? sharedBackend = null, int previewPort = 5096, IReadOnlyDictionary<string,string?>? settings = null)
    {
        var backend = sharedBackend ?? new WorkspaceBackend();
        var ownedRoot = draftRoot is null ? Path.GetFullPath(Path.Combine(".codex", "validation", "web-draft-tests", Guid.NewGuid().ToString("N"))) : null;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Development", ApplicationName = typeof(App).Assembly.GetName().Name,
            WebRootPath = webRoot
        });
        builder.Logging.ClearProviders();
        if (preview) builder.WebHost.UseUrls($"http://127.0.0.1:{previewPort}");
        else builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["IdentityUrl"] = "https://identity.test/identity", ["CallBackUrl"] = "https://web.test",
            ["PlatformApiUrl"] = "https://platform.test/"
            , ["WebMessages:DraftStoragePath"] = draftRoot ?? ownedRoot
            , ["WebOperations:ReceiptRoot"] = Path.Combine(draftRoot ?? ownedRoot!,"business-receipts")
        });
        if(settings is not null)builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.AddAuthenticationServices();
        builder.Services.AddHttpClient("WebIdentity").ConfigurePrimaryHttpMessageHandler(() => new FakeBackendHandler(backend));
        builder.Services.AddHttpClient("WebPlatform").ConfigurePrimaryHttpMessageHandler(() => new FakeBackendHandler(backend));
        builder.Services.AddHttpClient("WebCommerce").ConfigurePrimaryHttpMessageHandler(() => new FakeBackendHandler(backend));
        builder.Services.AddHttpClient("WebTemplateCatalog").ConfigurePrimaryHttpMessageHandler(() => new FakeBackendHandler(backend));
        builder.Services.AddHttpClient("WebIdentityWrite").ConfigurePrimaryHttpMessageHandler(() => new FakeBackendHandler(backend));
        builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
        {
            options.Configuration = new OpenIdConnectConfiguration
            {
                Issuer = "https://identity.test/identity", AuthorizationEndpoint = "https://identity.test/identity/connect/authorize",
                TokenEndpoint = "https://identity.test/identity/connect/token", EndSessionEndpoint = "https://identity.test/identity/connect/endsession"
            };
        });
        var app = builder.Build();
        if (preview) app.UseStaticFiles();
        app.UseWebWorkspaceSession();
        app.MapWebWorkspace();
        app.MapWebTradeReminders();
        app.MapWebStore();
        app.MapWebMessages();
        app.MapWebChats();
        app.MapWebMap();
        app.MapPublicCardDiscovery();
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
        app.MapGet("/__test/signin/{subject}", async (string subject, HttpContext http) =>
        {
            var properties = new AuthenticationProperties();
            properties.StoreTokens([
                new AuthenticationToken { Name = "access_token", Value = subject },
                new AuthenticationToken { Name = "id_token", Value = "identity-token-" + subject },
                new AuthenticationToken { Name = "expires_at", Value = DateTimeOffset.UtcNow.AddHours(subject == "expired" ? -1 : 1).ToString("O") }
            ]);
            // Deliberately stale admin claims: navigation must come from live authority, never these.
            var principal = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("sub", subject), new Claim("name", subject == "bob" ? "测试店员乙" : "测试店主甲"), new Claim("preferred_username", subject),
                new Claim("role", "PlatformAdministrators")
            ], CookieAuthenticationDefaults.AuthenticationScheme, "name", "role"));
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, properties);
            return Results.LocalRedirect("/profile");
        });
        app.MapGet("/__test/context", async (WebWorkspaceContext workspace) => Results.Json(await workspace.GetAsync())).RequireAuthorization();
        app.MapGet("/__test/token", (HttpContext http, IAntiforgery antiforgery) => Results.Json(antiforgery.GetAndStoreTokens(http).RequestToken)).RequireAuthorization();
        await app.StartAsync();
        return new WorkspaceTestHost(app, backend, ownedRoot);
    }

    public TestBrowser Browser() => new(App.GetTestClient());
    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        var allowed = Path.GetFullPath(Path.Combine(".codex", "validation", "web-draft-tests")) + Path.DirectorySeparatorChar;
        if (ownedDraftRoot is not null && Path.GetFullPath(ownedDraftRoot).StartsWith(allowed, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(Path.GetFileName(ownedDraftRoot), "N", out _) && Directory.Exists(ownedDraftRoot)) Directory.Delete(ownedDraftRoot, true);
    }

    private sealed class FakeBackendHandler(WorkspaceBackend backend) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (backend.WorkspaceLoadDelay > TimeSpan.Zero && request.RequestUri!.AbsolutePath == "/api/shops/directory")
                await Task.Delay(backend.WorkspaceLoadDelay, cancellationToken);
            var path=request.RequestUri!.AbsolutePath;
            if(path.StartsWith("/api/hosted-shops/10/api/listing-templates",StringComparison.Ordinal) ||
                path.StartsWith("/api/platform/listing-library",StringComparison.Ordinal))return backend.Respond(request);
            return await backend.Commerce.RespondAsync(request) ?? backend.Respond(request);
        }
    }
}

public sealed class WorkspaceBackend
{
    internal Dictionary<(string Account, DateOnly Month), eShop.Shop.API.PlatformConsumptionMonth> PlatformConsumption { get; } = [];
    internal eShop.ConsumptionCalendar.CalendarMonth? LedgerCalendar { get; set; }
    public TimeSpan WorkspaceLoadDelay { get; set; }
    public bool MapUnavailable {get;set;}
    public CommerceBackend Commerce { get; } = new();
    public eShop.StoreCommerce.SaveListingEditDraft? ListingSave { get; private set; }
    private eShop.StoreCommerce.ListingEditDraft? listingDraft;
    public eShop.StoreCommerce.ListingEditDraft? RentalSampleDraft {get;init;}
    public eShop.StoreCommerce.ListingGallery ListingPhotos { get; private set; }=new(0,[]);
    public static readonly Guid ListingSampleKey=new("abc44ded-eaa4-4c16-ad26-2377e8bb5511");
    public eShop.StoreCommerce.ListingServiceAgreement ListingAgreement { get; private set; }=new("仓库引荐服务协议","填写服务范围、验收及退款约定。",0);
    public bool RevokeAlice { get; set; }
    public bool RevokeShop { get; set; }
    public bool IdentityUnavailable { get; set; }
    public bool PlatformUnavailable { get; set; }
    public bool RoleChanged { get; set; }
    public bool ShopResting { get; set; }
    public int WriteMode { get; set; }
    public List<string> Calls { get; } = [];
    public eShop.Community.CommunityServiceDistrict? CustomerCommunity { get; set; }
    public eShop.StoreCommerce.TradeReminder[] TradeReminderItems { get; set; } = [];
    public eShop.Community.CommunityCommand? CommunitySubmission { get; private set; }
    public HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var subject = request.Headers.Authorization?.Parameter ?? "";
        var path = request.RequestUri!.AbsolutePath;
        lock (Calls) Calls.Add(subject + ":" + request.RequestUri.PathAndQuery);
        if (path == "/api/trade-reminders")
            return Json(new eShop.StoreCommerce.TradeReminderFeed(subject == "alice", false, subject == "alice" ? TradeReminderItems : []));
        if (path == "/api/community-captains/customer-service")
            return Json(new eShop.Community.CommunityServiceSnapshot(subject == "alice" && CustomerCommunity is { } district ? [district] : []));
        if (CustomerCommunity is { } pilot && path == $"/api/community-captains/customer-service/{pilot.Id:D}" && request.Method == HttpMethod.Post)
        {
            if (subject != "alice") return new(HttpStatusCode.Forbidden);
            CommunitySubmission = request.Content!.ReadFromJsonAsync<eShop.Community.CommunityCommand>().GetAwaiter().GetResult()!;
            CustomerCommunity = pilot with { Work = [new(Guid.NewGuid(), CommunitySubmission.Kind, CommunitySubmission.Name, "待受理")] };
            return Json(new eShop.Community.CommunityDistrict { Id = pilot.Id, Name = pilot.Name });
        }
        if (path == "/map-config") return MapUnavailable ? new(HttpStatusCode.NotFound) : Json(new WebMapSettings("synthetic-browser-map-key"));
        if (path == "/api/festivals/public")
            return Json(eShop.Festivals.PlatformFestivalRules.Display([], DateTimeOffset.UtcNow));
        var publicCard=new WebPublicShopCard(10,"公开店铺 <script>","便利店","示例街10号","本店简介","新鲜到货",30.248,120.1675,false,"本店休息中，仍可下单，营业后处理。",null,null);
        if(path=="/api/public/mall/shops/10/navigation")return Json(new{Categories=new[]{"本店日用","本店食品"},Brands=Array.Empty<string>()});
        if(path=="/api/public/mall/products"){
            var query=System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            eShop.WebApp.Services.Commerce.WebMallProduct[] items=[new(10,7,"店10规格商品",12,"CNY",false),new(20,7,"店20规格商品",15,"CNY",false)];
            if(int.TryParse(query["shop"],out var selectedShop))items=items.Where(x=>x.ShopId==selectedShop).ToArray();
            return Json(new eShop.WebApp.Services.Commerce.WebMallPage(items,null,null));
        }
        if(path is "/api/public/mall/shops/10/products/7" or "/api/public/mall/shops/20/products/7"){
            var shop=path.Contains("/shops/10/")?10:20;
            return Json(new eShop.WebApp.Services.Commerce.WebPublicProductDetail("公开店铺"+shop,"CNY",new(7,"店"+shop+"规格商品",12,10,CommerceBackend.ProductKey)));
        }
        if(path=="/api/public/cards/shops")return Json(new WebPublicShopPage(1,[publicCard]));
        if(path=="/api/public/cards/shops/10")return Json(publicCard);
        if(path=="/api/public/cards/shops/999")return new(HttpStatusCode.NotFound);
        if(path=="/api/public/cards/communities/77777777-7777-7777-7777-777777777777")return Json(new WebCommunityMapOffice(Guid.Parse("77777777-7777-7777-7777-777777777777"),"公开小区","团长","服务地址","9:00–17:00","办公电话",30.248,120.1675,0));
        if(path=="/api/community-captains/nearest/public")return Json(new WebNearestPlatformCommunity(Guid.Parse("77777777-7777-7777-7777-777777777777"),"最近平台小区",30.248,120.1675,100));
        if(path=="/api/community-captains/nearby/public")return Json(new WebCommunityMapOfficePage(1,[new(Guid.Parse("77777777-7777-7777-7777-777777777777"),"公开小区","团长","服务地址","9:00–17:00","办公电话",30.248,120.1675,10)]));
        if (path == "/api/shops/10/map-promotion") return Json(new WebMapPromotion(7,"促销青茶","限时优惠",DateTimeOffset.UtcNow.AddHours(1),true));
        if(path=="/api/shops/10/local-discovery")return Json(new WebLocalShopDiscovery([new(7,"优惠纸巾",12,"日用品",true,true,true,"购买指定商品后参与，详见店内规则","有效优惠",false)],"CNY"));
        if (path == "/api/shops/11/map-promotion") return new(HttpStatusCode.NoContent);
        if (path == "/api/shops/10/map-promotion/image/7") return new(HttpStatusCode.OK) { Content = new ByteArrayContent([1,2,3]) { Headers = { ContentType = new("image/png") } } };
        if (path == "/api/shops/nearby/public") return MapUnavailable ? new(HttpStatusCode.ServiceUnavailable) : Json(new WebMapShopPage(1,
            [new(10,"公开店铺 <script>","便利店","示例街",30.248,120.1675,10,4.5m,false,3000,true,"本店休息中，仍可下单，营业后处理。")]));
        if (request.Headers.Authorization?.Scheme != "Bearer") return new(HttpStatusCode.Unauthorized);
        if (path == "/api/pos-orders/consumption-calendar")
        {
            var month = DateOnly.ParseExact(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["month"]!, "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture);
            return Json(PlatformConsumption.GetValueOrDefault((subject, month)) ?? new(true, []));
        }
        if (path.EndsWith("/account/consumption-calendar", StringComparison.Ordinal) && LedgerCalendar is { } calendar)
            return Json(calendar);
        if (path.EndsWith("/auth/context", StringComparison.Ordinal))
        {
            if (IdentityUnavailable) return new(HttpStatusCode.ServiceUnavailable);
            if (subject == "alice" && RevokeAlice) return new(HttpStatusCode.Unauthorized);
            var person=subject switch
            {
                "bob"=>"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
                "rental-reviewer"=>"cccccccc-cccc-cccc-cccc-cccccccccccc",
                _=>"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
            };
            return Json(new WebAccount(subject, Guid.Parse(person),
                subject is "admin" or "rental-reviewer" ? ["Registered", "PlatformAdministrators"] : ["Registered"],
                subject == "old" ? ["orders", "basket"] : ["orders", "basket", "shops", "platform-admin"], true));
        }
        if (PlatformUnavailable) return new(HttpStatusCode.ServiceUnavailable);
        if (path == "/api/community-captains/access") return Json(new WebMaintenanceAccess(subject == "admin", subject == "captain", subject == "finance"));
        if (path == "/api/platform/listing-library/G08/2")
            return subject == "admin"
                ? Json(new eShop.StoreCommerce.ListingLibraryVersion(
                    new("G08",2,"单点热菜新版","餐饮菜品","按盘","番茄炒蛋","餐饮草稿",
                        [new("dish_portion","每盘净份量","text",true)]) { DraftOnly=true },
                    "Draft", 2, [], new string('A',64), [new(ListingSampleKey,"新版示例主图")]))
                : new(HttpStatusCode.Forbidden);
        WebShop[] shops = [new(10, "春风便利店", "便利店", "示例街 10 号", subject != "bob", Role: "Owner"),
            new(20, "邻里生鲜", "生鲜店", "示例街 20 号", subject == "bob", IsStaff: subject == "bob", Role: "Cashier")];
        if (ShopResting) shops = shops.Select(shop=>shop with { IsOpen=false, BusinessHoursMessage="本店休息中，仍可下单，营业后处理。" }).ToArray();
        if (path == "/api/shops/directory") return Json(request.RequestUri.Query.Contains("operations=true", StringComparison.Ordinal)
            ? RevokeShop ? Array.Empty<WebShop>() : subject switch { "alice" or "admin" => [shops[0]], "bob" => [shops[1]], _ => [] }
            : request.RequestUri.Query.Contains("history=true", StringComparison.Ordinal)
                ? shops.Append(new WebShop(30, "历史店铺", "旧店", "旧街", false)).ToArray() : shops);
        const string listingRoot="/api/hosted-shops/10/api/listing-templates";
        if(RentalSampleDraft is {} sample&&request.Method==HttpMethod.Get)
        {
            if(path==listingRoot+$"/drafts/{sample.DraftKey:D}")return Json(sample);
            if(path==listingRoot+$"/service-agreements/draft/{sample.DraftKey:D}")
                return Json(new eShop.StoreCommerce.ListingServiceAgreement("租用补充条款（示例）",RentalSimulationTerms.Supplement,2));
        }
        if(path==listingRoot)return Json(new eShop.StoreCommerce.ListingEditTemplate[]
        {
            new("S11",1,"房源与场地引荐","服务商品","先核对需求及报价","仓库引荐","正式签约后核验",
                [new("scope","引荐范围","text",true),new("base_fee","基础引荐费","money",true),new("result_fee","成交佣金","money",true),
                    new("evidence_introduction","基础服务验收凭据","choice",true,Options:["双方在订单内确认","交付文件"]),
                    new("evidence_deal","成交证据核验凭据","choice",true,Options:["正式签约凭据，经平台独立复核"])])
            {
                ServiceFamily="引荐与撮合",
                Agreement=new(["scope"],["base_fee","result_fee"],[],
                    [new("introduction","基础服务验收","核对授权及对接明细"),new("deal","成交证据核验","仅核对正式签约")])
            },
            new("S25",2,"设备与道具租用","服务商品","先核对租期、租金及押金","活动音响租用","核对租物编号和归还状态",
                [new("scope","实物编号清单","text",true),new("rental_fee","租金","money",true),new("deposit","押金","money",true),
                    new("evidence_return","归还凭据","choice",true,Options:["双方签字凭证"])])
            {
                ServiceFamily="礼艺、影像与设备租用",DraftOnly=true,
                Agreement=new(["scope"],["rental_fee","deposit"],[],[new("return","租物归还","按编号核对实物和归还状态")])
            },
            new("G08",1,"单点热菜","餐饮菜品","固定份量，按所选交付方式出餐","番茄炒蛋","记录售价、份量和交付方式。",
                [new("price","每盘售价","money",true,0.01m),new("dish_portion","每盘份量（克数或参考人数）","text",true),
                    new("allergens","已知过敏原及共用设备提示","text",true)]) { DraftOnly=true }
        });
        if(path==listingRoot+"/galleries/template/S11")
            return Json(ListingPhotos with { Samples=[new(ListingSampleKey,"住宅租房中介","/images/demo-housing-referral.png")] });
        if(path==listingRoot+$"/galleries/template/S11/samples/{ListingSampleKey:D}"&&request.Method==HttpMethod.Post)
        {
            if(!ListingPhotos.Images.Any(image=>image.ImageKey==ListingSampleKey))
                ListingPhotos=new(ListingPhotos.Revision+1,
                    [..ListingPhotos.Images,new(ListingSampleKey,ListingPhotos.Images.Length==0,ListingPhotos.Images.Length)]);
            return Json(ListingPhotos);
        }
        if(path.StartsWith(listingRoot+"/galleries/template/S11/",StringComparison.Ordinal)&&request.Method==HttpMethod.Put
            &&Guid.TryParse(path.Split('/').Last(),out var imageKey))
        {
            ListingPhotos=new(ListingPhotos.Revision+1,
                [..ListingPhotos.Images,new(imageKey,ListingPhotos.Images.Length==0,ListingPhotos.Images.Length)]);
            return Json(ListingPhotos);
        }
        if(path==listingRoot+"/service-agreements/template/S11")
        {
            if(request.Method==HttpMethod.Put)
            {
                var input=request.Content!.ReadFromJsonAsync<eShop.StoreCommerce.SaveListingServiceAgreement>().GetAwaiter().GetResult()!;
                ListingAgreement=new(input.Title,input.Body,input.Revision+1);
            }
            return Json(ListingAgreement);
        }
        if(listingDraft is not null&&path==listingRoot+$"/service-agreements/draft/{listingDraft.DraftKey:D}")return Json(ListingAgreement);
        if(listingDraft is not null&&path==listingRoot+$"/galleries/draft/{listingDraft.DraftKey:D}")
            return Json(new eShop.StoreCommerce.ListingGallery(1,[new(ListingSampleKey,true,0)]));
        if(path==listingRoot+"/drafts")return Json(new eShop.StoreCommerce.ListingEditDraftPage(listingDraft is null?[]:
            [new(listingDraft.DraftKey,listingDraft.TemplateCode,listingDraft.Title,listingDraft.Revision,listingDraft.UpdatedAt)],1,false));
        if(path.StartsWith(listingRoot+"/drafts/",StringComparison.Ordinal)&&Guid.TryParse(path.Split('/').Last(),out var listingKey))
        {
            if(request.Method==HttpMethod.Get)return listingDraft?.DraftKey==listingKey?Json(listingDraft):new(HttpStatusCode.NotFound);
            ListingSave=System.Text.Json.JsonSerializer.Deserialize<eShop.StoreCommerce.SaveListingEditDraft>(
                request.Content!.ReadAsStringAsync().GetAwaiter().GetResult(),new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            listingDraft=new(listingKey,ListingSave.TemplateCode,ListingSave.TemplateVersion,ListingSave.Title,ListingSave.Fields,ListingSave.Revision+1,DateTime.UtcNow,[]);
            return Json(listingDraft);
        }
        if (path.EndsWith("/api/shop/capabilities", StringComparison.Ordinal))
        {
            if (RevokeShop) return new(HttpStatusCode.Forbidden);
            return Json(new WebShopCapabilities(1, 1, WriteMode, WriteMode == 0, WriteMode == 0,
                RoleChanged ? "Viewer" : subject == "bob" ? "Cashier" : "Owner"));
        }
        return new(HttpStatusCode.NotFound);
    }
    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}

public sealed class TestBrowser(HttpClient client) : IDisposable
{
    public CookieContainer Cookies { get; } = new();
    private readonly Uri origin = new("https://web.test");
    public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri(origin, path)));
    public async Task<WebWorkspace> ContextAsync()
    {
        using var response = await GetAsync("/__test/context");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WebWorkspace>())!;
    }
    public async Task<HttpResponseMessage> SelectAsync(string kind, string shop, string returnUrl = "/operations", bool antiforgery = true)
    {
        var fields = new Dictionary<string, string> { ["kind"] = kind, ["shopId"] = shop, ["returnUrl"] = returnUrl };
        if (antiforgery)
        {
            using var token = await GetAsync("/__test/token");
            fields["__RequestVerificationToken"] = (await token.Content.ReadFromJsonAsync<string>())!;
        }
        return await SendAsync(new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "/context/shop")) { Content = new FormUrlEncodedContent(fields) });
    }
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        var cookies = Cookies.GetCookieHeader(request.RequestUri!);
        if (cookies.Length > 0) request.Headers.Add("Cookie", cookies);
        var response = await client.SendAsync(request);
        if (response.Headers.TryGetValues("Set-Cookie", out var values)) foreach (var value in values) Cookies.SetCookies(origin, value);
        return response;
    }
    public void Dispose() => client.Dispose();
}
