using Android.Content;
using AndroidFileProvider = AndroidX.Core.Content.FileProvider;
using AndroidSettings = Android.Provider.Settings;
using AndroidUri = Android.Net.Uri;

namespace eShop.ClientApp.Services.Updates;

internal sealed class AndroidUpdateInstaller : IUpdateInstaller
{
    public string PackagePath => Path.Combine(FileSystem.CacheDirectory, "verified-update", "update.apk");

    public void EnsureAvailable() { }

    public Task InstallAsync(string package, UpdateRelease release)
    {
        var activity = global::Microsoft.Maui.ApplicationModel.Platform.CurrentActivity ?? throw new UpdateInstallException("请返回应用后重新安装。");
        var manager = activity.PackageManager;
        var archive = manager?.GetPackageArchiveInfo(package, 0);
        if (archive?.PackageName != activity.PackageName ||
            (OperatingSystem.IsAndroidVersionAtLeast(28) ? archive.LongVersionCode : archive.VersionCode) != release.VersionCode ||
            archive.VersionName != release.Version)
        {
            File.Delete(package);
            throw new UpdateInstallException("安装包的应用或版本与更新清单不一致，请重新下载。");
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(26) && manager?.CanRequestPackageInstalls() != true)
        {
            throw new AndroidInstallPermissionException();
        }

        var uri = AndroidFileProvider.GetUriForFile(activity, $"{activity.PackageName}.fileprovider", new Java.IO.File(package));
        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        try { activity.StartActivity(intent); }
        catch (ActivityNotFoundException) { throw new UpdateInstallException("系统安装程序不可用，请在设备设置中检查安装限制。"); }
        return Task.CompletedTask;
    }

    internal static void OpenInstallSettings()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26) || global::Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is not { } activity) return;
        using var settings = new Intent(AndroidSettings.ActionManageUnknownAppSources, AndroidUri.Parse($"package:{activity.PackageName}"));
        activity.StartActivity(settings);
    }
}

internal sealed class AndroidInstallPermissionException()
    : UpdateInstallException("请允许街商汇安装未知应用。返回后点「立即更新」，已校验的安装包会直接复用。");
