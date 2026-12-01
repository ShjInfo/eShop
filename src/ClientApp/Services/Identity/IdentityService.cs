using System.Net.Http.Json;
using System.Text.Json;
using eShop.ClientApp.Models.Token;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.Diagnostics;
using eShop.ClientApp.Services.Settings;
using IdentityModel.Client;
using IdentityModel.OidcClient;
using IBrowser = IdentityModel.OidcClient.Browser.IBrowser;

namespace eShop.ClientApp.Services.Identity;

public class IdentityService : IIdentityService
{
    private bool _sessionSynchronized;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private string _sessionRequestId = Guid.NewGuid().ToString("D");
    // This is a local display preference only; the server never identifies an account by device history.
    public bool RequiresSignIn { get; private set; }
    public bool HasRegisteredAccountForMachine { get; private set; }
    public void MarkRegisteredAccountForMachine() => HasRegisteredAccountForMachine = true;
    private readonly IBrowser _browser;
    private readonly ISettingsService _settingsService;
    private readonly HttpMessageHandler _httpMessageHandler;
    private readonly ClientErrorLogStore _errorLogStore;

    private readonly CustomerContext _customerContext;
    private CustomerContext.Backend _sessionEnvironment;

    public IdentityService(IBrowser browser, ISettingsService settingsService, HttpMessageHandler httpMessageHandler,
        ClientErrorLogStore errorLogStore, CustomerContext customerContext = null)
    {
        _browser = browser;
        _settingsService = settingsService;
        _httpMessageHandler = httpMessageHandler;
        _errorLogStore = errorLogStore;
        _customerContext = customerContext;
    }

    public async Task<bool> SignInAsync()
    {
        var expected = _customerContext?.Current.Scope;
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

        return await ApplyLoginAsync(expected, new UserToken
        {
            AccessToken = response.AccessToken,
            IdToken = response.IdentityToken,
            RefreshToken = response.RefreshToken,
            ExpiresAt = response.AccessTokenExpiration
        }).ConfigureAwait(false);
    }

    public async Task<bool> SignInAsync(string userName, string password)
    {
        var expected = _customerContext?.Current.Scope;
        try
        {
            using var client = _httpMessageHandler is null ? new HttpClient() : new HttpClient(_httpMessageHandler, disposeHandler: false);
            using var content = JsonContent.Create(new AccountLoginRequest(userName,password,_settingsService.MachineId),EShopJsonSerializerContext.Default.AccountLoginRequest);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Machine-Id", _settingsService.MachineId);
            using var response = await client.PostAsync($"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/api/identity/auth/login", content, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                System.Diagnostics.Debug.WriteLine($"Credential login failed: {(int)response.StatusCode} {error}");
                return false;
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var access = json.RootElement.GetProperty("access_token").GetString();
            if (string.IsNullOrWhiteSpace(access)) return false;
            return await ApplyLoginAsync(expected, new UserToken
            {
                AccessToken = access,
                RefreshToken = json.RootElement.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() ?? string.Empty : string.Empty,
                ExpiresAt = json.RootElement.TryGetProperty("expires_at", out var expiry)
                    ? expiry.GetDateTimeOffset()
                    : DateTimeOffset.UtcNow.AddSeconds(json.RootElement.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 900)
            }).ConfigureAwait(false);
        }
        catch { return false; }
    }

    private async Task<bool> ApplyLoginAsync(CustomerContext.Scope expected, UserToken token)
    {
        await _sessionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // A refresh can establish or renew a guest session while the login form is open.
            // An environment change or a different signed-in session invalidates the response.
            var current = _customerContext?.Current.Scope;
            if (expected is not null && current != expected &&
                (current.Environment != expected.Environment || expected.IsAuthenticated || current.IsAuthenticated))
                return false;

            ClearCustomer();
            _sessionEnvironment = current?.Environment;
            await _settingsService.SetUserTokenAsync(token).ConfigureAwait(false);
            return !string.IsNullOrWhiteSpace(await GetAuthTokenCoreAsync(forceSync: true).ConfigureAwait(false));
        }
        finally { _sessionGate.Release(); }
    }

    public async Task<bool> SignOutAsync()
    {
        await _sessionGate.WaitAsync().ConfigureAwait(false);
        try { return await SignOutCoreAsync().ConfigureAwait(false); }
        finally { _sessionGate.Release(); }
    }

