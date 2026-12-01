using System.Text.Json;
using eShop.ClientApp.Models.Token;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp;

internal static class OfflineAcceptanceServices
{
    internal static MauiAppBuilder RegisterOfflineAcceptance(this MauiAppBuilder builder)
    {
        var path = Environment.GetEnvironmentVariable("ESHOP_POS_OFFLINE_FIXTURE") ?? throw new InvalidOperationException("Missing isolated fixture configuration.");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        var root = json.RootElement;
        var gateway = root.GetProperty("Gateway").GetString();
        if (!Uri.TryCreate(gateway, UriKind.Absolute, out var uri) || uri.Host != "127.0.0.1")
            throw new InvalidOperationException("Acceptance builds only connect to loopback fixtures.");
        builder.Services.AddSingleton<ISettingsService>(new OfflineAcceptanceSettings(gateway));
        builder.Services.AddSingleton<IIdentityService>(new OfflineAcceptanceIdentity(root.GetProperty("Token").GetString(), root.GetProperty("Cashier").GetString()));
        return builder;
    }
}

internal sealed class OfflineAcceptanceIdentity(string token, string person) : IIdentityService
{
    public bool HasRegisteredAccountForMachine => true;
    public void MarkRegisteredAccountForMachine() { }
    public Task<string> GetAuthTokenAsync() => Task.FromResult(token);
    public Task RefreshSessionAsync() => Task.CompletedTask;
    public Task<bool> SignInAsync() => Task.FromResult(true);
    public Task<bool> SignInAsync(string userName, string password) => SignInAsync();
    public Task<bool> SignOutAsync() => Task.FromResult(true);
    public Task<UserInfo> GetUserInfoAsync() => Task.FromResult(new UserInfo { UserId = person, PreferredUsername = "offline-test", Name = "离线验收员", Roles = ["Registered", "ShopAdministrator"] });
    public Task<bool> SendHeartbeatAsync(string errorReport = null, CancellationToken cancellationToken = default) => Task.FromResult(true);
}

internal sealed class OfflineAcceptanceSettings(string gateway) : ISettingsService
{
    public bool UseMocks { get; set; }
    public string DefaultEndpoint { get; set; } = gateway;
    public string RegistrationEndpoint { get; set; } = gateway;
    public string ClientId { get; set; } = "isolated";
    public string ClientSecret { get; set; } = "unused";
    public string MachineId => "pos-offline-acceptance";
    public string CallbackUri { get; set; } = "maui://acceptance";
    public string IdentityEndpointBase { get; set; } = gateway;
    public string GatewayCatalogEndpointBase { get; set; } = gateway;
    public string GatewayOrdersEndpointBase { get; set; } = gateway;
    public string GatewayBasketEndpointBase { get; set; } = gateway;
    public bool UseFakeLocation { get; set; }
    public string Latitude { get; set; } = "0";
    public string Longitude { get; set; } = "0";
    public bool AllowGpsLocation { get; set; }
    public bool DiagnosticsEnabled { get; set; }
    public string CatalogBackgroundColor { get; set; } = "System";
    public string CurrencyCode { get; set; } = "CNY";
    public string LanguageRegionCode { get; set; } = "System";
    public Task<UserToken> GetUserTokenAsync() => Task.FromResult<UserToken>(null);
    public Task SetUserTokenAsync(UserToken token) => Task.CompletedTask;
}
