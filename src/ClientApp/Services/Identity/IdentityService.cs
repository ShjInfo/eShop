using eShop.ClientApp.Models.Token;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.Settings;
using IdentityModel.OidcClient;
using IdentityModel.Client;
using eShop.ClientApp.Services.Diagnostics;
using System.Text.Json;
using System.Net.Http.Json;
using IBrowser = IdentityModel.OidcClient.Browser.IBrowser;

namespace eShop.ClientApp.Services.Identity;

public class IdentityService : IIdentityService
{
    private bool _sessionSynchronized;
    public bool HasRegisteredAccountForMachine { get; private set; }
    public void MarkRegisteredAccountForMachine() => HasRegisteredAccountForMachine = true;
    private readonly IBrowser _browser;
    private readonly ISettingsService _settingsService;
    private readonly HttpMessageHandler _httpMessageHandler;
    private readonly ClientErrorLogStore _errorLogStore;

    public IdentityService(IBrowser browser, ISettingsService settingsService, HttpMessageHandler httpMessageHandler, ClientErrorLogStore errorLogStore)
    {
        _browser = browser;
        _settingsService = settingsService;
        _httpMessageHandler = httpMessageHandler;
        _errorLogStore = errorLogStore;
    }

    public async Task<bool> SignInAsync()
    {
        LoginResult response;
        try
        {
            response = await GetClient().LoginAsync(new LoginRequest
            {
                FrontChannelExtraParameters = new Parameters
                {
                    { "machine_id", _settingsService.MachineId }
                },
                BackChannelExtraParameters = new Parameters
                {
                    { "machine_id", _settingsService.MachineId }
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Identity login failed: {ex}");
            return false;
        }

        if (response.IsError)
        {
            return false;
        }

        await _settingsService
            .SetUserTokenAsync(
                new UserToken
                {
                    AccessToken = response.AccessToken,
                    IdToken = response.IdentityToken,
                    RefreshToken = response.RefreshToken,
                    ExpiresAt = response.AccessTokenExpiration
                })
            .ConfigureAwait(false);

        return !response.IsError;
    }

    public async Task<bool> SignInAsync(string userName, string password)
    {
        try
        {
            using var client = _httpMessageHandler is null ? new HttpClient() : new HttpClient(_httpMessageHandler);
            using var content = new FormUrlEncodedContent(new Dictionary<string,string> { ["client_id"] = _settingsService.ClientId, ["client_secret"] = _settingsService.ClientSecret, ["grant_type"] = "password", ["username"] = userName, ["password"] = password, ["scope"] = "openid profile roles offline_access orders basket shops" });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await client.PostAsync($"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/connect/token", content, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                System.Diagnostics.Debug.WriteLine($"Credential login failed: {(int)response.StatusCode} {error}");
                return false;
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var access = json.RootElement.GetProperty("access_token").GetString();
            if (string.IsNullOrWhiteSpace(access)) return false;
            await _settingsService.SetUserTokenAsync(new eShop.ClientApp.Models.Token.UserToken { AccessToken = access, RefreshToken = json.RootElement.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() ?? string.Empty : string.Empty, ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(json.RootElement.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600) });
            return true;
        }
        catch { return false; }
    }

    public async Task<bool> SignOutAsync()
    {
        var token = await GetAuthTokenAsync().ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(token))
        {
            using var client = _httpMessageHandler is null ? new HttpClient() : new HttpClient(_httpMessageHandler, disposeHandler: false);
            var endpoint = $"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/api/identity/account/logout";
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Machine-Id", _settingsService.MachineId);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var response = await client.PostAsJsonAsync(endpoint, new { machineId = _settingsService.MachineId }, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    await _settingsService.SetUserTokenAsync(default).ConfigureAwait(false);
                    return false;
                }

                var result = await response.Content.ReadFromJsonAsync<LogoutResponse>(cancellationToken: timeout.Token).ConfigureAwait(false);
                if (result?.Succeeded != true || result.Guest is null || string.IsNullOrWhiteSpace(result.Guest.Token))
                {
                    await _settingsService.SetUserTokenAsync(default).ConfigureAwait(false);
                    return false;
                }

                await _settingsService.SetUserTokenAsync(new UserToken
                {
                    AccessToken = result.Guest.Token,
                    RefreshToken = "guest",
                    ExpiresAt = result.Guest.ExpiresAt
                }).ConfigureAwait(false);
                // Logout returns a guest token, but this MachineId still belongs
                // to a registered account. Keep the client-side state so Catalog
                // offers Login instead of Registration.
                HasRegisteredAccountForMachine = true;
                return true;
            }
            catch (Exception ex)
            {
                await _errorLogStore.AddAsync(ex, "Identity.SignOut").ConfigureAwait(false);
                await _settingsService.SetUserTokenAsync(default).ConfigureAwait(false);
                return false;
            }
        }
        await _settingsService.SetUserTokenAsync(default);
        return true;
    }

    private sealed class LogoutResponse
    {
        public bool Succeeded { get; init; }
        public GuestResponse Guest { get; init; }
    }

    private sealed class GuestResponse
    {
        public string Id { get; init; }
        public string Token { get; init; }
        public DateTimeOffset ExpiresAt { get; init; }
    }

    public async Task<UserInfo> GetUserInfoAsync()
    {
        if (_settingsService.UseMocks)
        {
            return new UserInfo { UserId = "debug-customer", PreferredUsername = "DebugCustomer", Name = "调试客户", IsGuest = false, Roles = new[] { "Registered" }, Email = "debug@example.local" };
        }
        var authToken = await GetAuthTokenAsync().ConfigureAwait(false);

        if (string.IsNullOrEmpty(authToken))
        {
            return UserInfo.Default;
        }

        // The local guest token marker is authoritative for the guest session.
        // Some identity providers omit the Guests role and use an opaque subject.
        var storedToken = await _settingsService.GetUserTokenAsync().ConfigureAwait(false);
        var tokenIsGuest = string.Equals(storedToken?.RefreshToken, "guest", StringComparison.OrdinalIgnoreCase);

        var userInfoWithClaims = await GetClient().GetUserInfoAsync(authToken).ConfigureAwait(false);
        if (userInfoWithClaims.IsError || userInfoWithClaims.Claims is null)
            return tokenIsGuest ? UserInfo.UpdateModel(new UserInfo { IsGuest = true, Roles = new[] { "Guests" } }) : UserInfo.Default;

        var preferredUsername = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "preferred_username")?.Value;
        var subject = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "sub")?.Value;
        var isGuest = tokenIsGuest
            || userInfoWithClaims.Claims.Any(c => c.Type.EndsWith("/role", StringComparison.OrdinalIgnoreCase) && string.Equals(c.Value, "Guests", StringComparison.OrdinalIgnoreCase))
            || (preferredUsername?.EndsWith("-guest", StringComparison.OrdinalIgnoreCase) ?? false)
            || (subject?.EndsWith("-guest", StringComparison.OrdinalIgnoreCase) ?? false);
        return UserInfo.UpdateModel(
            new UserInfo
            {
                IsGuest = isGuest,
                UserId = subject,
                AddressId = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "address_id")?.Value,
                Roles = userInfoWithClaims.Claims.Where(c => c.Type == "role" || c.Type.EndsWith("/role", StringComparison.OrdinalIgnoreCase)).Select(c => c.Value).Distinct().ToArray(),
                Email = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "email")?.Value,
                PhoneNumber = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "phone_number")?.Value,
                Street = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "address_street")?.Value,
                Address = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "address_city")?.Value,
                State = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "address_state")?.Value,
                ZipCode = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "address_zip_code")?.Value,
                Country = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "address_country")?.Value,
                PreferredUsername = preferredUsername,
                Name = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "name")?.Value,
                LastName = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "last_name")?.Value,
                CardNumber = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "card_number")?.Value,
                CardHolder = userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "card_holder")?.Value,
                CardSecurityNumber =
                    userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "card_security_number")?.Value,
                PhoneNumberVerified =
                    bool.Parse(userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "phone_number_verified")
                        ?.Value ?? "false"),
                EmailVerified =
                    bool.Parse(userInfoWithClaims.Claims.FirstOrDefault(c => c.Type == "email_verified")?.Value ??
                               "false")
            });
    }
    
    public async Task<string> GetAuthTokenAsync()
    {
        var userToken = await _settingsService.GetUserTokenAsync().ConfigureAwait(false);

        if (userToken is null)
            return await SynchronizeSessionAsync().ConfigureAwait(false);

        if (userToken.ExpiresAt.Subtract(DateTimeOffset.Now).TotalMinutes > 5)
        {
            if (!_sessionSynchronized)
            {
                _sessionSynchronized = true;
                var synchronizedToken = await SynchronizeSessionAsync(userToken.AccessToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(synchronizedToken)) return synchronizedToken;
            }
            return userToken.AccessToken;
        }

        if (userToken.RefreshToken == "guest")
            return await SynchronizeSessionAsync().ConfigureAwait(false);

        try
        {
            var response = await GetClient().RefreshTokenAsync(userToken.RefreshToken).ConfigureAwait(false);
            if (response.IsError) return string.Empty;

            await _settingsService.SetUserTokenAsync(new UserToken { AccessToken = response.AccessToken, IdToken = response.IdentityToken, RefreshToken = response.RefreshToken, ExpiresAt = response.AccessTokenExpiration }).ConfigureAwait(false);
            return response.AccessToken;
        }
        catch (Exception ex)
        {
            await _errorLogStore.AddAsync(ex, "Identity.GetAuthToken.RefreshToken").ConfigureAwait(false);
            await _settingsService.SetUserTokenAsync(default).ConfigureAwait(false);
            return string.Empty;
        }
    }

    public async Task<bool> SendHeartbeatAsync(string errorReport = null, CancellationToken cancellationToken = default)
    {
        var token = await GetAuthTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return false;
        using var client = _httpMessageHandler is null ? new HttpClient() : new HttpClient(_httpMessageHandler, disposeHandler: false);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var endpoint = $"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/api/identity/account/heartbeat";
        try
        {
            using var content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { errorReport }), System.Text.Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(endpoint, content, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private async Task<string> SynchronizeSessionAsync(string existingToken = "")
    {
        try
        {
        using var client = _httpMessageHandler is null ? new HttpClient() : new HttpClient(_httpMessageHandler, disposeHandler: false);
        var authority = string.IsNullOrWhiteSpace(_settingsService.IdentityEndpointBase) ? "https://localhost:5243" : _settingsService.IdentityEndpointBase.TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(existingToken)) client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", existingToken);
        using var response = await client.PostAsJsonAsync($"{authority}/api/identity/account/session", new { machineId = _settingsService.MachineId }).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return string.Empty;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        var accessToken = document.RootElement.GetProperty("access_token").GetString();
        var expiresIn = document.RootElement.TryGetProperty("expires_in", out var expires) ? expires.GetInt32() : 900;
        HasRegisteredAccountForMachine = document.RootElement.TryGetProperty("registered_for_machine", out var registered) && registered.GetBoolean();
        if (string.IsNullOrWhiteSpace(accessToken)) return string.Empty;
        await _settingsService.SetUserTokenAsync(new UserToken { AccessToken = accessToken, RefreshToken = "guest", ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn) });
        return accessToken;
        }
        catch (Exception ex)
        {
            await _errorLogStore.AddAsync(ex, "Identity.GetGuestToken").ConfigureAwait(false);
            return string.Empty;
        }
    }

    private OidcClient GetClient()
    {
        var options = new OidcClientOptions
        {
            Authority = string.IsNullOrWhiteSpace(_settingsService.IdentityEndpointBase) ? "https://localhost:5243" : _settingsService.IdentityEndpointBase,
            ClientId = _settingsService.ClientId,
            ClientSecret = _settingsService.ClientSecret,
            Scope = "openid profile roles basket orders shops offline_access",
            RedirectUri = OperatingSystem.IsWindows() ? "http://127.0.0.1:7890/" : (string.IsNullOrWhiteSpace(_settingsService.CallbackUri) ? "maui://authcallback" : _settingsService.CallbackUri),
            PostLogoutRedirectUri = OperatingSystem.IsWindows() ? "http://127.0.0.1:7890/" : (string.IsNullOrWhiteSpace(_settingsService.CallbackUri) ? "maui://authcallback" : _settingsService.CallbackUri),
            Browser = _browser,
        };

        if (_httpMessageHandler is not null)
        {
            options.BackchannelHandler = _httpMessageHandler;
        }
        
        return new OidcClient(options);
    }
}