    private async Task<bool> SignOutCoreAsync()
    {
        string token;
        try { token = await GetAuthTokenCoreAsync(forceSync: false).ConfigureAwait(false); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Identity] Pre-logout session lookup failed: {ex.GetType().Name}.");
            token = string.Empty;
        }
        ClearCustomer();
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
                return !string.IsNullOrWhiteSpace(await GetAuthTokenCoreAsync(forceSync: true).ConfigureAwait(false));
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

    public async Task<string> CompletePasswordResetAsync(eShop.ClientApp.Models.Shops.CompleteCustomerPasswordReset request)
    {
        using var client=_httpMessageHandler is null?new HttpClient():new HttpClient(_httpMessageHandler,disposeHandler:false);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var content=JsonContent.Create(request,EShopJsonSerializerContext.Default.CompleteCustomerPasswordReset);
        using var response=await client.PostAsync($"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/api/identity/auth/password-reset",content,timeout.Token);
        using var body=JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
        if(!response.IsSuccessStatusCode)
            throw new InvalidOperationException(body.RootElement.TryGetProperty("detail",out var detail)?detail.GetString():"密码复位失败，请检查输入或联系管理员。");
        return body.RootElement.GetProperty("message").GetString();
    }

    public Task<ContactCodeResult> RequestContactCodeAsync(ContactCodeRequest request,bool recovery)
        =>PostContactAsync($"{(recovery?"recovery":"registration")}/send",request,
            EShopJsonSerializerContext.Default.ContactCodeRequest,EShopJsonSerializerContext.Default.ContactCodeResult,false);
    public Task<ContactCodeResult> RequestBindingCodeAsync(string channel)
        =>PostContactAsync("binding/send",new BindingCodeRequest(channel),EShopJsonSerializerContext.Default.BindingCodeRequest,
            EShopJsonSerializerContext.Default.ContactCodeResult,true);
    public Task<ContactVerificationResult> VerifyContactCodeAsync(VerifyContactCode request,bool authenticated=false)
        =>PostContactAsync("verify",request,EShopJsonSerializerContext.Default.VerifyContactCode,
            EShopJsonSerializerContext.Default.ContactVerificationResult,authenticated);
    public async Task<string> CompleteContactRecoveryAsync(CompleteContactRecovery request)
        =>(await PostContactAsync("recovery/complete",request,EShopJsonSerializerContext.Default.CompleteContactRecovery,
            EShopJsonSerializerContext.Default.CustomerPasswordRecoveryResult,false)).Message;

