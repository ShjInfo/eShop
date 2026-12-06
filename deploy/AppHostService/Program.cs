using System.Diagnostics;
using System.IO.Pipes;
using System.ServiceProcess;
using System.Text;

namespace eShop.AppHostService;

internal sealed class AppHostService : ServiceBase
{
    private const string RepoRoot = @"D:\netmaui\eShop";
    private const string ScriptPath = @"D:\netmaui\eShop\deploy\start-platform.ps1";
    private const string LogPath = @"D:\netmaui\eShop\artifacts\logs\apphost-service.log";
    private const string ChildLogPath = @"D:\netmaui\eShop\artifacts\logs\apphost-service-child.log";
    private readonly ManualResetEventSlim stopped = new(false);
    private Thread? worker;
    private Process? child;

    public AppHostService()
    {
        ServiceName = "eShopAppHost";
        CanStop = true;
        CanShutdown = true;
        AutoLog = true;
    }

    protected override void OnStart(string[] args)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        Log("service starting");
        worker = new Thread(Run) { IsBackground = true, Name = "eShopAppHostWorker" };
        worker.Start();
    }

    protected override void OnStop()
    {
        Log("service stopping");
        stopped.Set();
        try
        {
            if (child is { HasExited: false })
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit(15000);
            }
        }
        catch (Exception ex) { Log("stop error: " + ex); }
        worker?.Join(TimeSpan.FromSeconds(10));
        Log("service stopped");
    }

    protected override void OnShutdown() => OnStop();

    internal void StartForConsole() => OnStart([]);
    internal void StopForConsole() => OnStop();

    private void Run()
    {
        while (!stopped.IsSet)
        {
            try
            {
                if (!WaitForDocker(TimeSpan.FromMinutes(5)))
                {
                    Log("docker pipe not available; retrying");
                    stopped.Wait(TimeSpan.FromSeconds(15));
                    continue;
                }

                Log("starting start-platform.ps1");
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{ScriptPath}\"",
                    WorkingDirectory = RepoRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                // AppHost 仍使用 Administrator 的 .aspire / 证书 / Docker 配置；
                // 服务本身是 LocalSystem，显式把子进程的用户目录指回去。
                psi.Environment["USERPROFILE"] = @"C:\Users\Administrator";
                psi.Environment["HOME"] = @"C:\Users\Administrator";
                psi.Environment["HOMEDRIVE"] = "C:";
                psi.Environment["HOMEPATH"] = @"\Users\Administrator";
                psi.Environment["DOTNET_CLI_HOME"] = @"C:\Users\Administrator";

                child = Process.Start(psi);
                if (child is null)
                {
                    Log("Process.Start returned null");
                    stopped.Wait(TimeSpan.FromSeconds(15));
                    continue;
                }

                child.OutputDataReceived += (_, e) => LogChild("OUT " + e.Data);
                child.ErrorDataReceived += (_, e) => LogChild("ERR " + e.Data);
                child.BeginOutputReadLine();
                child.BeginErrorReadLine();
                Log($"start-platform pid={child.Id}");
                child.WaitForExit();
                Log($"start-platform exited code={child.ExitCode}");
            }
            catch (Exception ex)
            {
                Log("worker error: " + ex);
            }

            if (!stopped.IsSet) stopped.Wait(TimeSpan.FromSeconds(15));
        }
    }

    private static bool WaitForDocker(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", "docker_engine", PipeDirection.InOut);
                pipe.Connect(1000);
                return true;
            }
            catch (System.TimeoutException) { }
            catch (IOException) { }
            Thread.Sleep(2000);
        }
        return false;
    }

    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(LogPath,
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}",
                new UTF8Encoding(false));
        }
        catch { }
    }

    private static void LogChild(string? message)
    {
        if (message is null) return;
        try
        {
            File.AppendAllText(ChildLogPath,
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}",
                new UTF8Encoding(false));
        }
        catch { }
    }
}

internal static class Program
{
    private static void Main(string[] args)
    {
        if (Environment.UserInteractive && args.Contains("--console"))
        {
            var service = new AppHostService();
            service.StartForConsole();
            Console.WriteLine("Press Enter to stop.");
            Console.ReadLine();
            service.StopForConsole();
            return;
        }

        ServiceBase.Run(new AppHostService());
    }
}
