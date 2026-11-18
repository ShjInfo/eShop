using System.Diagnostics;
using System.Globalization;

namespace eShop.ClientApp.Services.Updates;

internal sealed class WindowsUpdateInstaller : IUpdateInstaller
{
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Jieshanghui", "ClientApp");

    public string PackagePath => Path.Combine(Root, "update", "update.zip");

    internal static void ReportReady()
    {
        var marker = Environment.GetEnvironmentVariable("ESHOP_UPDATE_READY");
        Environment.SetEnvironmentVariable("ESHOP_UPDATE_READY", null);
        if (string.IsNullOrEmpty(marker) || !string.Equals(Path.GetDirectoryName(marker), Path.Combine(Root, "update"), StringComparison.OrdinalIgnoreCase)) return;
        if (!Path.GetFileName(marker).StartsWith("ready-", StringComparison.Ordinal)) return;
        try { File.WriteAllText(marker, "ready"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static bool TakeFailureNotice()
    {
        var notice = Path.Combine(Root, "update", "apply.failed");
        if (!File.Exists(notice)) return false;
        try { File.Delete(notice); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        return true;
    }

    public void EnsureAvailable()
    {
        var current = Path.Combine(Root, "current");
        var running = Environment.ProcessPath;
        if (!string.Equals(running, Path.Combine(current, "ClientApp.exe"), StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateInstallException($"请退出应用并将 Windows 安装包完整解压到 {current}，然后从该目录启动。系统目录可能需要管理员权限。");
        }
    }

    public async Task InstallAsync(string package, UpdateRelease release)
    {
        EnsureAvailable();
        var script = Path.Combine(Path.GetTempPath(), $"eshop-apply-{Guid.NewGuid():N}.ps1");
        try
        {
            await using (var source = await FileSystem.OpenAppPackageFileAsync("apply-update.ps1"))
            await using (var target = new FileStream(script, FileMode.CreateNew, FileAccess.Write))
                await source.CopyToAsync(target);

            var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var start = new ProcessStartInfo(shell)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                // Do not hold the installed directory open while the updater renames it.
                WorkingDirectory = Path.GetDirectoryName(script)
            };
            foreach (var argument in new[]
            {
                "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                "-AppPid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture), "-Zip", package, "-Root", Root,
                "-Sha256", release.Sha256, "-Size", release.Size.ToString(CultureInfo.InvariantCulture),
                "-ExpectedVersion", $"{release.Version}.{release.VersionCode}"
            })
                start.ArgumentList.Add(argument);
            using var updater = Process.Start(start)
                ?? throw new UpdateInstallException("无法启动 Windows 更新程序。");
        }
        catch
        {
            File.Delete(script);
            throw;
        }

        Environment.Exit(0);
    }
}
