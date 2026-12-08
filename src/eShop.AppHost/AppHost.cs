using System.IO.Pipes;
using Aspire.Hosting.Dotnet;
using eShop.AppHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;

// Remove the legacy process-wide setting before Aspire starts any services.
Environment.SetEnvironmentVariable("AllowedHosts", null);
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

// Aspire 的“辅助后通道”(AuxiliaryBackchannelService) 只服务于 CLI/IDE 集成，它需要在
// %USERPROFILE%\.aspire\cli\bch 上重设所有者 + 受保护 ACL；写不进去时会抛
// UnauthorizedAccessException，而 BackgroundService 抛异常默认 StopHost，把整个本地编排
// 带停（表现为紧接着的 "Hosting failed to start: TaskCanceledException"）。这里降级为仅记录。
builder.Services.Configure<HostOptions>(
    options => options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);

builder.AddForwardedHeaders();

var gatewayPublicUrl = builder.Configuration["PlatformGateway:PublicUrl"]?.TrimEnd('/');
var gatewayIdentityUrl = string.IsNullOrWhiteSpace(gatewayPublicUrl) ? null : $"{gatewayPublicUrl}/identity";
// A service credential, not a user identity. Only its hash is accepted from the identity database.
var introspectionSecret = builder.AddParameter("identity-introspection-secret",
    () => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)), secret: true);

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
// A persistent container lifetime alone does not preserve data when the container is recreated.
// Existing installations can pin their current volume via user secrets without moving any data.
// 同机拆卷（WK-20261208-08）：仓库编排默认使用开发独立卷，不再默认指向生产卷
// eshop-postgres-data；生产由发布副本与启动脚本显式钉住原卷，数据不迁移。
var postgresDataVolume = Extensions.ResolvePostgresDataVolume(builder.Configuration);
// 复用既有数据卷时必须固定密码（WK-20261208-06）：否则每次运行随机生成新密码，
// 与卷内已初始化的密码不符导致认证失败。密码经本地配置 Postgres:Password 注入，不入库。
var postgresPassword = builder.AddParameter("postgres-password",
    () => builder.Configuration["Postgres:Password"] ?? Guid.NewGuid().ToString("N"), secret: true);
var postgres = builder.AddPostgres("postgres", password: postgresPassword)
    .WithImage("ankane/pgvector")
    .WithImageTag("latest")
    .WithDataVolume(postgresDataVolume)
    .WithLifetime(ContainerLifetime.Persistent);
// 固定主机端口由启动脚本管理的 postgres 容器提供（WK-20261208-06），
// Aspire 的 WithHostPort 对持久容器不生效，这里不再尝试。


// 复用既有数据卷时经本地配置提供密码，端口动态读取 postgres 容器实际主机映射，
// 向各服务显式注入连接串，绕过 Aspire 随机密码参数（WK-20261208-06）。
// 未配置密码时返回 null，保持原资源生成行为。
string? FixedConn(string db) =>
    builder.Configuration["Postgres:FixedPort"] is { Length: > 0 } fp &&
    builder.Configuration["Postgres:Password"] is { Length: > 0 } pw
        ? $"Host=127.0.0.1;Port={fp};Database={db};Username=postgres;Password={pw}"
        : null;

var catalogDb = postgres.AddDatabase("catalogdb");
var identityDb = postgres.AddDatabase("identitydb");
var orderDb = postgres.AddDatabase("orderingdb");
var webhooksDb = postgres.AddDatabase("webhooksdb");
var shopDb = postgres.AddDatabase("shopdb");
var platformDb = postgres.AddDatabase("platformdb");
// 复用既有数据卷时（WK-20261208-06）：postgres 容器由启动脚本以固定端口/原密码管理，
// 编排不再自建容器（避免同卷双 postgres 锁冲突）；连接串经 FixedConn 显式注入。
if (builder.Configuration["Postgres:FixedPort"] is { Length: > 0 })
    builder.Resources.Remove(postgres.Resource);

var launchProfileName = ShouldUseHttpForEndpoints() ? "http" : "https";

// Services
var identityApi = builder.AddDotnetProject("identity-api", "../Identity.API", o => o.LaunchProfileName = launchProfileName)
    .WithEnvironment("Identity__IntrospectionSecret", introspectionSecret)
    .WithExternalHttpEndpoints()
    .WithEnvironment("DevelopmentAuthentication__Enabled", "false")
    .WithReference(identityDb)
    .WaitFor(identityDb)
    .WithHttpHealthCheck("/health");
