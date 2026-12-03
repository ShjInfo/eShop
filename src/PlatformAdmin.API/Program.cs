using System.Collections.Concurrent;
using System.Diagnostics;
using eShop.PlatformAdmin.API;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;

eShop.Shop.API.ShopSchemaMigrator.ValidateResources(typeof(Program).Assembly);

var builder = WebApplication.CreateBuilder(args);
// The local Windows event source can be read-only; keep console, OTLP and database diagnostics.
#pragma warning disable CA1416
if(builder.Environment.IsDevelopment()&&OperatingSystem.IsWindows())
    builder.Logging.AddFilter<Microsoft.Extensions.Logging.EventLog.EventLogLoggerProvider>(null,LogLevel.None);
#pragma warning restore CA1416
// A running local AppHost predates credentials added through Windows' environment editor.
// Import only these explicitly named backend settings, and only for local development.
if(builder.Environment.IsDevelopment())foreach(var name in new[]{"ApiHost","DeveloperId","ProjectId","CredentialId","PrivateKeyPath"})
    if(string.IsNullOrWhiteSpace(builder.Configuration["QWeather:"+name])&&Environment.GetEnvironmentVariable("QWeather__"+name,EnvironmentVariableTarget.User) is {} localWeatherSetting)
        builder.Configuration["QWeather:"+name]=localWeatherSetting;
// Keep local uploads outside disposable build output; explicit storage configuration wins.
if(builder.Environment.IsDevelopment()&&string.IsNullOrWhiteSpace(builder.Configuration["ShopProvisioning:StorageRoot"]))
    builder.Configuration["ShopProvisioning:StorageRoot"]=Path.Combine(builder.Environment.ContentRootPath,"App_Data","hosted-shop-storage");
HostedCheckoutPayment.ReadBaseUrl(builder.Configuration, builder.Environment);
builder.AddServiceDefaults();
builder.AddDefaultAuthentication();
builder.Services.AddOwnedResourceAuthorization();
builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
{
    options.TokenValidationParameters.ValidateAudience = true;
    options.TokenValidationParameters.ValidAudiences = ["platform-admin", "shops"];
    options.Events.OnMessageReceived = async context =>
    {
        await GroupBuyingPages.ReadBrowserSession(context);
        await QuotaAdminPages.ReadBrowserSession(context);
        await ProductShareBrowserSession.ReadBrowserSession(context);
    };
});
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("PlatformAdmin", SystemAdministrator.ConfigurePolicy)
    // Platform finance staff may read the ledger and record billing/collections; the
    // account setup, opening and allocation endpoints still require PlatformAdmin.
    .AddPolicy("PlatformFinance", policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => context.User.IsInRole("Registered") && !context.User.IsInRole("Guests")
            && (context.User.IsInRole(SystemAdministrator.Role) || context.User.IsInRole("PlatformProcurementFinance"))))
    .AddPolicy("ShopApplicant", policy => policy.RequireAuthenticatedUser().RequireClaim("scope", "shops")
        .RequireAssertion(context => context.User.IsInRole("Registered") && !context.User.IsInRole("Guests")));
builder.Services.AddHttpClient("ShopOwnerAuthorization", client => client.Timeout = TimeSpan.FromSeconds(30));
// One-time reset codes cannot safely be recovered by retrying the issuance request.
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient("CustomerPasswordReset", client => client.Timeout = TimeSpan.FromSeconds(30)).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
builder.Services.AddHttpClient("ShopApplicantDirectory", client => client.Timeout = TimeSpan.FromSeconds(5));
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient("ContactDiscovery",client=>client.Timeout=TimeSpan.FromSeconds(30)).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
builder.Services.AddHttpClient("PlatformMessageAccess", client => client.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddHttpClient("CurrencyReferenceRates",client=>client.Timeout=TimeSpan.FromSeconds(15));
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<QWeatherService>();
builder.Services.AddSingleton<WeatherConfigurationStore>();
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient("QWeather",client=>client.Timeout=TimeSpan.FromSeconds(8))
    .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AutomaticDecompression=System.Net.DecompressionMethods.GZip|System.Net.DecompressionMethods.Deflate,AllowAutoRedirect=false}).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
