using System.Diagnostics;
using System.Globalization;

namespace eShop.ClientApp.Services.Updates;

internal sealed class WindowsUpdateInstaller(bool developmentChannel) : IUpdateInstaller
{
    private readonly string _root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Jieshanghui", developmentChannel ? "ClientAppDev" : "ClientApp");

    public string PackagePath => Path.Combine(_root, "update", "update.zip");

    internal void ReportReady()
    {
        var marker = Environment.GetEnvironmentVariable("ESHOP_UPDATE_READY");
        Environment.SetEnvironmentVariable("ESHOP_UPDATE_READY", null);
        if (string.IsNullOrEmpty(marker) || !string.Equals(Path.GetDirectoryName(marker), Path.Combine(_root, "update"), StringComparison.OrdinalIgnoreCase)) return;
        if (!Path.GetFileName(marker).StartsWith("ready-", StringComparison.Ordinal)) return;
        try { File.WriteAllText(marker, "ready"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal bool TakeFailureNotice()
    {
        var notice = Path.Combine(_root, "update", "apply.failed");
        if (!File.Exists(notice)) return false;
        try { File.Delete(notice); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        return true;
    }

    public void EnsureAvailable()
    {
        var current = Path.Combine(_root, "current");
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
                "-AppPid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture), "-Zip", package, "-Root", _root,
                "-Sha256", release.Sha256, "-Size", release.Size.ToString(CultureInfo.InvariantCulture),
                "-ExpectedVersion", $"{Version.Parse(release.Version).ToString(3)}.{release.VersionCode}"
            })
                start.ArgumentList.Add(argument);
            if (developmentChannel)
                start.ArgumentList.Add("-DevelopmentChannel");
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
