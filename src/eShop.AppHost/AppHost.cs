using System.IO.Pipes;
using eShop.AppHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;

var builder = DistributedApplication.CreateBuilder(args);

// AppHost 是开发期桌面进程。Windows 事件日志源 ".NET Runtime" 位于
// HKLM 下且默认只授予 TrustedInstaller 写权限，未提权运行时（Medium 完整性级别）
// 任何一条 Warning/Error 走 EventLog provider 都会抛 Win32 错误 5，而
// LoggerFactory 会把这个异常抛回调用方，最终把真正的启动错误盖掉并直接终止进程。
// 这里把该 provider 的日志级别过滤为 None，让 AppHost 只写控制台。
// CA1416：调用点已由 OperatingSystem.IsWindows() 保护，但分析器无法穿透 lambda。
#pragma warning disable CA1416
if (OperatingSystem.IsWindows())
{
    builder.Services.AddLogging(logging =>
        logging.AddFilter<EventLogLoggerProvider>(category: null, level: LogLevel.None));
}
#pragma warning restore CA1416

builder.AddForwardedHeaders();

// The Azure Container Apps environment is only needed for deployment. Registering
// it during a local run makes Aspire start Kubernetes resource monitoring, which
// can prevent the local dashboard and dependent services from becoming ready.
if (string.Equals(builder.Configuration["UseAzureContainerApps"], "true", StringComparison.OrdinalIgnoreCase))
{
    builder.AddAzureContainerAppEnvironment("aca");
}

var redis = builder.AddRedis("redis");
var rabbitMq = builder.AddRabbitMQ("eventbus")
    .WithLifetime(ContainerLifetime.Persistent);
var postgres = builder.AddPostgres("postgres")
    .WithImage("ankane/pgvector")
    .WithImageTag("latest")
    .WithLifetime(ContainerLifetime.Persistent);

var catalogDb = postgres.AddDatabase("catalogdb");
var identityDb = postgres.AddDatabase("identitydb");
var orderDb = postgres.AddDatabase("orderingdb");
var webhooksDb = postgres.AddDatabase("webhooksdb");
var shopDb = postgres.AddDatabase("shopdb");

var launchProfileName = ShouldUseHttpForEndpoints() ? "http" : "https";

// Services
var identityApi = builder.AddDotnetProject("identity-api", "../Identity.API", o => o.LaunchProfileName = launchProfileName)
    .WithExternalHttpEndpoints()
    .WithEnvironment("DevelopmentAuthentication__Enabled", "false")
    .WithReference(identityDb)
    .WithHttpHealthCheck("/health");

var identityEndpoint = identityApi.GetEndpoint(launchProfileName);
    
var basketApi = builder.AddDotnetProject("basket-api", "../Basket.API")
    .WithReference(redis)
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WithEnvironment("Identity__Url", identityEndpoint);
redis.WithParentRelationship(basketApi);

var catalogApi = builder.AddDotnetProject("catalog-api", "../Catalog.API")
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WithReference(catalogDb);

var shopApi = builder.AddDotnetProject("shop-api", "../Shop.API", o => o.LaunchProfileName = launchProfileName)
    .WithReference(shopDb)
    .WithReference(catalogApi)
    .WithExternalHttpEndpoints()
    .WithEnvironment("Identity__Url", identityEndpoint)
    .WithEnvironment("Identity__Audience", "shops")
    .WithHttpHealthCheck("/health");

// Administration services are independently deployable. They are included in
// the full eShop AppHost so a development machine can run the platform and shop
// back offices together with the public APIs.
var platformAdminApi = builder.AddDotnetProject("platform-admin-api", "../PlatformAdmin.API")
    .WithExternalHttpEndpoints()
    .WithEnvironment("Identity__Url", identityEndpoint)
    .WithEnvironment("Identity__Audience", "platform-admin")
    .WithHttpHealthCheck("/health");

