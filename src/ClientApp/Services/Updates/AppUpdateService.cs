using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography;
using System.Reflection;
using System.Text.Json;

namespace eShop.ClientApp.Services.Updates;

internal enum UpdateKind { NoUpdate, OptionalUpdate, ForcedUpdate }

internal sealed record UpdateRelease(string Version, int VersionCode, int MinVersionCode,
    Uri Package, long Size, string Sha256, string Notes);

internal sealed record UpdateCheck(UpdateKind Kind, UpdateRelease Release = null, bool Unavailable = false);

public sealed class AppUpdateService
{
    private const string DownloadRoot = "https://jieshanghui.cn/download/";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _checkLock = new(1, 1);
    private readonly SemaphoreSlim _presentationLock = new(1, 1);
    private readonly UpdateDownloader _downloader;
    private readonly IUpdateInstaller _installer;
    private readonly string _platform;
    private readonly Uri _manifestRoot;
    private readonly string _versionKey;
    private readonly string _requiredKey;
    private readonly int _versionCode;
    private readonly bool _alwaysCheck;

    public AppUpdateService()
    {
#if ANDROID
        _platform = "android";
        _installer = new AndroidUpdateInstaller();
#elif WINDOWS
        _platform = "windows";
#else
        _platform = null;
        _installer = null;
#endif
        _versionCode = int.TryParse(ReadMetadata("EshopVersionCode"), NumberStyles.None,
            CultureInfo.InvariantCulture, out var code) ? code : 0;
        var configuredRoot = ReadMetadata("EshopUpdateManifestBase") ?? DownloadRoot;
        if (Uri.TryCreate(configuredRoot, UriKind.Absolute, out var root) &&
            root.Scheme == Uri.UriSchemeHttps && root.Host.Length > 0 &&
            root.UserInfo.Length == 0 && root.Query.Length == 0 && root.Fragment.Length == 0 &&
            root.AbsolutePath.EndsWith('/'))
            _manifestRoot = root;

        _alwaysCheck = _manifestRoot?.Host == "localhost" && ReadMetadata("EshopUpdateAlwaysCheck") == "true";
#if WINDOWS
        _installer = new WindowsUpdateInstaller(_alwaysCheck);
#endif

        // A test build must keep its throttle and cached minimum version separate from production.
        var channel = _manifestRoot?.AbsoluteUri == DownloadRoot ? "" : $"_{_manifestRoot?.AbsoluteUri}";
        _versionKey = $"app_update_{_platform}_{_versionCode}{channel}";
        _requiredKey = $"app_update_{_platform}_required{channel}";
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
#if ANDROID
        var fingerprint = ReadMetadata("EshopAndroidTestCertificateSha256");
        if (fingerprint is { Length: 64 } && fingerprint.All(Uri.IsHexDigit) &&
            _manifestRoot?.Host == "localhost" && AppInfo.Current.PackageName == "com.companyname.eshop.updateacceptance")
        {
            // USB acceptance builds trust only this certificate, for the exact local HTTPS server.
            handler.ServerCertificateCustomValidationCallback = (request, certificate, _, errors) =>
                errors == SslPolicyErrors.None ||
                (errors == SslPolicyErrors.RemoteCertificateChainErrors && certificate is not null &&
                 request.RequestUri is { Scheme: "https", Host: "localhost" } uri && uri.Port == _manifestRoot.Port &&
                 DateTime.Now >= certificate.NotBefore && DateTime.Now <= certificate.NotAfter &&
                 certificate.GetCertHashString(HashAlgorithmName.SHA256).Equals(fingerprint, StringComparison.OrdinalIgnoreCase));
        }
#endif
        _http = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = 64 * 1024
        };
        _downloader = new UpdateDownloader(_http);
    }

    public bool IsSupported => _installer is not null && _manifestRoot is not null && _versionCode > 0;
    public string CurrentVersion => _platform == "android"
        ? AppInfo.Current.VersionString
        : ReadMetadata("EshopVersionName") ?? AppInfo.Current.VersionString;

    public async Task PresentAsync(Page host, bool manual = false)
    {
        if (!IsSupported || !await _presentationLock.WaitAsync(0)) return;
        try
        {
#if WINDOWS
            var windowsInstaller = (WindowsUpdateInstaller)_installer;
            windowsInstaller.ReportReady();
            if (windowsInstaller.TakeFailureNotice())
            {
                var notice = new AppUpdatePage("更新失败", "已尝试恢复原版本。详情见安装目录下的 update\\apply.log。");
                await host.Navigation.PushModalAsync(notice);
                await notice.Completed;
                return;
            }
#endif
            var check = await CheckAsync(manual);
            if (check.Kind == UpdateKind.NoUpdate)
            {
                if (manual)
                    await host.DisplayAlertAsync("检查更新", check.Unavailable ? "暂时无法检查更新，请稍后重试。" : "当前已是最新版本。", "确定");
                return;
            }

            var page = new AppUpdatePage(this, check);
            await host.Navigation.PushModalAsync(page);
            await page.Completed;
        }
        finally { _presentationLock.Release(); }
    }

    internal async Task<UpdateCheck> CheckAsync(bool manual = false)
    {
        if (!IsSupported) return new(UpdateKind.NoUpdate);
        await _checkLock.WaitAsync();
        try
        {
            var cached = TryParse(Preferences.Default.Get(_requiredKey, ""));
            var lastCheck = Preferences.Default.Get(_versionKey, 0L);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!manual && !_alwaysCheck && lastCheck <= now && now - lastCheck < CheckInterval.TotalSeconds)
                return RequiredOrNone(cached);

            Preferences.Default.Set(_versionKey, now);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
#if ANDROID
                if (_manifestRoot.Host == "localhost")
                    Android.Util.Log.Info("EShopUpdate", $"Checking update manifest (version code {_versionCode}).");
#endif
                using var response = await _http.GetAsync(new Uri(_manifestRoot, $"version-{_platform}.json"), timeout.Token);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(timeout.Token);
                var release = TryParse(json);
#if ANDROID
                if (_manifestRoot.Host == "localhost" && release is not null)
                    Android.Util.Log.Info("EShopUpdate", $"Manifest version {release.Version} ({release.VersionCode}).");
#endif
                if (release is null) return RequiredOrNone(cached, unavailable: true);
                if (release.VersionCode <= _versionCode)
                {
                    // 旧清单无法解除较新清单声明的强制更新。
                    return RequiredOrNone(cached);
                }
                if (cached is not null && release.VersionCode < cached.VersionCode)
                    return RequiredOrNone(cached);
                if (release.MinVersionCode > _versionCode)
                {
                    Preferences.Default.Set(_requiredKey, json);
                    return new(UpdateKind.ForcedUpdate, release);
                }
                Preferences.Default.Remove(_requiredKey);
                return new(UpdateKind.OptionalUpdate, release);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                return RequiredOrNone(cached, unavailable: true);
            }
        }
        finally { _checkLock.Release(); }
    }

    internal async Task<string> DownloadAsync(UpdateRelease release, IProgress<double> progress, CancellationToken cancellationToken)
    {
        _installer.EnsureAvailable();
        return await _downloader.DownloadAsync(release, _installer.PackagePath, progress, cancellationToken);
    }

    internal Task InstallAsync(string package, UpdateRelease release) => _installer.InstallAsync(package, release);

    private UpdateCheck RequiredOrNone(UpdateRelease cached, bool unavailable = false) =>
        cached is not null && cached.VersionCode > _versionCode && cached.MinVersionCode > _versionCode
            ? new(UpdateKind.ForcedUpdate, cached)
            : new(UpdateKind.NoUpdate, Unavailable: unavailable);

    private UpdateRelease TryParse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var item = document.RootElement;
            var name = item.GetProperty("version").GetString();
            var code = item.GetProperty("versionCode").GetInt32();
            var minimum = item.GetProperty("minVersionCode").GetInt32();
            var size = item.GetProperty("size").GetInt64();
            var hash = item.GetProperty("sha256").GetString();
            var url = item.GetProperty(_platform == "android" ? "apkUrl" : "zipUrl").GetString();
            var notes = item.TryGetProperty("notes", out var value) ? value.GetString() : null;
            if (!Version.TryParse(name, out var parsed) || parsed.Build < 0 ||
                code <= 0 || minimum <= 0 || minimum > code || size <= 0 ||
                hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var package) || package.Scheme != Uri.UriSchemeHttps ||
                package.UserInfo.Length > 0 || package.Fragment.Length > 0)
                return null;
            return new(name, code, minimum, package, size, hash, notes);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    private static string ReadMetadata(string key) => typeof(AppUpdateService).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == key)?.Value;
}
