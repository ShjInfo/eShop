using System.Diagnostics;
using System.Runtime.InteropServices;
#if WINDOWS
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
#endif

namespace eShop.ClientApp.Services.Shops;

internal static class B3RuntimeDiagnostics
{
    internal const string SwitchName = "eShop.B3RuntimeDiagnostics";
    private const string FileName = "b3-runtime.log";
    private static readonly object Gate = new();

    private static bool Enabled =>
        Environment.GetEnvironmentVariable("ESHOP_B3_DIAG") == "1" ||
        (AppContext.TryGetSwitch(SwitchName, out var enabled) && enabled);

    internal static void RecordEnvironment() => Record(() =>
    {
        using var process = Process.GetCurrentProcess();
        Write($"environment pid={process.Id} user={Environment.UserName}");
#if WINDOWS
        using var identity = WindowsIdentity.GetCurrent();
        const int tokenIsAppContainer = 29;
        var tokenRead = GetTokenInformation(identity.AccessToken, tokenIsAppContainer,
            out var appContainer, sizeof(int), out _);
        var tokenStatus = tokenRead ? (appContainer != 0).ToString() : $"unknown(win32={Marshal.GetLastWin32Error()})";
        uint length = 0;
        var packageStatus = GetCurrentPackageFullName(ref length, IntPtr.Zero);
        var packaged = packageStatus switch
        {
            15700 => "false",
            0 or 122 => "true",
            _ => $"unknown(win32={packageStatus})"
        };
        Write($"windows identity={identity.Name} isSystem={identity.IsSystem} sessionId={process.SessionId} appContainer={tokenStatus} packaged={packaged} packageStatus={packageStatus}");
#endif
        WritePath("base", () => AppContext.BaseDirectory);
        WritePath("current", () => Environment.CurrentDirectory);
        WritePath("appData", () => FileSystem.AppDataDirectory);
        WritePath("cache", () => FileSystem.CacheDirectory);
        WritePath("localApplicationData", () => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        WritePath("temp", Path.GetTempPath);
#if WINDOWS
        B3TokenDiagnostics.RecordEnvironment();
#endif
    });

    internal static void RecordCandidate(int index, string? path) => Record(() =>
    {
        Write($"candidate={index} path={path ?? "<null>"} exists={Directory.Exists(path)} attributes={Attributes(path)}");
#if WINDOWS
        if (path is not null) B3TokenDiagnostics.RecordCandidate(index, path);
#endif
    });

    internal static void RecordCandidateFailure(int index, string? path, Exception error) => Record(() =>
        Write($"candidate={index} path={path ?? "<null>"} failed type={error.GetType().FullName} hr=0x{error.HResult:X8}"));

    internal static void RecordResolution(string? path) => Record(() =>
        Write($"resolved root={path ?? "<null>"} store={(path is null ? "memory" : "disk")}"));

    internal static void RecordMemorySave() => Record(() => Write("save store=memory diskPath=<null>"));

    internal static void RecordSaveFailure(string? path, Exception error) => Record(() =>
    {
        var directory = path is null ? null : Path.GetDirectoryName(path);
        Write($"save store=disk path={path ?? "<null>"} directoryExists={Directory.Exists(directory)} fileExists={File.Exists(path)} type={error.GetType().FullName} hr=0x{error.HResult:X8}");
        if (directory is null) return;

        var probe = Path.Combine(directory, ".b3-diag-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(probe, "probe");
            Write("save file-write probe=ok");
        }
        catch (Exception probeError)
        {
            Write($"save file-write probe=failed type={probeError.GetType().FullName} hr=0x{probeError.HResult:X8}");
        }
        finally
        {
            if (File.Exists(probe)) File.Delete(probe);
        }
    });

    private static string Attributes(string? path)
    {
        if (path is null) return "<unknown>";
        try { return File.GetAttributes(path).ToString(); }
        catch (Exception error) { return $"{error.GetType().Name}/0x{error.HResult:X8}"; }
    }

    private static void WritePath(string name, Func<string> getPath)
    {
        try { Write($"path {name}={getPath()}"); }
        catch (Exception error) { Write($"path {name} failed type={error.GetType().FullName} hr=0x{error.HResult:X8}"); }
    }

    private static void Record(Action record)
    {
        try
        {
            if (Enabled) record();
        }
        catch (Exception error) { Debug.WriteLine($"B3 diagnosis failed: {error.GetType().FullName} 0x{error.HResult:X8}"); }
    }

    internal static void WriteToken(string message) => Record(() => Write(message, "b3-token.log"));

    private static void Write(string message, string fileName = FileName)
    {
        var line = $"{DateTimeOffset.Now:O} {message}";
        Debug.WriteLine(line);
        lock (Gate)
        {
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, fileName), line + Environment.NewLine); }
            catch (Exception)
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), fileName), line + Environment.NewLine);
            }
        }
    }

#if WINDOWS
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out int information, int informationLength, out uint returnLength);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint length, IntPtr packageFullName);
#endif
}