var shopAdminApi = builder.AddDotnetProject("shop-admin-api", "../ShopAdmin.API")
    .WithExternalHttpEndpoints()
    .WithEnvironment("Identity__Url", identityEndpoint)
    .WithEnvironment("Identity__Audience", "shops")
    .WithHttpHealthCheck("/health");

var platformAdminEndpoint = platformAdminApi.GetEndpoint(launchProfileName);
platformAdminApi.WithEnvironment("ShopProvisioning__PlatformBaseUrl", platformAdminEndpoint);

var orderingApi = builder.AddDotnetProject("ordering-api", "../Ordering.API")
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WithReference(orderDb).WaitFor(orderDb)
    .WithHttpHealthCheck("/health")
    .WithEnvironment("Identity__Url", identityEndpoint);

builder.AddDotnetProject("order-processor", "../OrderProcessor")
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WithReference(orderDb)
    .WaitFor(orderingApi); // wait for the orderingApi to be ready because that contains the EF migrations
    
builder.AddDotnetProject("payment-processor", "../PaymentProcessor")
    .WithReference(rabbitMq).WaitFor(rabbitMq);

var webHooksApi = builder.AddDotnetProject("webhooks-api", "../Webhooks.API")
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WithReference(webhooksDb)
    .WithEnvironment("Identity__Url", identityEndpoint);

// Reverse proxies
builder.AddYarp("mobile-bff")
    .WithExternalHttpEndpoints()
    .WithHostPort(11632)
    .ConfigureMobileBffRoutes(catalogApi, shopApi, shopAdminApi, platformAdminApi, orderingApi, identityApi);

// Apps
var webhooksClient = builder.AddDotnetProject("webhooksclient", "../WebhookClient", o => o.LaunchProfileName = launchProfileName)
    .WithReference(webHooksApi)
    .WithEnvironment("IdentityUrl", identityEndpoint);

var webApp = builder.AddDotnetProject("webapp", "../WebApp", o => o.LaunchProfileName = launchProfileName)
    .WithExternalHttpEndpoints()
    .WithUrls(c => c.Urls.ForEach(u => u.DisplayText = $"Online Store ({u.Endpoint?.EndpointName})"))
    .WithReference(basketApi)
    .WithReference(catalogApi)
    .WithReference(orderingApi)
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WaitFor(identityApi)
    .WithEnvironment("IdentityUrl", identityEndpoint);

// Set UseFoundry=true to provision Microsoft Foundry for chat and embeddings.
bool useFoundry = Extensions.IsFoundryEnabled(builder.Configuration);
if (useFoundry)
{
    builder.AddFoundry(catalogApi, webApp);
}

bool useOllama = false;
if (useOllama)
{
    builder.AddOllama(catalogApi, webApp);
}

// Wire up the callback urls (self referencing)
webApp.WithEnvironment("CallBackUrl", webApp.GetEndpoint(launchProfileName));
webhooksClient.WithEnvironment("CallBackUrl", webhooksClient.GetEndpoint(launchProfileName));

// Identity has a reference to all of the apps for callback urls, this is a cyclic reference
identityApi.WithEnvironment("BasketApiClient", basketApi.GetEndpoint("http"))
           .WithEnvironment("OrderingApiClient", orderingApi.GetEndpoint("http"))
           .WithEnvironment("WebhooksApiClient", webHooksApi.GetEndpoint("http"))
           .WithEnvironment("WebhooksWebClient", webhooksClient.GetEndpoint(launchProfileName))
           .WithEnvironment("WebAppClient", webApp.GetEndpoint(launchProfileName));

builder.Build().Run();

// For test use only.
// Looks for an environment variable that forces the use of HTTP for all the endpoints. We
// are doing this for ease of running the Playwright tests in CI.
static bool ShouldUseHttpForEndpoints()
{
    const string EnvVarName = "ESHOP_USE_HTTP_ENDPOINTS";
    var envValue = Environment.GetEnvironmentVariable(EnvVarName);

    // Attempt to parse the environment variable value; return true if it's exactly "1".
    return int.TryParse(envValue, out int result) && result == 1;
}
