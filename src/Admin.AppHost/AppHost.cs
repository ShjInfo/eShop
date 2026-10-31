using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

var mode = AdminHostingModeExtensions.Parse(builder.Configuration["AdminHosting:Mode"]);
var launchProfileName = UseHttpEndpoints() ? "http" : "https";
var identityUrl = builder.Configuration["AdminHosting:IdentityUrl"]
    ?? "https://localhost:5243";

if (mode is AdminHostingMode.Platform or AdminHostingMode.Combined)
{
    var platformAdmin = builder.AddDotnetProject(
            "platform-admin-api",
            "../PlatformAdmin.API",
            options => options.LaunchProfileName = launchProfileName)
        .WithExternalHttpEndpoints()
        .WithEnvironment("Identity__Url", identityUrl)
        .WithEnvironment("Identity__Audience", "platform-admin")
        .WithHttpHealthCheck("/health");

    ApplyConnectionString(builder.Configuration, platformAdmin, "platformdb");
}

if (mode is AdminHostingMode.Shop or AdminHostingMode.Combined)
{
    var shopAdmin = builder.AddDotnetProject(
            "shop-admin-api",
            "../ShopAdmin.API",
            options => options.LaunchProfileName = launchProfileName)
        .WithExternalHttpEndpoints()
        .WithEnvironment("Identity__Url", identityUrl)
        .WithEnvironment("Identity__Audience", "shops")
        .WithHttpHealthCheck("/health");

    ApplyConnectionString(builder.Configuration, shopAdmin, "shopdb");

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
    if (!string.IsNullOrWhiteSpace(connectionString))
    {
        resource.WithEnvironment($"ConnectionStrings__{name}", connectionString);
    }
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
