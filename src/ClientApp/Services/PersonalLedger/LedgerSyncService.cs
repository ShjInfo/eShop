using System.Net.WebSockets;
using System.Text.Json;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services.PersonalLedger;

public sealed class LedgerSyncService
{
    private readonly CustomerContext _customers;
    private readonly IAppEnvironmentService _environment;
    private readonly ISettingsService _settings;
    private readonly HttpMessageInvoker _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LedgerStore _store;
    private readonly LedgerPhotoStore _photos;
    private LedgerRelaySession _session;
    private CustomerContext.Scope _scope;
    public string Status { get; private set; } = "多端同步未启用 · 账本保存在本机";
    public event Action Changed;

    public LedgerSyncService(CustomerContext customers, IAppEnvironmentService environment, ISettingsService settings, HttpMessageHandler handler = null, string dataDirectory = null)
    {
        _customers = customers; _environment = environment; _settings = settings;
        dataDirectory ??= FileSystem.AppDataDirectory;
        _store = new(Path.Combine(dataDirectory, "personal-ledger")); _photos = new(Path.Combine(dataDirectory, "personal-ledger-photos"));
        _http = new HttpMessageInvoker(handler ?? new HttpClientHandler(), disposeHandler: handler is null);
        _customers.Changed += () => { if (_scope is not null && !_customers.IsCurrent(_scope)) _ = ResumeAsync(); };
    }
    public static string Owner(CustomerContext.Scope scope) => JsonSerializer.Serialize(new { scope.Environment, scope.UserId });
    private static string SecretName(CustomerContext.Scope scope) => "ledger-sync-key-" + LedgerEntry.Key("sync-key", Owner(scope));
    private void SetStatus(string message) { Status = message; Changed?.Invoke(); }

    public async Task<string> PairingKeyAsync()
    {
        var scope = _customers.Current.Scope;
        if (!scope.IsAuthenticated) throw new InvalidOperationException("请先登录。");
        var key = await SecureStorage.Default.GetAsync(SecretName(scope));
        if (!_customers.IsCurrent(scope)) throw new InvalidOperationException("账号已切换。");
        return key;
    }

    public async Task ConfigureAsync(string code)
    {
        var scope = _customers.Current.Scope;
        if (!scope.IsAuthenticated || scope.Environment.UseMocks) throw new InvalidOperationException("请使用正式登录账号连接平台。");
        _ = LedgerSyncCrypto.Key(code, scope.UserId); // Validate before persisting.
        await SecureStorage.Default.SetAsync(SecretName(scope), code.Replace("-", "").Replace(" ", "").Trim().ToUpperInvariant());
        if (!_customers.IsCurrent(scope)) throw new InvalidOperationException("账号已切换，请重新配置同步。");
        await ResumeAsync(force: true);
    }

    public async Task StopAsync()
    {
        var scope = _customers.Current.Scope;
        SecureStorage.Default.Remove(SecretName(scope));
        await ResumeAsync(force: true);
    }

    public async Task ResumeAsync(bool force = false)
    {
        await _gate.WaitAsync();
        try
        {
            var scope = _customers.Current.Scope;
            if (!force && _scope == scope && _session is not null) return;
            if (_session is not null) { await _session.DisposeAsync(); _session = null; }
            _scope = scope;
            SetStatus("多端同步未启用 · 账本保存在本机");
            if (!scope.IsAuthenticated || scope.Environment.UseMocks) return;
            var code = await SecureStorage.Default.GetAsync(SecretName(scope));
            if (string.IsNullOrWhiteSpace(code) || !_customers.IsCurrent(scope)) return;
            byte[] key = LedgerSyncCrypto.Key(code, scope.UserId);
            string replica = await _store.ReplicaAsync(Owner(scope));
            var endpoint = _settings.IdentityEndpointBase.TrimEnd('/') + "/api/identity/account/ledger-sync";
            var uri = new UriBuilder(endpoint) { Scheme = endpoint.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws", Query = $"room={LedgerSyncCrypto.Room(key)}&device={replica}" }.Uri;
            async Task<WebSocket> Connect(CancellationToken ct)
            {
                if (!_customers.IsCurrent(scope)) throw new InvalidOperationException("账号已切换。");
                var token = await _environment.IdentityService.GetAuthTokenAsync().WaitAsync(ct);
                if (!_customers.IsCurrent(scope) || string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("请重新登录。");
                var socket = new ClientWebSocket();
                socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                try { await socket.ConnectAsync(uri, _http, ct); return socket; }
                catch { socket.Dispose(); throw; }
            }
            var session = new LedgerRelaySession(_store, Owner(scope), key, Connect, () => _customers.IsCurrent(scope), _photos);
            session.PhotoReceived += () => { if (_customers.IsCurrent(scope)) SetStatus("凭据照片已同步到本机。"); };
            session.Status += message => { if (_customers.IsCurrent(scope)) SetStatus(message); };
            session.Received += result =>
            {
                if (_customers.IsCurrent(scope)) SetStatus(result.Conflicts > 0 ? $"已收到同步 · {result.Conflicts} 笔冲突待选择，暂不计入合计" : $"已接收并合并 · 本次更新 {result.Changed} 笔");
            };
            _session = session;
            session.Start();
        }
        catch (Exception error)
        {
            SetStatus(error is InvalidOperationException or FormatException ? error.Message : "同步暂不可用，本机记账不受影响。请重新打开同步设置重试。");
        }
        finally { _gate.Release(); }
    }
    public void Refresh() => _session?.Refresh();
}
