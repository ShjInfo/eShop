using System.Diagnostics;
using Npgsql;
namespace eShop.SelfHosting;

public static class EmbeddedPostgres
{
    public static async Task RunAsync(string executable,IEnumerable<string> arguments,string? password=null,CancellationToken ct=default)
    {
        var args=arguments.ToArray();
        var capture=!(Path.GetFileNameWithoutExtension(executable)=="pg_ctl"&&args.FirstOrDefault()=="start");
        var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=capture,RedirectStandardError=capture};
        foreach(var arg in args)start.ArgumentList.Add(arg);
        if(password is not null)start.Environment["PGPASSWORD"]=password;
        using var process=Process.Start(start)??throw new InvalidOperationException("Cannot start bundled PostgreSQL program.");
        var output=capture?process.StandardOutput.ReadToEndAsync(ct):Task.FromResult("");var error=capture?process.StandardError.ReadToEndAsync(ct):Task.FromResult("");
        try{await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromMinutes(3),ct);}
        catch{if(!process.HasExited)process.Kill(true);throw;}
        var text=(await output)+(await error);
        if(process.ExitCode!=0)throw new InvalidOperationException(Path.GetFileName(executable)+" failed: "+(password is null?text:text.Replace(password,"[redacted]")));
    }
    public static async Task StartAsync(LocalSettings settings,CancellationToken ct)
    {
        if(settings.PostgresBin is null||settings.PostgresData is null)throw new InvalidDataException("PostgreSQL configuration is missing; run the new installer.");
        var options=new NpgsqlConnectionStringBuilder(settings.ConnectionString);
        if(options.Host!="127.0.0.1")throw new InvalidDataException("The embedded database must use loopback only.");
        if(await IsRunningAsync(settings))return;
        await RunAsync(Path.Combine(settings.PostgresBin,"pg_ctl.exe"),["start","-D",settings.PostgresData,"-w","-l",Path.Combine(settings.DataRoot!,"postgres.log"),"-o",$"-h 127.0.0.1 -p {options.Port}"],ct:ct);
    }
    public static async Task StopAsync(LocalSettings settings)
    {
        if(settings.PostgresBin is not null&&settings.PostgresData is not null&&await IsRunningAsync(settings))
            await RunAsync(Path.Combine(settings.PostgresBin,"pg_ctl.exe"),["stop","-D",settings.PostgresData,"-m","fast","-w"]);
    }
    private static async Task<bool> IsRunningAsync(LocalSettings settings)
    {
        var start=new ProcessStartInfo(Path.Combine(settings.PostgresBin!,"pg_ctl.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in new[]{"status","-D",settings.PostgresData!})start.ArgumentList.Add(arg);
        using var process=Process.Start(start)!;
        var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();await output;await error;return process.ExitCode==0;
    }
    public static async Task BackupAsync(LocalSettings settings,string target,CancellationToken ct)
    {
        var c=new NpgsqlConnectionStringBuilder(settings.ConnectionString);
        await RunAsync(Path.Combine(settings.PostgresBin!,"pg_dump.exe"),["-h","127.0.0.1","-p",c.Port.ToString(),"-U",c.Username!,"-d",c.Database!,"-Fc","-f",target],c.Password,ct);
        if(!File.Exists(target)||new FileInfo(target).Length==0)throw new InvalidDataException("Backup was not created. Upgrade stopped.");
    }
}
