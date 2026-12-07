var builder = WebApplication.CreateBuilder(args);
#pragma warning disable CA1416
if(builder.Environment.IsDevelopment()&&OperatingSystem.IsWindows())
    builder.Logging.AddFilter<Microsoft.Extensions.Logging.EventLog.EventLogLoggerProvider>(null,LogLevel.None);
#pragma warning restore CA1416

builder.AddServiceDefaults();

builder.Services.AddControllersWithViews();
// 同一主机并存多套环境时（例如预发布 443 与 release 通道 8444），防伪 Cookie 默认同名；
// 浏览器 Cookie 不区分端口，两套密钥环不同就会互相覆盖，表现为对方登录页“已失效”。
// 需要并存的环境用 Antiforgery:CookieName 给各自一个独立名，默认保持框架行为。
if (builder.Configuration["Antiforgery:CookieName"] is { Length: > 0 } antiforgeryCookieName)
    builder.Services.Configure<Microsoft.AspNetCore.Antiforgery.AntiforgeryOptions>(options => options.Cookie.Name = antiforgeryCookieName);
builder.Services.AddSingleton<eShop.Identity.API.Services.ContactDiscoveryRuntime>();
builder.Services.AddHealthChecks().AddCheck<eShop.Identity.API.Services.ContactDiscoveryReadiness>("contact-discovery",tags:["ready"]);
builder.Services.AddSingleton<eShop.Identity.API.Services.ContactDiscoverySessions>();
builder.Services.AddHostedService(services=>services.GetRequiredService<eShop.Identity.API.Services.ContactDiscoverySessions>());

builder.AddNpgsqlDbContext<ApplicationDbContext>("identitydb");

// Apply database migration automatically. Note that this approach is not
// recommended for production scenarios. Consider generating SQL scripts from
// migrations instead.
builder.Services.AddMigration<ApplicationDbContext, UsersSeed>();

builder.Services.AddIdentity<ApplicationUser, IdentityRole>()
        .AddEntityFrameworkStores<ApplicationDbContext>()
        .AddDefaultTokenProviders();
builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = "Bearer";
        options.DefaultChallengeScheme = "Bearer";
    })
    .AddJwtBearer("Bearer", options =>
    {
        options.Authority = builder.Configuration["Identity:Url"] ?? "https://localhost:5243";
        options.RequireHttpsMetadata = false;
        options.BackchannelHttpHandler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        options.TokenValidationParameters.ValidateAudience = false;
        options.TokenValidationParameters.ValidIssuers = [PublicIdentityEndpoint.GetIssuer(builder.Configuration),builder.Configuration["Identity:Url"]??"https://localhost:5243"];
        options.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var current=await context.HttpContext.RequestServices.GetRequiredService<AccountSessionAuthority>()
                    .ProjectAsync(context.Principal!,context.HttpContext.RequestAborted);
                if(current is null)context.Fail("账号或会话已失效。");else context.Principal=current;
            }
        };
    });
builder.Services.AddScoped<eShop.Identity.API.Services.AccessTokenValidator>();
builder.Services.AddTransient<eShop.Identity.API.Services.SessionTokenIssuer>();
builder.Services.AddScoped<AccountIdentityDirectory>();
builder.Services.AddScoped<AccountSessionAuthority>();
builder.Services.AddScoped<AccountSessionService>();
builder.Services.AddScoped<PersistentAccountSessions>();
builder.Services.AddSingleton(TimeProvider.System);
var ledgerRelayLimits = builder.Configuration.GetSection("LedgerRelay").Get<LedgerRelayLimits>() ?? new();
ledgerRelayLimits.Validate();
builder.Services.AddSingleton(ledgerRelayLimits);
builder.Services.AddSingleton<LedgerRelayCache>();
builder.Services.AddSingleton<LedgerRelayHub>();
builder.Services.AddHostedService(services => services.GetRequiredService<LedgerRelayHub>());
builder.Services.AddScoped<GuestAccountService>();
builder.Services.AddScoped<CustomerPasswordResetService>();
builder.Services.AddContactRecovery();
builder.Services.AddPosCustomerTrafficProtection();
builder.Services.AddScoped<DatabaseAccountPermissions>();
builder.Services.AddScoped<IAccountPermissionStore>(services=>services.GetRequiredService<DatabaseAccountPermissions>());