if (FixedConn("identitydb") is { } identityConn) identityApi.WithEnvironment("ConnectionStrings__identitydb", identityConn);

var identityEndpoint = identityApi.GetEndpoint(launchProfileName);
// 身份服务自身也要校验 Bearer；不显式给地址时会回落到 https://localhost:5243（本机不可达），
// 每个带令牌的请求都要等一次元数据抓取失败。这里让它指向自己的本地端点。
identityApi.WithEnvironment("Identity__Url", identityEndpoint);
if (gatewayIdentityUrl is not null)
    identityApi.WithEnvironment("Identity__PublicUrl", gatewayIdentityUrl);
    
var basketApi = builder.AddDotnetProject("basket-api", "../Basket.API")
    .WithReference(redis)
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WithEnvironment("Identity__IntrospectionSecret", introspectionSecret)
    .WithEnvironment("Identity__Url", identityEndpoint);
redis.WithParentRelationship(basketApi);

var catalogApi = builder.AddDotnetProject("catalog-api", "../Catalog.API")
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WithReference(catalogDb);
if (FixedConn("catalogdb") is { } catalogConn) catalogApi.WithEnvironment("ConnectionStrings__catalogdb", catalogConn);

var shopApi = builder.AddDotnetProject("shop-api", "../Shop.API", o => o.LaunchProfileName = launchProfileName)
    .WithReference(shopDb)
    .WithReference(catalogApi)
    .WithExternalHttpEndpoints()
    .WithEnvironment("Identity__IntrospectionSecret", introspectionSecret)
    .WithEnvironment("Identity__Url", identityEndpoint)
    .WithEnvironment("Identity__Audience", "shops")
    .WithHttpHealthCheck("/health");
if (FixedConn("shopdb") is { } shopConn) shopApi.WithEnvironment("ConnectionStrings__shopdb", shopConn);

// Administration services are independently deployable. They are included in
// the full eShop AppHost so a development machine can run the platform and shop
// back offices together with the public APIs.
var platformAdminApi = builder.AddDotnetProject("platform-admin-api", "../PlatformAdmin.API")
    .WithEnvironment("ProductSharing__CatalogApiBase", catalogApi.GetEndpoint("http"))
    .WithEnvironment("ProductSharing__BasketApiBase", basketApi.GetEndpoint("http"))
    .WithReference(platformDb).WaitFor(platformDb)
    .WithExternalHttpEndpoints()
    .WithEnvironment("Identity__IntrospectionSecret", introspectionSecret)
    .WithEnvironment("Identity__Url", identityEndpoint)
    .WithEnvironment("Identity__Audience", "platform-admin")
    .WithHttpHealthCheck("/health");
if (FixedConn("platformdb") is { } platformConn) platformAdminApi.WithEnvironment("ConnectionStrings__platformdb", platformConn);

var shopAdminApi = builder.AddDotnetProject("shop-admin-api", "../ShopAdmin.API",
        options => options.ExcludeLaunchProfile = launchProfileName == "http")
    .WithReference(shopDb).WaitFor(shopDb)
    .WithExternalHttpEndpoints()
    .WithEnvironment("Identity__IntrospectionSecret", introspectionSecret)
    .WithEnvironment("Identity__Url", identityEndpoint)
    .WithEnvironment("Identity__Audience", "shops");
if (launchProfileName == "http") shopAdminApi.WithHttpEndpoint().WithEnvironment("ASPNETCORE_ENVIRONMENT", builder.Environment.EnvironmentName);
if (FixedConn("shopdb") is { } shopAdminConn) shopAdminApi.WithEnvironment("ConnectionStrings__shopdb", shopAdminConn);
shopAdminApi.WithHttpHealthCheck("/health");


var platformAdminEndpoint = platformAdminApi.GetEndpoint(launchProfileName);
shopApi.WithEnvironment("PlatformRegistry__Url",platformAdminApi.GetEndpoint("http"));
shopAdminApi.WithEnvironment("PlatformRegistry__Url",platformAdminApi.GetEndpoint("http"));
catalogApi.WithEnvironment("ShopStatus__PlatformBaseUrl", platformAdminApi.GetEndpoint("http"));
platformAdminApi.WithEnvironment("ShopProvisioning__PlatformBaseUrl", platformAdminEndpoint);

var orderingApi = builder.AddDotnetProject("ordering-api", "../Ordering.API")
    .WithReference(catalogApi)
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WithReference(orderDb).WaitFor(orderDb)
    .WithHttpHealthCheck("/health")
    .WithEnvironment("Identity__IntrospectionSecret", introspectionSecret)
    .WithEnvironment("Identity__Url", identityEndpoint);
