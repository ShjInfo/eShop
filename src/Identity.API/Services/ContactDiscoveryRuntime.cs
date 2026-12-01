#nullable enable
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace eShop.Identity.API.Services;

public sealed class ContactDiscoveryRuntime(IConfiguration configuration,IWebHostEnvironment environment,ILogger<ContactDiscoveryRuntime>? logger=null)
{
    private readonly SemaphoreSlim _slots=new(2);
    private string Script=>Path.Combine(configuration["ContactDiscovery:RuntimeDirectory"]??Path.Combine(AppContext.BaseDirectory,"ContactDiscoveryRuntime"),"server.cjs");
    public bool Ready=>File.Exists(Script)&&File.Exists(Path.Combine(Path.GetDirectoryName(Script)!,"manifest.json"));
    private Task<bool>? _probe;
    private readonly object _probeGate=new();
    public Task<bool> ProbeAsync()
    {
        lock(_probeGate)return _probe??=ProbeCoreAsync();
    }
    private async Task<bool> ProbeCoreAsync()
    {
        try
        {
            if(!Ready)throw new InvalidDataException();
            using var manifest=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(Script)!,"manifest.json")));
            var expected=manifest.RootElement.GetProperty("outputs").GetProperty("server.cjs").GetString();
            await using var script=File.OpenRead(Script);
            if(!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(script)),expected,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
            var info=new ProcessStartInfo(configuration["ContactDiscovery:NodeExecutable"]??"node")
                {RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
            info.ArgumentList.Add("--version");using var process=Process.Start(info)??throw new InvalidOperationException();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                var output=process.StandardOutput.ReadToEndAsync(timeout.Token);var errors=process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);var version=(await output).Trim().TrimStart('v');await errors;
                if(process.ExitCode!=0||!Version.TryParse(version,out var parsed)||parsed.Major<20)throw new InvalidDataException();
            }
            finally{if(!process.HasExited)process.Kill(entireProcessTree:true);}
            logger?.LogInformation("Contact discovery runtime probe succeeded; artifact digest and Node version checked.");
            return true;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception or OperationCanceledException or KeyNotFoundException)
        {
            logger?.LogError("Contact discovery runtime unavailable. DiagnosticType={DiagnosticType}. Check Node 20+ and verified artifacts; invitation links remain available.",ex.GetType().Name);
            return false;
        }
    }
    public async Task<JsonDocument> RunAsync(object input,CancellationToken ct)
    {
        if(!await ProbeAsync())throw new PasswordResetException(503,"隐私匹配运行环境或产物校验未通过，请使用名片或邀请链接添加，并联系平台维护。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(25));
        if(!await _slots.WaitAsync(TimeSpan.FromSeconds(2),timeout.Token))throw new PasswordResetException(429,"隐私匹配正在忙，请稍后重试。");
        try{
            var info=new ProcessStartInfo(configuration["ContactDiscovery:NodeExecutable"]??"node"){
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true,
                WorkingDirectory=environment.ContentRootPath};
            info.ArgumentList.Add(Script);using var process=new Process{StartInfo=info};var started=false;
            try{
                started=process.Start();if(!started)throw new InvalidOperationException();
                var output=process.StandardOutput.ReadToEndAsync(timeout.Token);
                var errors=process.StandardError.ReadToEndAsync(timeout.Token);
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(input).AsMemory(),timeout.Token);process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);var text=await output;var stderr=await errors;
                if(process.ExitCode!=0||text.Length>12*1024*1024)
                {
                    // stderr may contain input values. Never log raw contacts or PSI secrets.
                    logger?.LogWarning("Contact discovery process failed. ExitCode={ExitCode} StderrCharacters={StderrCharacters}",process.ExitCode,stderr.Length);
                    throw new PasswordResetException(400,"隐私匹配数据无效，请重新发起。");
                }
                return JsonDocument.Parse(text);
            }catch(System.ComponentModel.Win32Exception){throw new PasswordResetException(503,"隐私匹配运行环境不可用，请使用名片或邀请链接添加。");}
            finally{if(started&&!process.HasExited)process.Kill(entireProcessTree:true);}
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new PasswordResetException(503,"隐私匹配超时，请稍后重试。");}
        finally{_slots.Release();}
    }
}
