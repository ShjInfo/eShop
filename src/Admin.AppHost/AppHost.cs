using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using eShop.Admin.AppHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using Npgsql;

var builder = DistributedApplication.CreateBuilder(args);

// AppHost 是开发期桌面进程。Windows 事件日志源 ".NET Runtime" 位于 HKLM 下且默认只授予
// TrustedInstaller 写权限，未提权运行时（Medium 完整性级别）任何一条 Warning/Error 走
// EventLog provider 都会抛 Win32 错误 5，而 LoggerFactory 会把这个异常抛回调用方，
// 最终把真正的启动错误盖掉并直接终止进程。这里把该 provider 过滤为 None，只写控制台。
// CA1416：调用点已由 OperatingSystem.IsWindows() 保护，但分析器无法穿透 lambda。
#pragma warning disable CA1416
if (OperatingSystem.IsWindows())
{
    builder.Services.AddLogging(logging =>
        logging.AddFilter<EventLogLoggerProvider>(category: null, level: LogLevel.None));
}
#pragma warning restore CA1416

var mode = AdminHostingModeExtensions.Parse(builder.Configuration["AdminHosting:Mode"]);
var launchProfileName = UseHttpEndpoints() ? "http" : "https";
var identity = AdminIdentityConfiguration.Create(builder);
IResourceBuilder<DotnetProjectResource>? platformResource=null;

if (mode is AdminHostingMode.Platform or AdminHostingMode.Combined)
{
    var platformAdmin = builder.AddDotnetProject(
            "platform-admin-api",
            "../PlatformAdmin.API",
            options => options.LaunchProfileName = launchProfileName)
        .WithExternalHttpEndpoints()
        .WithHttpHealthCheck("/health");
    if (builder.Configuration.GetValue<int?>("Resources:platform-admin-api:http:port") is { } platformHttpPort)
        platformAdmin.WithEndpoint("http", endpoint => endpoint.Port = platformHttpPort);
    identity.Apply(platformAdmin, "platform-admin");

    ApplyConnectionString(builder.Configuration, platformAdmin, "platformdb");
    if(builder.Configuration.GetConnectionString("systemlogs") is {} platformLogs)
        platformAdmin.WithEnvironment("ConnectionStrings__systemlogs",platformLogs);
    platformResource=platformAdmin;
    platformAdmin.WithEnvironment("ShopProvisioning__PlatformBaseUrl",platformAdmin.GetEndpoint(launchProfileName));
}

if (mode is AdminHostingMode.Shop or AdminHostingMode.Combined)
{
    var shopAdmin = builder.AddDotnetProject(
            "shop-admin-api",
            "../ShopAdmin.API",
            options =>
            {
                if (launchProfileName == "http") options.ExcludeLaunchProfile = true;
                else options.LaunchProfileName = "ShopAdmin.API";
            })
        .WithExternalHttpEndpoints();
    if (launchProfileName == "http") shopAdmin.WithHttpEndpoint().WithEnvironment("ASPNETCORE_ENVIRONMENT", builder.Environment.EnvironmentName);
    shopAdmin.WithHttpHealthCheck("/health");
    identity.Apply(shopAdmin, "shops");

    ApplyConnectionString(builder.Configuration, shopAdmin, "shopdb");
    if(builder.Configuration.GetConnectionString("systemlogs") is {} shopLogs)
        shopAdmin.WithEnvironment("ConnectionStrings__systemlogs",shopLogs);
    if(platformResource is not null)shopAdmin.WithEnvironment("PlatformRegistry__Url",platformResource.GetEndpoint("http"));
    else if(builder.Configuration["AdminHosting:PlatformBaseUrl"] is {} platformUrl)
        shopAdmin.WithEnvironment("PlatformRegistry__Url",platformUrl);

    var storageRoot = builder.Configuration["AdminHosting:ShopStorageRoot"];
    if (!string.IsNullOrWhiteSpace(storageRoot))
    {
        shopAdmin.WithEnvironment("ShopStorage__Root", storageRoot);
    }
}

builder.Build().Run();

static void ApplyConnectionString(
    IConfiguration configuration,
    IResourceBuilder<DotnetProjectResource> resource,
    string name)
{
    var connectionString = configuration.GetConnectionString(name);
    if (string.IsNullOrWhiteSpace(connectionString))throw new InvalidOperationException($"必须配置 PostgreSQL 连接字符串 ConnectionStrings:{name}。");
    _=new NpgsqlConnectionStringBuilder(connectionString);
    resource.WithEnvironment($"ConnectionStrings__{name}", connectionString);
}

static bool UseHttpEndpoints() =>
    string.Equals(Environment.GetEnvironmentVariable("ESHOP_USE_HTTP_ENDPOINTS"), "1", StringComparison.Ordinal);

enum AdminHostingMode
{
    Platform,
    Shop,
    Combined
}

static class AdminHostingModeExtensions
{
    public static AdminHostingMode Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "platform" => AdminHostingMode.Platform,
        "shop" => AdminHostingMode.Shop,
        "combined" or "both" => AdminHostingMode.Combined,
        _ => AdminHostingMode.Shop
    };
}