if (FixedConn("orderingdb") is { } orderingConn) orderingApi.WithEnvironment("ConnectionStrings__orderingdb", orderingConn);

var orderProcessor = builder.AddDotnetProject("order-processor", "../OrderProcessor")
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WithReference(orderDb)
    .WaitFor(orderingApi); // wait for the orderingApi to be ready because that contains the EF migrations
if (FixedConn("orderingdb") is { } orderProcConn) orderProcessor.WithEnvironment("ConnectionStrings__orderingdb", orderProcConn);
    
builder.AddDotnetProject("payment-processor", "../PaymentProcessor")
    .WithReference(rabbitMq).WaitFor(rabbitMq);

var webHooksApi = builder.AddDotnetProject("webhooks-api", "../Webhooks.API")
    .WithReference(rabbitMq).WaitFor(rabbitMq)
    .WithReference(webhooksDb)
    .WithEnvironment("Identity__IntrospectionSecret", introspectionSecret)
    .WithEnvironment("Identity__Url", identityEndpoint);
if (FixedConn("webhooksdb") is { } webhooksConn) webHooksApi.WithEnvironment("ConnectionStrings__webhooksdb", webhooksConn);

// Reverse proxies
builder.AddYarp("mobile-bff")
    .WithExternalHttpEndpoints()
    .WithHostPort(builder.Configuration.GetValue<int?>("MobileBff:Port") ?? 11632)
    .ConfigureMobileBffRoutes(catalogApi, shopApi, shopAdminApi, platformAdminApi, orderingApi, identityApi);

// Stable loopback entry for the externally terminated HTTPS tunnel.
var gatewayPort = builder.Configuration.GetValue<int?>("PlatformGateway:Port") ?? 8080;
var gatewayListenUrl = $"http://127.0.0.1:{gatewayPort}";
var gatewayHosts = new List<string> { "localhost", "127.0.0.1", "[::1]" };
if (Uri.TryCreate(gatewayPublicUrl, UriKind.Absolute, out var gatewayOrigin))
    gatewayHosts.Add(gatewayOrigin.IdnHost);
var platformGateway = builder.AddDotnetProject("platform-gateway", "../PlatformGateway", options => options.ExcludeLaunchProfile = true)
    .WithHttpEndpoint(port: gatewayPort, targetPort: gatewayPort, isProxied: false)
    .WithEnvironment("Urls", gatewayListenUrl)
    .WithEnvironment("AllowedHosts", string.Join(";", gatewayHosts))
    .WithEnvironment("Gateway__PlatformUpstream", platformAdminApi.GetEndpoint("http"))
    .WithEnvironment("Gateway__IdentityUpstream", identityApi.GetEndpoint("http"));
if (gatewayIdentityUrl is not null)
{
    platformGateway.WithEnvironment("Gateway__PublicUrl", gatewayPublicUrl!);
    platformAdminApi.WithEnvironment("SelfHosting__PublicUrl", gatewayPublicUrl!)
        .WithEnvironment("SelfHosting__IdentityUrl", gatewayIdentityUrl);
}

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
    .WithReference(platformAdminApi)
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

foreach (var resource in builder.Resources)
{
    foreach (var endpoint in resource.Annotations.OfType<Aspire.Hosting.ApplicationModel.EndpointAnnotation>())
    {
        if (builder.Configuration.GetValue<int?>($"Resources:{resource.Name}:{endpoint.Name}:port") is { } port)
            endpoint.Port = port;
    }
}

// All backend services share the central error log, while retaining their own business databases.
// Production 下 /health 默认不映射（ServiceDefaults），编排的 WithHttpHealthCheck 依赖它；
// 这里把运维开关同步给全部服务（WK-20261208-06）。开发环境本就映射，无需开关。
var enableHealth = !builder.Environment.IsDevelopment();
foreach(var project in builder.Resources.OfType<DotnetProjectResource>())
{
    var rb = builder.CreateResourceBuilder(project);
    if (FixedConn("identitydb") is { } sysConn) rb.WithEnvironment("ConnectionStrings__systemlogs", sysConn);
    else rb.WithEnvironment("ConnectionStrings__systemlogs", identityDb.Resource.ConnectionStringExpression);
    if (enableHealth) rb.WithEnvironment("ESHOP_ENABLE_HEALTH_ENDPOINTS", "true");
}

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
