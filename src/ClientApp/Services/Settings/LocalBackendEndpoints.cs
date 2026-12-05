using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace eShop.ClientApp.Services.Settings;

internal static class LocalBackendEndpoints
{
    private static readonly BackendEndpointConfiguration Configuration = Load();
    public static string Identity => Configuration.Identity;
    public static string Gateway => Configuration.Gateway;
    public static string Basket => Configuration.Basket;
    public static string OrderPortal => Configuration.OrderPortal;
    public static bool RentalOrderPortalEnabled => IsDeveloperBuild&&Configuration.RentalOrderPortalEnabled;
    public static bool UseMocks => Configuration.UseMocks;
    public static bool IsDeveloperBuild =>
#if DEBUG
        true;
#else
        false;
#endif

    private static BackendEndpointConfiguration Load()
    {
        using var stream = typeof(LocalBackendEndpoints).Assembly.GetManifestResourceStream("eShop.ClientApp.Backend.json")
            ?? throw new InvalidDataException("应用缺少后台连接配置，请重新构建或安装。");
        var configuration = JsonSerializer.Deserialize(stream, BackendEndpointJson.Default.BackendEndpointConfiguration)
            ?? throw new InvalidDataException("应用的后台连接配置为空。");
        var emulator = false;
#if ANDROID
        emulator = DeviceInfo.Current.DeviceType == DeviceType.Virtual;
#endif
        return configuration.Resolve(emulator,
            !IsDeveloperBuild, ReadBuildEndpoint("EshopIdentityBase"), ReadBuildEndpoint("EshopApiBase"), ReadBuildEndpoint("EshopBasketBase"),
            ReadBuildEndpoint("EshopOrderPortalBase"));
    }

    private static string ReadBuildEndpoint(string key) => typeof(LocalBackendEndpoints).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(attribute => attribute.Key == key)?.Value;
}

internal sealed record BackendEndpointConfiguration
{
    public string Identity { get; init; }
    public string Gateway { get; init; }
    public string Basket { get; init; }
    public string OrderPortal { get; init; }
    public bool RentalOrderPortalEnabled { get; init; }
    public bool UseMocks { get; init; }

    internal BackendEndpointConfiguration Resolve(bool emulator, bool production,
        string identityOverride = null, string gatewayOverride = null, string basketOverride = null,string orderPortalOverride = null)
    {
        string Endpoint(string configured, string buildOverride)
        {
            var value = (string.IsNullOrWhiteSpace(buildOverride) ? configured : buildOverride)?
                .Replace("{deviceHost}", emulator ? "10.0.2.2" : "localhost", StringComparison.Ordinal)
                .Replace("{loopbackHost}", emulator ? "10.0.2.2" : "127.0.0.1", StringComparison.Ordinal).Trim().TrimEnd('/');
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
                (production && (uri.Scheme != "https" || uri.IsLoopback || uri.Host == "10.0.2.2")))
                throw new InvalidDataException("应用的后台连接地址无效，请检查打包配置。");
            return value;
        }
        if (production && UseMocks) throw new InvalidDataException("正式版不能启用模拟服务。");
        return this with
        {
            Identity = Endpoint(Identity, identityOverride), Gateway = Endpoint(Gateway, gatewayOverride),
            Basket = Endpoint(Basket, basketOverride),
            OrderPortal = string.IsNullOrWhiteSpace(OrderPortal)&&string.IsNullOrWhiteSpace(orderPortalOverride)
                ? null : Endpoint(OrderPortal,orderPortalOverride)
        };
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(BackendEndpointConfiguration))]
internal partial class BackendEndpointJson : JsonSerializerContext;
