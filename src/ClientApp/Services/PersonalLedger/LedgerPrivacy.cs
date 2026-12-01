using System.Security.Cryptography;
using System.Text.Json;

namespace eShop.ClientApp.Services.PersonalLedger;

public sealed record LedgerPrivacyCredential(int Format, string Salt, string Hash, int Failures, DateTime RetryUtc);

// Storage is supplied by the client (SecureStorage); the verifier is also exercised without a device.
public sealed class LedgerPrivacy(Func<Task<string>> read, Func<string, Task> write, Func<DateTime> utcNow = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);
    private LedgerPrivacyCredential _credential;
    private bool _loaded;
    private int _lockVersion;
    public bool Enabled => _credential is not null;
    public bool IsLocked { get; private set; } = true;
    public event Action Changed;
    public async Task InitializeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_loaded) return;
            var json = await read();
            _credential = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<LedgerPrivacyCredential>(json) ?? throw new FormatException("隐私锁配置无法读取。");
            if (_credential is not null && (_credential.Format != 1 || Convert.FromBase64String(_credential.Salt).Length != 16 || Convert.FromBase64String(_credential.Hash).Length != 32 || _credential.Failures is < 0 or > 100))
                throw new FormatException("隐私锁配置无法读取，请保留本机数据。");
            _loaded = true; IsLocked = Enabled;
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }
    public void Check()
    {
        if (!_loaded || IsLocked) throw new InvalidOperationException("小账本已锁定，请先解锁后重试。");
    }
    public void Lock() { Interlocked.Increment(ref _lockVersion); if (!_loaded || Enabled) { IsLocked = true; Changed?.Invoke(); } }
    private static void ValidatePassword(string password)
    {
        if (password is null || password.Length is < 6 or > 128) throw new FormatException("隐私密码须为6至128个字符。");
    }
    public async Task UnlockAsync(string password)
    {
        await InitializeAsync(); await _gate.WaitAsync();
        int version = Volatile.Read(ref _lockVersion);
        try
        {
            await VerifyAsync(password);
            if (Enabled && version != Volatile.Read(ref _lockVersion)) throw new InvalidOperationException("应用已重新进入锁定状态，请再次解锁。");
            IsLocked = false;
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }
    private async Task VerifyAsync(string password)
    {
        if (_credential is null) return;
        if (_now() < _credential.RetryUtc) throw new InvalidOperationException($"尝试过多，请在 {Math.Ceiling((_credential.RetryUtc - _now()).TotalSeconds)} 秒后重试。");
        if (password is null || password.Length > 128) password = "";
        var hash = await Task.Run(() => Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(_credential.Salt), 210000, HashAlgorithmName.SHA256, 32));
        bool valid;
        try { valid = CryptographicOperations.FixedTimeEquals(hash, Convert.FromBase64String(_credential.Hash)); }
        finally { CryptographicOperations.ZeroMemory(hash); }
        var next = valid ? _credential with { Failures = 0, RetryUtc = default } : _credential with
        { Failures = Math.Min(100, _credential.Failures + 1), RetryUtc = _credential.Failures >= 4 ? _now().AddSeconds(Math.Min(300, 30 * (_credential.Failures - 3))) : default };
        await write(JsonSerializer.Serialize(next)); _credential = next;
        if (!valid) throw new InvalidOperationException(next.RetryUtc > _now() ? "密码错误，已暂时限制尝试，请稍后重试。" : "隐私密码不正确。");
    }
    public async Task ConfigureAsync(string currentPassword, string newPassword)
    {
        await InitializeAsync(); await _gate.WaitAsync();
        int version = Volatile.Read(ref _lockVersion);
        try
        {
            await VerifyAsync(currentPassword);
            LedgerPrivacyCredential next = null;
            if (!string.IsNullOrEmpty(newPassword))
            {
                ValidatePassword(newPassword); var salt = RandomNumberGenerator.GetBytes(16);
                var hash = await Task.Run(() => Rfc2898DeriveBytes.Pbkdf2(newPassword, salt, 210000, HashAlgorithmName.SHA256, 32));
                try { next = new(1, Convert.ToBase64String(salt), Convert.ToBase64String(hash), 0, default); }
                finally { CryptographicOperations.ZeroMemory(hash); }
            }
            await write(next is null ? "" : JsonSerializer.Serialize(next)); _credential = next;
            IsLocked = Enabled && version != Volatile.Read(ref _lockVersion);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }
}
