using eShop.Basket.API.Grpc;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.OrderStatus.IntegrationEvents;
using eShop.WebApp.Services.Workspace;
using eShop.WebAppComponents.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.AI;
using Microsoft.IdentityModel.JsonWebTokens;

public static class Extensions
{
    public static void AddApplicationServices(this IHostApplicationBuilder builder)
    {
        builder.AddAuthenticationServices();

        builder.AddRabbitMqEventBus("EventBus")
               .AddEventBusSubscriptions();

        builder.Services.AddHttpForwarderWithServiceDiscovery();

        // Application services
        builder.Services.AddScoped<BasketState>();
        builder.Services.AddSingleton<BasketService>();
        builder.Services.AddSingleton<OrderStatusNotificationService>();
        builder.Services.AddSingleton<IProductImageUrlProvider, ProductImageUrlProvider>();
        builder.AddAIServices();

        // HTTP and GRPC client registrations
        builder.Services.AddGrpcClient<Basket.BasketClient>(o => o.Address = new("http://basket-api"))
            .AddAuthToken();

        builder.Services.AddHttpClient<CatalogService>(o => o.BaseAddress = new("https+http://catalog-api"))
            .AddApiVersion(2.0)
            .AddAuthToken();

        builder.Services.AddHttpClient<OrderingService>(o => o.BaseAddress = new("https+http://ordering-api"))
            .AddApiVersion(1.0)
            .AddAuthToken();
    }