builder.Services.AddHttpClient("ProductShareCatalog", client =>
{
    var address = builder.Configuration["ProductSharing:CatalogApiBase"] ??
        (builder.Environment.IsDevelopment() ? "http://127.0.0.1:11632/catalog-api/" : "http://catalog-api:8080/");
    client.BaseAddress = new Uri(address.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddScoped<IProductShareReader, ProductShareReader>();
builder.Services.AddScoped<IProductShareCart, ProductShareCart>();
builder.Services.AddGrpcClient<eShop.Basket.API.Grpc.Basket.BasketClient>(client =>
    client.Address = new Uri(builder.Configuration["ProductSharing:BasketApiBase"] ??
        (builder.Environment.IsDevelopment() ? "http://localhost:5221" : "http://basket-api:8080")));
builder.Services.AddSingleton<EcbCurrencyRateProvider>();
builder.Services.AddProblemDetails();
builder.Services.AddRateLimiter(options =>
{
    options.AddFixedWindowLimiter("weather-configuration-test",limiter=>{limiter.PermitLimit=6;limiter.Window=TimeSpan.FromMinutes(1);limiter.QueueLimit=0;});
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("public-nearby", limiter =>
    {
        limiter.PermitLimit = 300;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });
});
builder.Services.AddMessagingTrafficProtection();
builder.Services.AddDataProtection();
builder.Services.AddSingleton<WitnessStorageProtection>();
builder.Services.AddSingleton<PlatformAdminRepository>();
builder.Services.AddSingleton<LocalListings>();
builder.Services.AddSingleton<ChatImageReader>();
builder.Services.AddScoped<CommunityCaptainService>();
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient("CommunityAccountExecution", client => client.Timeout = TimeSpan.FromSeconds(15)).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
builder.Services.AddSingleton<ShopProvisioningService>();
builder.Services.AddSingleton<HostedShopRuntime>();
builder.AddHostedShopRecovery();
builder.AddShopAiGuidance();
builder.AddShopDesign();
builder.AddFinancialServices();
builder.Services.AddSingleton<FeaturedProductCache>();
builder.Services.AddHostedService<HostedShopHealthWorker>();
builder.Services.AddHostedService<GroupBuyingReminder>();
builder.Services.AddShopDataExports();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<QuotaRepository>();
builder.Services.AddHostedService<QuotaCloseWorker>();
builder.Services.AddSingleton<SelfHostedProxy>();
builder.Services.AddSingleton<SelfHostedPackage>();
builder.Services.AddHostedService<ShopRuntimeStateWorker>();
builder.Services.AddHostedService<PrivateMailboxCleanup>();

var app = builder.Build();
await PlatformDatabase.InitializeAsync(builder.Configuration, CancellationToken.None);
await app.Services.GetRequiredService<PlatformAdminRepository>().EnsureSystemAdministratorAsync(
    SystemAdministrator.GetPersonGuid(builder.Configuration), CancellationToken.None);
var witnessRepository=app.Services.GetRequiredService<PlatformAdminRepository>();
while(true)
{
    var migrated=await witnessRepository.MigrateWitnessStorageBatchAsync(25,app.Lifetime.ApplicationStopping);
    if(migrated.Contracts+migrated.Excerpts==0)break;
    app.Logger.LogInformation("Witness storage migration committed. Contracts={Contracts} Excerpts={Excerpts}",migrated.Contracts,migrated.Excerpts);
}
var witnessVerified=await witnessRepository.VerifyWitnessStorageAsync(app.Lifetime.ApplicationStopping);
app.Logger.LogInformation("Witness storage verification completed. Contracts={Contracts} Excerpts={Excerpts}",witnessVerified.Contracts,witnessVerified.Excerpts);
app.MapDefaultEndpoints();
app.UseExceptionHandler();
app.Use(PlatformFeeAccounting.HandleClosedPeriodAsync);
app.UseAuthentication();
app.Use(PlatformAdminIdentityDiagnostics.CheckAsync);
app.UseAuthorization();
app.UseRateLimiter();
app.UseMiddleware<QuotaMiddleware>();
app.MapQuotaAdminPages();
app.MapShopApplications();
app.MapSelfHosting();
app.MapHostedShops();
app.MapGet("/api/platform/listing-templates",async(HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
    await IsPlatformAdminAsync(context,repository,ct)?Results.Ok(ListingTemplateCatalog.Templates.Select(t=>ListingTemplateCatalog.MaintenanceView(t))):Results.Forbid())
    .RequireAuthorization("PlatformAdmin");
app.MapGet("/api/platform/listing-templates/{code}",async(string code,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
    !await IsPlatformAdminAsync(context,repository,ct)?Results.Forbid():
    ListingTemplateCatalog.Templates.SingleOrDefault(t=>t.Code==code) is {} template?Results.Ok(ListingTemplateCatalog.MaintenanceView(template,details:true)):Results.NotFound())
    .RequireAuthorization("PlatformAdmin");
app.MapHostedShopRecovery();
app.MapShopAiGuidance();
app.MapShopVoucherEvidenceRecognition();
app.MapShopDesign();
app.MapFinancialServices();
app.MapShopDataExports();
app.MapNearbyShops();
app.MapProductSharePages();
app.MapProductShareCart();
app.MapShopContacts();
app.MapShopBusinessHours();
app.MapPlatformFestivals();
app.MapLifeTips();
app.MapShopLocation();
app.MapShopMapPromotion();
app.MapCommunityMapOffices();
app.MapCommunityWeather();
app.MapWeatherConfiguration();
app.MapPublicServiceCards();
app.MapContactInvitations();
app.MapLocalShopDiscovery();
app.MapLocalListings();
app.MapPublicMall();
app.MapFeaturedProducts();
app.MapGroupBuying();
app.MapGovernanceLedger();
app.MapPlatformFeeReports();
app.MapCommittee();
app.MapShopApplicationExtras();
app.MapShopApplicationImages();
app.MapShopAgreementSigning();
app.MapPlatformMessages();
app.MapPlatformChats();
app.MapCommunityCaptains();
app.MapShopCategoryManagement();
app.MapProductTags();
app.MapCurrencyDisplay();
app.UseStaticFiles();
app.MapGet("/map-config", (HttpContext context, IConfiguration config) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var key = config["AmapWeb:Key"];
    return string.IsNullOrWhiteSpace(key)
        ? Results.NotFound()
        : Results.Ok(new { key, securityJsCode = config["AmapWeb:BrowserSecurityCode"] });
}).AllowAnonymous();

app.MapGet("/api/shops/disabled-keys", async (PlatformAdminRepository repository, CancellationToken ct) =>
    Results.Ok(await repository.GetDisabledShopKeysAsync(ct)));

app.MapGet("/api/platform/shop-management", async (HttpContext context, PlatformAdminRepository repository, IHttpClientFactory clients, IConfiguration configuration, CancellationToken ct) =>
{
    if (!await IsPlatformAdminAsync(context, repository, ct)) return Results.Forbid();
    context.Response.Headers.CacheControl = "no-store";
    return Results.Ok(await ShopApplicantDirectory.ResolveShopsAsync(await repository.GetManagedShopsAsync(null, ct), context, clients, configuration, ct));
}).RequireAuthorization("PlatformAdmin");

app.MapGet("/api/platform/shop-management/districts",async(HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
{
    if(!await IsPlatformAdminAsync(context,repository,ct))return Results.Forbid();
    context.Response.Headers.CacheControl="no-store";
    return Results.Ok(await repository.GetShopDistrictOptionsAsync(ct));
}).RequireAuthorization("PlatformAdmin");

app.MapGet("/api/platform/shop-management/{id:int}", async (int id, HttpContext context, PlatformAdminRepository repository, IHttpClientFactory clients, IConfiguration configuration, CancellationToken ct) =>
{
    if (!await IsPlatformAdminAsync(context, repository, ct)) return Results.Forbid();
    context.Response.Headers.CacheControl = "no-store";
    var shop = (await ShopApplicantDirectory.ResolveShopsAsync(await repository.GetManagedShopsAsync(id, ct), context, clients, configuration, ct)).SingleOrDefault();
    return shop is null ? Results.NotFound(new { detail = "店铺不存在或已删除。" }) : Results.Ok(shop);
}).RequireAuthorization("PlatformAdmin");

app.MapPut("/api/platform/shop-management/{id:int}/status", async (int id, ChangeShopStatusRequest request, HttpContext context, PlatformAdminRepository repository, IHttpClientFactory clients, IConfiguration configuration, CancellationToken ct) =>
{
    if (!await IsPlatformAdminAsync(context, repository, ct)) return Results.Forbid();
    var actor = Guid.Parse(context.User.FindFirst("global_person_id")!.Value);
    try
    {
        var actorSubject = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var shop = await repository.SetShopStatusAsync(id, request, actor, ct, actorSubject);
        return Results.Ok((await ShopApplicantDirectory.ResolveShopsAsync([shop], context, clients, configuration, ct)).Single());
    }
    catch (ShopRegistrationException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
}).RequireAuthorization("PlatformAdmin");

app.MapGet("/api/platform/shops", async (HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    return Results.Ok(await repository.GetShopsAsync(cancellationToken));
})
    .RequireAuthorization("PlatformAdmin");

app.MapGet("/api/platform/customers", IdentityCustomerDirectory.GetAsync).RequireAuthorization("PlatformAdmin");
app.MapGet("/api/platform/customer-roles",IdentityCustomerDirectory.GetCustomerRolesAsync).RequireAuthorization("PlatformAdmin");
app.MapGet("/api/platform/customers/accounts/{userId}/roles",IdentityCustomerDirectory.GetRoleEditorAsync).RequireAuthorization("PlatformAdmin");
app.MapPut("/api/platform/customers/accounts/{userId}/roles",IdentityCustomerDirectory.SetRolesAsync).RequireAuthorization("PlatformAdmin");
app.MapPost("/api/platform/customers/accounts/{userId}/reset-password",IdentityCustomerDirectory.ResetPasswordAsync).RequireAuthorization("PlatformAdmin");
app.MapGet("/api/platform/activity-logs",IdentityCustomerDirectory.GetActivitiesAsync).RequireAuthorization("PlatformAdmin");
app.MapGet("/api/platform/logs",IdentityCustomerDirectory.GetLogsAsync).RequireAuthorization("PlatformAdmin");
app.MapPut("/api/platform/customers/accounts/{userId}/status",IdentityCustomerDirectory.SetStatusAsync).RequireAuthorization("PlatformAdmin");

app.MapPut("/api/platform/customers/{personGuid:guid}/status", async (Guid personGuid, CustomerStatusRequest request, HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    if(personGuid==SystemAdministrator.GetPersonGuid(context.RequestServices.GetRequiredService<IConfiguration>()))return Results.BadRequest(new{detail="系统管理员不能停用。"});
    try
    {
        // Disable identity first; enable it last. A partial network failure must not leave access enabled by accident.
        if(string.IsNullOrWhiteSpace(request.Reason)||request.Reason.Trim().Length>2000)return Results.BadRequest(new{detail="必须填写状态变更理由（1 至 2000 字）。"});
        if(!request.Active)await IdentityAccountStatus.SynchronizeAsync(context,personGuid,false,cancellationToken,request.Reason,request.ExpectedActive,request.OperationId);
        await repository.SetCustomerStatusAsync(personGuid,request.Active,cancellationToken);
        if(request.Active)await IdentityAccountStatus.SynchronizeAsync(context,personGuid,true,cancellationToken,request.Reason,request.ExpectedActive,request.OperationId);
        return Results.Ok();
    }
    catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
}).RequireAuthorization("PlatformAdmin");

app.MapDelete("/api/platform/customers/{personGuid:guid}", async (Guid personGuid, HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    var actor = context.User.FindFirst("global_person_id")?.Value;
    if (!Guid.TryParse(actor, out var actorPersonGuid)) return Results.Forbid();
    var result = await repository.DeleteCustomerAsync(personGuid, actorPersonGuid, cancellationToken);
    return result.Deleted ? Results.Ok(result) : result.HasEntities ? Results.Conflict(result) : Results.NotFound();
}).RequireAuthorization("PlatformAdmin");

app.MapPost("/api/platform/shops", async (RegisterShopRequest request, HttpContext context,
    PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();

    try
    {
        var shop = await repository.RegisterShopAsync(request, cancellationToken);
        return Results.Created($"/api/platform/shops/{shop.Id}", shop);
    }
    catch (ShopRegistrationException exception)
    {
        return Results.Problem(exception.Message, statusCode: exception.StatusCode);
    }
})
    .RequireAuthorization("PlatformAdmin");

app.MapGet("/api/platform/shops/{id:int}", async (int id, HttpContext context,
    PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    var shop = await repository.GetShopAsync(id, cancellationToken);
    return shop is null ? Results.NotFound() : Results.Ok(shop);
})
    .RequireAuthorization("PlatformAdmin");

app.MapPost("/api/platform/shops/{id:int}/provision", async (int id, HttpContext context,
    PlatformAdminRepository repository, ShopProvisioningService provisioning, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    try
    {
        return Results.Accepted($"/api/platform/shops/{id}", await provisioning.StartAsync(id, cancellationToken));
    }
    catch (ShopRegistrationException exception)
    {
        return Results.Problem(exception.Message, statusCode: exception.StatusCode);
    }
})
    .RequireAuthorization("PlatformAdmin");

app.MapGet("/api/platform/templates/products", async (HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    return Results.Ok(await repository.GetProductTemplatesAsync(cancellationToken));
})
    .RequireAuthorization("PlatformAdmin");

app.Run();

static async Task<bool> IsPlatformAdminAsync(HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken)
{
    var claim = context.User.FindFirst("global_person_id")?.Value;
    return Guid.TryParse(claim, out var globalPersonId)
        && await repository.IsPlatformAdminAsync(globalPersonId, cancellationToken);
}
