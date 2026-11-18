using System.Globalization;
using System.Text.Json;
using eShop.ClientApp.Models.Token;
using eShop.ClientApp.Services.Theme;

namespace eShop.ClientApp.Services.Settings;

public class SettingsService : ISettingsService
{
    #region Setting Constants

    private const string UserAccessToken = "user_token";
#if WINDOWS
    private const string SessionRegistryPath = @"Software\eShop\ClientApp\Session";
    private const string MachineIdKey = "machine_id";
    private const string SignedOut = "-";
    private const int CredentialNotFound = unchecked((int)0x80070490);
    private static readonly string SessionVaultResource = $"eShop.ClientApp.Session/{Environment.MachineName}";
    private static readonly object MachineIdGate = new();
#endif
    private const string IdUseMocks = "use_mocks";
    private const string IdIdentityBase = "url_base";
    private const string DefaultClientId = "maui";
    private const string DefaultClientSecret = "secret";
    private const string DefaultCallbackUri = "maui://authcallback";
    private const string IdGatewayMarketingBase = "url_marketing";
    private const string IdGatewayShoppingBase = "url_shopping";
    private const string IdGatewayOrdersBase = "url_orders";
    private const string IdGatewayBasketBase = "url_basket";
    private const string IdUseFakeLocation = "use_fake_location";
    private const string IdLatitude = "latitude";
    private const string IdLongitude = "longitude";
    private const string IdAllowGpsLocation = "allow_gps_location";
    private const string IdDiagnosticsEnabled = "diagnostics_enabled";
    private const string IdCatalogBackgroundColor = "catalog_background_color";
    private const string IdCurrencyCode = "currency_code";
    private const string IdLanguageRegionCode = "language_region_code";
    private readonly bool UseMocksDefault = false;
    private readonly bool UseFakeLocationDefault = false;
    private readonly bool AllowGpsLocationDefault = true;
    private readonly double FakeLatitudeDefault = 47.604610d;
    private readonly double FakeLongitudeDefault = -122.315752d;

    #endregion

    #region Settings Properties

    public async Task SetUserTokenAsync(UserToken userToken)
    {
        var serialized = userToken is null ? null : JsonSerializer.Serialize(userToken, EShopJsonSerializerContext.Default.UserToken);
#if WINDOWS
        await Task.Run(() => WriteSessionValue(UserAccessToken,
            serialized is null ? SignedOut : Convert.ToBase64String(ProtectToken(serialized)))).ConfigureAwait(false);
#else
        try
        {
            if (serialized is null)
                SecureStorage.Remove(UserAccessToken);
            else
                await SecureStorage.SetAsync(UserAccessToken, serialized).ConfigureAwait(false);
            Preferences.Remove(UserAccessToken);
        }
        catch (ArgumentException)
        {
            if (serialized is null)
                Preferences.Remove(UserAccessToken);
            else
                Preferences.Set(UserAccessToken, serialized);
        }
#endif
    }

    public async Task<UserToken> GetUserTokenAsync()
    {
#if WINDOWS
        var protectedToken = await Task.Run(() => ReadSessionValue(UserAccessToken)).ConfigureAwait(false);
        if (protectedToken is not null)
            return protectedToken == SignedOut ? default : DeserializeUserToken(UnprotectToken(Convert.FromBase64String(protectedToken)));

        if (ReadLegacyRegistryValue(UserAccessToken) is byte[] data)
        {
            var previousToken = data.Length == 0 ? default : DeserializeUserToken(UnprotectToken(data));
            await SetUserTokenAsync(previousToken).ConfigureAwait(false);
            return previousToken;
        }
#endif
        string serialized;
        try
        {
            serialized = await SecureStorage.GetAsync(UserAccessToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(serialized)) serialized = Preferences.Get(UserAccessToken, string.Empty);
        }
        catch (ArgumentException)
        {
            serialized = Preferences.Get(UserAccessToken, string.Empty);
        }
#if WINDOWS
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            // Old builds could only keep this session in memory when MAUI storage was unavailable.
            System.Diagnostics.Debug.WriteLine("[Identity] Legacy Windows token storage unavailable.");
            return default;
        }
        var migrated = DeserializeUserToken(serialized);
        if (migrated is not null)
            await SetUserTokenAsync(migrated).ConfigureAwait(false);
        return migrated;
#else
        return DeserializeUserToken(serialized);
#endif
    }