    public static void AddWebWorkspaceServices(this IHostApplicationBuilder builder)
    {
        builder.Services.AddScoped<LogOutService>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<WebWorkspaceClient>();
        builder.Services.AddScoped<WebWorkspaceContext>();
        builder.Services.AddScoped<WebShopSelection>();
        builder.Services.AddScoped<WebDeviceIdentity>();
        builder.Services.AddScoped<WebStoreClient>();
        builder.Services.AddScoped<WebCustomerCarts>();
        builder.Services.AddScoped<WebStoreContext>();
        builder.Services.AddScoped<WebStoreForms>();
        builder.Services.AddScoped<WebStoreCommands>();
        builder.Services.AddScoped<eShop.WebApp.Services.Operations.WebOperationService>();
        builder.Services.AddScoped<eShop.WebApp.Services.Maintenance.WebMaintenanceService>();
        builder.Services.AddScoped<eShop.WebApp.Services.Operations.WebOperationLookups>();
        builder.Services.AddSingleton<eShop.WebApp.Services.Operations.WebOperationReceipts>();
        builder.Services.AddSingleton<WebMessageDrafts>();
        builder.Services.AddScoped<WebMessageService>();
        builder.Services.AddScoped<WebMessageOutbox>();
        // The backend caps attachments at 20 MB. Keep valid multipart sections in bounded
        // memory, matching temporary drafts, without depending on an OS temp-directory ACL.
        builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
        {
            options.MemoryBufferThreshold = 20 * 1024 * 1024;
            options.MultipartBodyLengthLimit = 20 * 1024 * 1024;
            options.ValueLengthLimit = 16 * 1024;
        });
        builder.Services.AddScoped<WebSessionEvents>();
        builder.Services.AddHttpClient("WebIdentity", client =>
        {
            client.BaseAddress = new Uri(builder.Configuration.GetRequiredValue("IdentityUrl").TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(8);
        });
        builder.Services.AddHttpClient("WebPlatform", client =>
        {
            client.BaseAddress = new Uri((builder.Configuration["PlatformApiUrl"] ?? "https+http://platform-admin-api").TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(10);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            // Local Aspire service traffic must not be sent through the workstation proxy.
            UseProxy = !builder.Environment.IsDevelopment()
        });
        // User mutations carry cart revisions / checkout request IDs. Never automatically replay them.
#pragma warning disable EXTEXP0001
        builder.Services.AddHttpClient("WebIdentityWrite", client =>
        {
            client.BaseAddress = new Uri(builder.Configuration.GetRequiredValue("IdentityUrl").TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(20);
        }).RemoveAllResilienceHandlers();
        builder.Services.AddHttpClient("WebCommerce", client =>
        {
            client.BaseAddress = new Uri((builder.Configuration["PlatformApiUrl"] ?? "https+http://platform-admin-api").TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(20);
            client.MaxResponseContentBufferSize = 32 * 1024 * 1024;
        }).RemoveAllResilienceHandlers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            UseProxy = !builder.Environment.IsDevelopment()
        });
        builder.Services.AddHttpClient("WebTemplateCatalog",client=>{
            client.BaseAddress=new Uri((builder.Configuration["CatalogUrl"]??"https+http://catalog-api").TrimEnd('/')+"/");client.Timeout=TimeSpan.FromSeconds(20);
        }).RemoveAllResilienceHandlers().ConfigurePrimaryHttpMessageHandler(()=>new SocketsHttpHandler{UseProxy=!builder.Environment.IsDevelopment()});
#pragma warning restore EXTEXP0001
    }

    public static void AddEventBusSubscriptions(this IEventBusBuilder eventBus)
    {
        eventBus.AddSubscription<OrderStatusChangedToAwaitingValidationIntegrationEvent, OrderStatusChangedToAwaitingValidationIntegrationEventHandler>();
        eventBus.AddSubscription<OrderStatusChangedToPaidIntegrationEvent, OrderStatusChangedToPaidIntegrationEventHandler>();
        eventBus.AddSubscription<OrderStatusChangedToStockConfirmedIntegrationEvent, OrderStatusChangedToStockConfirmedIntegrationEventHandler>();
        eventBus.AddSubscription<OrderStatusChangedToShippedIntegrationEvent, OrderStatusChangedToShippedIntegrationEventHandler>();
        eventBus.AddSubscription<OrderStatusChangedToCancelledIntegrationEvent, OrderStatusChangedToCancelledIntegrationEventHandler>();
        eventBus.AddSubscription<OrderStatusChangedToSubmittedIntegrationEvent, OrderStatusChangedToSubmittedIntegrationEventHandler>();
    }

    public static void AddAuthenticationServices(this IHostApplicationBuilder builder)
    {
        // Admit a bounded legacy cookie header so the application can expire it.
        // Normal request limits are enforced again after removing obsolete WebApp cookies.
        builder.Services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(options =>
        {
            options.Limits.MaxRequestHeadersTotalSize = 1024 * 1024;
            options.Limits.MaxRequestHeaderCount = 1024;
            options.Limits.Http2.MaxRequestHeaderFieldSize = 1024 * 1024;
        });
        builder.AddWebWorkspaceServices();
        var configuration = builder.Configuration;
        var services = builder.Services;

        JsonWebTokenHandler.DefaultInboundClaimTypeMap.Remove("sub");

        var identityUrl = configuration.GetRequiredValue("IdentityUrl");
        var callBackUrl = configuration.GetRequiredValue("CallBackUrl");
        var sessionCookieLifetime = configuration.GetValue("SessionCookieLifetimeMinutes", 60);

        // Add Authentication services
        services.AddAuthorization();
        services.AddAuthentication(options =>
        {
            options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
        })
        .AddCookie(options =>
        {
            options.Cookie.Name = "eshop.web.session";
            options.ExpireTimeSpan = TimeSpan.FromMinutes(sessionCookieLifetime);
            options.EventsType = typeof(WebSessionEvents);
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        })
        .AddOpenIdConnect(options =>
        {
            options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.Authority = identityUrl;
            options.SignedOutRedirectUri = callBackUrl;
            options.ClientId = "webapp";
            options.ClientSecret = "secret";
            options.ResponseType = "code";
            options.UsePkce = true;
            // Put the challenge and callback under one cookie path. Cookies from previous
            // callback paths must not be sent with new sign-ins.
            options.CallbackPath = "/user/login/complete";
            options.CorrelationCookie.Name = "eshop.web.oidc.correlation.";
            options.NonceCookie.Name = "eshop.web.oidc.nonce.";
            options.CorrelationCookie.Path = "/user/login";
            options.NonceCookie.Path = "/user/login";
            // Give abandoned attempts a bounded browser-side lifetime, including after a retry.
            var loginAttemptLifetime = TimeSpan.FromMinutes(10);
            options.RemoteAuthenticationTimeout = loginAttemptLifetime;
            options.ProtocolValidator.NonceLifetime = loginAttemptLifetime;
            options.CorrelationCookie.MaxAge = loginAttemptLifetime;
            options.NonceCookie.MaxAge = loginAttemptLifetime;
            options.MapInboundClaims = false;
            options.TokenValidationParameters.NameClaimType = "name";
            options.TokenValidationParameters.RoleClaimType = "role";
            options.SaveTokens = true;
            options.GetClaimsFromUserInfoEndpoint = true;
            options.ClaimActions.MapUniqueJsonKey("preferred_username", "preferred_username");
            options.RequireHttpsMetadata = false;
            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.Scope.Add("orders");
            options.Scope.Add("basket");
            options.Scope.Add("roles");
            options.Scope.Add("shops");
            options.Scope.Add("platform-admin");
            options.Events.OnRedirectToIdentityProvider = context =>
            {
                // A new challenge supersedes unfinished attempts in this browser.
                foreach (var name in context.Request.Cookies.Keys)
                {
                    if (name.StartsWith(context.Options.CorrelationCookie.Name!, StringComparison.Ordinal))
                        context.Response.Cookies.Delete(name, context.Options.CorrelationCookie.Build(context.HttpContext));
                    else if (name.StartsWith(context.Options.NonceCookie.Name!, StringComparison.Ordinal))
                        context.Response.Cookies.Delete(name, context.Options.NonceCookie.Build(context.HttpContext));
                }

                var device = context.HttpContext.RequestServices.GetRequiredService<WebDeviceIdentity>();
                context.ProtocolMessage.SetParameter("machine_id", device.GetOrCreate(context.HttpContext));
                return Task.CompletedTask;
            };
        });

        // Blazor auth services
        services.AddScoped<AuthenticationStateProvider, ServerAuthenticationStateProvider>();
        services.AddCascadingAuthenticationState();
    }

    private static void AddAIServices(this IHostApplicationBuilder builder)
    {
        ChatClientBuilder? chatClientBuilder = null;
        if (builder.Configuration["OllamaEnabled"] is string ollamaEnabled && bool.Parse(ollamaEnabled))
        {
            chatClientBuilder = builder.AddOllamaApiClient("chat")
                .AddChatClient();
        }
        else if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("chatModel")))
        {
            chatClientBuilder = builder.AddOpenAIClientFromConfiguration("chatModel")
                .AddChatClient();
        }

        chatClientBuilder?.UseFunctionInvocation();
    }

    public static async Task<string?> GetBuyerIdAsync(this AuthenticationStateProvider authenticationStateProvider)
    {
        var authState = await authenticationStateProvider.GetAuthenticationStateAsync();
        var user = authState.User;
        return user.FindFirst("sub")?.Value;
    }

    public static async Task<string?> GetUserNameAsync(this AuthenticationStateProvider authenticationStateProvider)
    {
        var authState = await authenticationStateProvider.GetAuthenticationStateAsync();
        var user = authState.User;
        return user.FindFirst("name")?.Value;
    }
}