builder.Services.AddAuthorizationBuilder()
    .AddPolicy("PlatformAdmin", eShop.ServiceDefaults.SystemAdministrator.ConfigurePolicy);

builder.Services.AddIdentityServer(options =>
{
    // Duende IdentityServer 7 取消了 UserInteraction 交互页地址的默认值。
    // 不配 LoginUrl 时，未登录请求走到 authorize 会在 LoginPageResult 里抛
    // ArgumentNullException(redirectUrl)，表现为登录接口 500、手机端点登录白屏。
    // 同理 LoginReturnUrlParameter / LogoutReturnUrlParameter 也要显式给值，
    // 否则会退一步抛 ArgumentNullException(returnUrlParameterName)。
    options.UserInteraction.LoginUrl = "/Account/Login";
    options.UserInteraction.LoginReturnUrlParameter = "ReturnUrl";
    options.UserInteraction.LogoutUrl = "/Account/Logout";

    // Keep the issuer stable when both the HTTP and HTTPS development listeners
    // are enabled. Clients and token validators use the HTTPS endpoint.
    options.IssuerUri = eShop.Identity.API.Configuration.PublicIdentityEndpoint.GetIssuer(builder.Configuration);
    options.Authentication.CookieLifetime = TimeSpan.FromHours(2);
    // API authentication uses Bearer, while browser authorization must read the Identity login cookie.
    options.Authentication.CookieAuthenticationScheme = IdentityConstants.ApplicationScheme;

    options.Events.RaiseErrorEvents = true;
    options.Events.RaiseInformationEvents = true;
    options.Events.RaiseFailureEvents = true;
    options.Events.RaiseSuccessEvents = true;

    // TODO: Remove this line in production.
    options.KeyManagement.Enabled = false;
})
.AddInMemoryIdentityResources(Config.GetResources())
.AddInMemoryApiScopes(Config.GetApiScopes())
.AddInMemoryApiResources(Config.GetApis())
.AddInMemoryClients(Config.GetClients(builder.Configuration))
.AddAspNetIdentity<ApplicationUser>()
// TODO: Not recommended for production - you need to store your key material somewhere secure
.AddDeveloperSigningCredential()
.AddOperationalStore<OperationalDbContext>(options =>
{
    options.ConfigureDbContext = db => db.UseNpgsql(builder.Configuration.GetConnectionString("identitydb"),
        pg => pg.MigrationsHistoryTable("__OperationalMigrationsHistory"));
})
.AddServerSideSessions();

builder.Services.AddTransient<IResourceStore, DatabaseResourceStore>();
builder.Services.AddTransient<IEventSink, DatabaseIdentityEventSink>();
builder.Services.AddTransient<Duende.IdentityServer.Validation.ICustomTokenValidator, DatabaseTokenValidator>();
builder.Services.AddMigration<OperationalDbContext>(async (_, services) =>
{
    await services.GetRequiredService<PersistentAccountSessions>().MigrateAsync(CancellationToken.None);
});

builder.Services.AddTransient<IProfileService, ProfileService>();
builder.Services.AddTransient<Duende.IdentityServer.Validation.ICustomTokenRequestValidator, eShop.Identity.API.Services.LoginActivityValidator>();
builder.Services.AddTransient<Duende.IdentityServer.Validation.IExtensionGrantValidator, eShop.Identity.API.Services.GuestGrantValidator>();
builder.Services.AddTransient<ILoginService<ApplicationUser>, EFLoginService>();
builder.Services.AddTransient<IRedirectService, RedirectService>();
builder.Services.AddHostedService<eShop.Identity.API.Services.GuestCleanupService>();

var app = builder.Build();

app.UsePublicIdentityEndpoint(builder.Configuration);
app.MapDefaultEndpoints();

app.UseStaticFiles();

// This cookie policy fixes login issues with Chrome 80+ using HTTP
app.UseCookiePolicy(new CookiePolicyOptions { MinimumSameSitePolicy = SameSiteMode.Lax });
app.UseMiddleware<eShop.Identity.API.Middleware.ExceptionLogMiddleware>();
app.UseRouting();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.UseRateLimiter();
app.UseIdentityServer();
app.UseAuthorization();

app.MapDefaultControllerRoute();

app.Run();