#if WINDOWS
    private static string ReadSessionValue(string name)
    {
        try
        {
            var credential = new Windows.Security.Credentials.PasswordVault().Retrieve(SessionVaultResource, name);
            credential.RetrievePassword();
            return credential.Password;
        }
        catch (Exception error) when (error.HResult == CredentialNotFound)
        {
            return null;
        }
    }

    private static void WriteSessionValue(string name, string value) =>
        new Windows.Security.Credentials.PasswordVault().Add(
            new Windows.Security.Credentials.PasswordCredential(SessionVaultResource, name, value));

    private static object ReadLegacyRegistryValue(string name)
    {
        try
        {
            using var session = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SessionRegistryPath);
            return session?.GetValue(name);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    private static byte[] ProtectToken(string value) => System.Security.Cryptography.ProtectedData.Protect(
        System.Text.Encoding.UTF8.GetBytes(value), null, System.Security.Cryptography.DataProtectionScope.CurrentUser);

    private static string UnprotectToken(byte[] value) => System.Text.Encoding.UTF8.GetString(
        System.Security.Cryptography.ProtectedData.Unprotect(value, null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
#endif

    private static UserToken DeserializeUserToken(string userToken)
        => string.IsNullOrEmpty(userToken) ? default : JsonSerializer.Deserialize(userToken, EShopJsonSerializerContext.Default.UserToken);

    public bool UseMocks
    {
        get => Preferences.Get(IdUseMocks, UseMocksDefault);
        set => Preferences.Set(IdUseMocks, value);
    }
    public bool DiagnosticsEnabled { get => Preferences.Get(IdDiagnosticsEnabled, true); set => Preferences.Set(IdDiagnosticsEnabled, value); }

    public string DefaultEndpoint
    {
        get => Preferences.Get(nameof(DefaultEndpoint), string.Empty);
        set => Preferences.Set(nameof(DefaultEndpoint), value);
    }

    public string RegistrationEndpoint
    {
        get => Preferences.Get(nameof(RegistrationEndpoint), string.Empty);
        set => Preferences.Set(nameof(RegistrationEndpoint), value);
    }

    public string AuthorizeEndpoint
    {
        get => Preferences.Get(nameof(AuthorizeEndpoint), string.Empty);
        set => Preferences.Set(nameof(AuthorizeEndpoint), value);
    }

    public string UserInfoEndpoint
    {
        get => Preferences.Get(nameof(UserInfoEndpoint), string.Empty);
        set => Preferences.Set(nameof(UserInfoEndpoint), value);
    }

    public string ClientId
    {
        get => Preferences.Get(nameof(ClientId), DefaultClientId);
        set => Preferences.Set(nameof(ClientId), value);
    }

    public string ClientSecret
    {
        get => Preferences.Get(nameof(ClientSecret), DefaultClientSecret);
        set => Preferences.Set(nameof(ClientSecret), value);
    }

    public string MachineId
    {
        get
        {
#if WINDOWS
            lock (MachineIdGate)
            {
                var id = ReadSessionValue(MachineIdKey);
                if (!string.IsNullOrWhiteSpace(id)) return id;

                id = ReadLegacyRegistryValue(MachineIdKey) as string;
                if (string.IsNullOrWhiteSpace(id))
                {
                    try { id = Preferences.Get(MachineIdKey, string.Empty); }
                    catch (Exception error) when (error is UnauthorizedAccessException or IOException) { }
                }

                if (string.IsNullOrWhiteSpace(id)) id = Guid.NewGuid().ToString("N");
                WriteSessionValue(MachineIdKey, id);
                return id;
            }
#else
            var id = Preferences.Get("machine_id", string.Empty);
            if (string.IsNullOrWhiteSpace(id))
            {
                id = Guid.NewGuid().ToString("N");
                Preferences.Set("machine_id", id);
            }
            return id;
#endif
        }
    }

    public string CallbackUri
    {
        get => Preferences.Get(nameof(CallbackUri), DefaultCallbackUri);
        set => Preferences.Set(nameof(CallbackUri), value);
    }

    public string IdentityEndpointBase
    {
        get => ReadLocalEndpoint(IdIdentityBase, LocalBackendEndpoints.Identity);
        set => Preferences.Set(IdIdentityBase, value);
    }

    public string GatewayCatalogEndpointBase
    {
        get => ReadLocalEndpoint(IdGatewayShoppingBase, LocalBackendEndpoints.Gateway);
        set => Preferences.Set(IdGatewayShoppingBase, value);
    }

    public string GatewayMarketingEndpointBase
    {
        get => Preferences.Get(IdGatewayMarketingBase, string.Empty);
        set => Preferences.Set(IdGatewayMarketingBase, value);
    }
    
    public string GatewayOrdersEndpointBase
    {
        get => ReadLocalEndpoint(IdGatewayOrdersBase, LocalBackendEndpoints.Gateway);
        set => Preferences.Set(IdGatewayOrdersBase, value);
    }

    public string GatewayBasketEndpointBase
    {
        get => ReadLocalEndpoint(IdGatewayBasketBase, LocalBackendEndpoints.Basket);
        set => Preferences.Set(IdGatewayBasketBase, value);
    }

    private static string ReadLocalEndpoint(string key, string fallback) =>
        LocalBackendEndpoints.ResolveSavedDefault(Preferences.Get(key, fallback), fallback);

    public bool UseFakeLocation
    {
        get => Preferences.Get(IdUseFakeLocation, UseFakeLocationDefault);
        set => Preferences.Set(IdUseFakeLocation, value);
    }

    public string Latitude
    {
        get => Preferences.Get(IdLatitude, FakeLatitudeDefault.ToString(CultureInfo.InvariantCulture));
        set => Preferences.Set(IdLatitude, value);
    }

    public string Longitude
    {
        get => Preferences.Get(IdLongitude, FakeLongitudeDefault.ToString(CultureInfo.InvariantCulture));
        set => Preferences.Set(IdLongitude, value);
    }

    public bool AllowGpsLocation
    {
        get => Preferences.Get(IdAllowGpsLocation, AllowGpsLocationDefault);
        set => Preferences.Set(IdAllowGpsLocation, value);
    }

    public string CatalogBackgroundColor
    {
        get => Preferences.Get(IdCatalogBackgroundColor, CatalogAppearance.SystemColorValue);
        set => Preferences.Set(IdCatalogBackgroundColor, value);
    }

    public string CurrencyCode
    {
        get => Preferences.Get(IdCurrencyCode, CurrencyAppearance.DefaultCode);
        set => Preferences.Set(IdCurrencyCode, value);
    }

    public string LanguageRegionCode
    {
        get => Preferences.Get(IdLanguageRegionCode, LanguageRegionAppearance.DefaultCode);
        set => Preferences.Set(IdLanguageRegionCode, value);
    }

    #endregion
}