    private async Task<TResponse> PostContactAsync<TRequest,TResponse>(string path,TRequest request,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<TRequest> requestType,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<TResponse> responseType,bool authenticated)
    {
        using var client=_httpMessageHandler is null?new HttpClient():new HttpClient(_httpMessageHandler,disposeHandler:false);
        if(authenticated)
        {
            var token=await GetAuthTokenAsync();
            if(string.IsNullOrWhiteSpace(token))throw new InvalidOperationException("请先登录后再验证联系方式。");
            client.DefaultRequestHeaders.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",token);
        }
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var content=JsonContent.Create(request,requestType);
        using var response=await client.PostAsync($"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/api/identity/contact/{path}",content,timeout.Token);
        if(!response.IsSuccessStatusCode)
        {
            var message=response.StatusCode==System.Net.HttpStatusCode.TooManyRequests?"操作过于频繁，请稍后再试。":"验证码操作失败，请检查输入或稍后重试。";
            try{using var data=JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));if(data.RootElement.TryGetProperty("detail",out var detail))message=detail.GetString()??message;}
            catch(JsonException){}
            throw new InvalidOperationException(message);
        }
        return await response.Content.ReadFromJsonAsync(responseType,timeout.Token)??throw new InvalidOperationException("服务未返回有效结果。");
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

    private UserInfo _currentCustomer;
    public async Task<UserInfo> GetUserInfoAsync()
    {
        await GetAuthTokenAsync();
        if (_customerContext is not null && _customerContext.Current.Scope.Environment != _sessionEnvironment)
            return UserInfo.Default;
        return _currentCustomer ?? UserInfo.Default;
    }
    public async Task RefreshSessionAsync()
    {
        await _sessionGate.WaitAsync();
        try
        {
            var result = await GetAuthTokenCoreAsync(forceSync: true);
            if (string.IsNullOrWhiteSpace(result)) throw new HttpRequestException("上线报告未收到有效回复。");
        }
        finally { _sessionGate.Release(); }
    }
    public async Task<string> GetAuthTokenAsync()
    {
        await _sessionGate.WaitAsync().ConfigureAwait(false);
        try { return await GetAuthTokenCoreAsync(forceSync: false).ConfigureAwait(false); }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"[Identity] Session lookup failed: {exception.GetType().Name}.");
            return string.Empty;
        }
        finally { _sessionGate.Release(); }
    }

    private async Task<string> GetAuthTokenCoreAsync(bool forceSync)
    {
        var environment = _customerContext?.Current.Scope.Environment;
        if (_sessionEnvironment is not null && environment != _sessionEnvironment)
        {
            if (environment?.Identity != _sessionEnvironment.Identity)
                await _settingsService.SetUserTokenAsync(default).ConfigureAwait(false);
            ClearCustomer();
        }
        _sessionEnvironment = environment;
        var stored = await _settingsService.GetUserTokenAsync().ConfigureAwait(false);
        if (stored is null || string.IsNullOrWhiteSpace(stored.AccessToken))
            return await SynchronizeSessionAsync().ConfigureAwait(false);
        var registered = !string.Equals(stored.RefreshToken, "guest", StringComparison.Ordinal);
        HasRegisteredAccountForMachine |= registered;
        if (stored.ExpiresAt > DateTimeOffset.UtcNow)
        {
            if (!forceSync && _sessionSynchronized && stored.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(5))
                return stored.AccessToken;
            try { return await SynchronizeSessionAsync(stored.AccessToken).ConfigureAwait(false); }
            catch (SessionAuthenticationException) { }
        }

        if (!await RenewAccessTokenAsync(stored).ConfigureAwait(false))
            return await EstablishGuestSessionAsync(registered).ConfigureAwait(false);
        var renewed = await _settingsService.GetUserTokenAsync().ConfigureAwait(false);
        try { return await SynchronizeSessionAsync(renewed.AccessToken).ConfigureAwait(false); }
        catch (SessionAuthenticationException)
        {
            return await EstablishGuestSessionAsync(registered).ConfigureAwait(false);
        }
    }

    private async Task<bool> RenewAccessTokenAsync(UserToken stored)
    {
        if (string.IsNullOrWhiteSpace(stored.RefreshToken) || stored.RefreshToken == "guest") return false;
        using var client = _httpMessageHandler is null ? new HttpClient() : new HttpClient(_httpMessageHandler, disposeHandler: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var authority = string.IsNullOrWhiteSpace(_settingsService.IdentityEndpointBase) ? "https://localhost:5243" : _settingsService.IdentityEndpointBase.TrimEnd('/');
        if(stored.RefreshToken.StartsWith("eshop.rt.",StringComparison.Ordinal))
        {
            using var content=JsonContent.Create(new AccountRefreshRequest(stored.RefreshToken,_settingsService.MachineId),EShopJsonSerializerContext.Default.AccountRefreshRequest);
            using var ownResponse=await client.PostAsync($"{authority}/api/identity/auth/refresh",content,timeout.Token).ConfigureAwait(false);
            if(ownResponse.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Unauthorized)return false;
            ownResponse.EnsureSuccessStatusCode();
            using var ownJson=JsonDocument.Parse(await ownResponse.Content.ReadAsStringAsync(timeout.Token));
            var body=ownJson.RootElement;
            var access=body.GetProperty("access_token").GetString();
            var refresh=body.GetProperty("refresh_token").GetString();
            var expires=body.GetProperty("expires_at").GetDateTimeOffset();
            if(string.IsNullOrWhiteSpace(access)||string.IsNullOrWhiteSpace(refresh)||expires<=DateTimeOffset.UtcNow)
                throw new HttpRequestException("身份服务未返回有效的续期令牌。");
            await _settingsService.SetUserTokenAsync(new UserToken{AccessToken=access,RefreshToken=refresh,IdToken=stored.IdToken,ExpiresAt=expires}).ConfigureAwait(false);
            _sessionSynchronized=false;
            return true;
        }
        // Existing credentials can finish their compatibility transition without changing account ids.
        var response = await client.RequestRefreshTokenAsync(new RefreshTokenRequest
        {
            Address = $"{authority}/connect/token", ClientId = _settingsService.ClientId,
            ClientSecret = _settingsService.ClientSecret, RefreshToken = stored.RefreshToken
        }, timeout.Token).ConfigureAwait(false);
        if (response.IsError)
        {
            if (response.Error == "invalid_grant") return false;
            throw new HttpRequestException("登录续期暂时失败，请检查网络后重试。");
        }
        if (string.IsNullOrWhiteSpace(response.AccessToken) || response.ExpiresIn <= 0)
            throw new HttpRequestException("身份服务未返回有效的续期令牌。");
        await _settingsService.SetUserTokenAsync(new UserToken
        {
            AccessToken = response.AccessToken,
            RefreshToken = string.IsNullOrWhiteSpace(response.RefreshToken) ? stored.RefreshToken : response.RefreshToken,
            IdToken = string.IsNullOrWhiteSpace(response.IdentityToken) ? stored.IdToken : response.IdentityToken,
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(response.ExpiresIn)
        }).ConfigureAwait(false);
        _sessionSynchronized = false;
        return true;
    }

    private async Task<string> EstablishGuestSessionAsync(bool expiredAccount)
    {
        await _settingsService.SetUserTokenAsync(default).ConfigureAwait(false);
        ClearCustomer();
        RequiresSignIn |= expiredAccount;
        return await SynchronizeSessionAsync().ConfigureAwait(false);
    }

    private void ClearCustomer()
    {
        _sessionSynchronized = false;
        _currentCustomer = null;
        _customerContext?.Clear();
    }

    private sealed class SessionAuthenticationException : Exception { }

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
        var scope = _customerContext?.Current.Scope;
        if (scope is not null && scope.Environment != _sessionEnvironment) return string.Empty;
        try
        {
        using var client = _httpMessageHandler is null ? new HttpClient() : new HttpClient(_httpMessageHandler, disposeHandler: false);
        var authority = string.IsNullOrWhiteSpace(_settingsService.IdentityEndpointBase) ? "https://localhost:5243" : _settingsService.IdentityEndpointBase.TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(existingToken)) client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", existingToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await client.PostAsJsonAsync($"{authority}/api/identity/account/session", new { machineId = _settingsService.MachineId, requestId = _sessionRequestId }, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized) throw new SessionAuthenticationException();
        if (!response.IsSuccessStatusCode) return string.Empty;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        var accessToken = document.RootElement.GetProperty("access_token").GetString();
        var expiresIn = document.RootElement.TryGetProperty("expires_in", out var expires) ? expires.GetInt32() : 900;
        var customer = JsonSerializer.Deserialize<UserInfo>(document.RootElement.GetProperty("customer").GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (string.IsNullOrWhiteSpace(accessToken)) return string.Empty;
        var stored = await _settingsService.GetUserTokenAsync();
        var isGuest = document.RootElement.GetProperty("is_guest").GetBoolean();
        var expiresAt = document.RootElement.TryGetProperty("expires_at", out var expiry)
            ? expiry.GetDateTimeOffset() : DateTimeOffset.UtcNow.AddSeconds(expiresIn);
        if (expiresAt <= DateTimeOffset.UtcNow || customer is null) throw new HttpRequestException("身份服务返回了无效的会话结果。");
        if (scope is not null && !_customerContext.IsCurrent(scope)) return string.Empty;
        var migratedRefresh=document.RootElement.TryGetProperty("refresh_token",out var sessionRefresh)?sessionRefresh.GetString():null;
        await _settingsService.SetUserTokenAsync(new UserToken { AccessToken = accessToken, RefreshToken = isGuest ? "guest" : migratedRefresh ?? stored?.RefreshToken ?? string.Empty, IdToken = isGuest ? null : stored?.IdToken, ExpiresAt = expiresAt });
        customer.IsGuest |= isGuest;
        if (scope is not null && !_customerContext.TrySetIdentity(scope, customer)) return string.Empty;
        _currentCustomer = customer;
        if (!isGuest) RequiresSignIn = false;
        _sessionSynchronized = true;
        HasRegisteredAccountForMachine |= document.RootElement.TryGetProperty("registered_for_machine", out var registered) && registered.GetBoolean();
        _sessionRequestId = Guid.NewGuid().ToString("D");
        return accessToken;
        }
        catch (Exception ex) when (ex is not SessionAuthenticationException)
        {
            System.Diagnostics.Debug.WriteLine($"[Identity] Session synchronization failed: {ex.GetType().Name}.");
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
            Scope = "openid profile roles basket orders shops platform-admin offline_access",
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

