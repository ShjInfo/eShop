using System.Diagnostics;
using Npgsql;

namespace eShop.Shop.Backups;

public sealed class ShopBackupOptions
{
    public string Root {get;set;}=Path.Combine(AppContext.BaseDirectory,"shop-recovery");
    public string? ToolsDirectory {get;set;}
    // Development-only: tools can run inside an explicitly configured local database container.
    public string? DockerContainer {get;set;}
    public string DockerExecutable {get;set;}="docker";
    public Dictionary<string,string> ExternalDirectories {get;set;}=[];
    public bool AllowRecoverySwitch {get;set;}
    public CloudStorageInput? PlatformCloud {get;set;}
    public StorageServiceRecommendation? PlatformStorageService {get;set;}
    public List<StorageServiceRecommendation> StorageServices {get;set;}=[];
    public string? MaintenanceConnectionString {get;set;}
    // Optional development rollout boundary; null schedules all registered shops.
    public int[]? AutomaticShopIds {get;set;}
}
public sealed record BackupTarget(int ShopId,Guid ShopKey,Guid OwnerId,string Name,string ConnectionString,string StorageDirectory);
public sealed class BackupTools(ShopBackupOptions options)
{
    public bool Ready=>options.DockerContainer is not null||options.ToolsDirectory is {} dir&&
        new[]{"pg_dump","pg_restore"}.All(name=>File.Exists(Path.Combine(dir,name+(OperatingSystem.IsWindows()?".exe":""))));
    public async Task RunAsync(BackupTarget target,string tool,IEnumerable<string> arguments,string? inputFile,string? outputFile,CancellationToken ct)
    {
        if(tool is not ("pg_dump" or "pg_restore"))throw new InvalidOperationException();
        if(!Ready)throw new InvalidOperationException("PostgreSQL backup tools are not configured.");
        var db=new NpgsqlConnectionStringBuilder(target.ConnectionString);
        var docker=options.DockerContainer;
        var start=new ProcessStartInfo(docker is null?Path.Combine(options.ToolsDirectory!,tool+(OperatingSystem.IsWindows()?".exe":"")):options.DockerExecutable)
        {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        if(docker is not null)foreach(var arg in new[]{"exec","-i","-e","PGPASSWORD",docker,tool})start.ArgumentList.Add(arg);
        start.Environment["PGPASSWORD"]=db.Password;start.Environment["PGCONNECT_TIMEOUT"]="15";
        foreach(var arg in new[]{"-h",docker is null?db.Host!:"127.0.0.1","-p",(docker is null?db.Port:5432).ToString(),"-U",db.Username!,"-d",db.Database!})start.ArgumentList.Add(arg);
        foreach(var arg in arguments)start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new IOException("Cannot start backup tool.");
        var error=process.StandardError.ReadToEndAsync(ct);
        var output=Task.Run(async()=>{if(outputFile is null)await process.StandardOutput.BaseStream.CopyToAsync(Stream.Null,ct);else {await using var file=new FileStream(outputFile,FileMode.CreateNew,FileAccess.Write,FileShare.None);await process.StandardOutput.BaseStream.CopyToAsync(file,ct);}},ct);
        var input=Task.Run(async()=>{try {if(inputFile is not null){await using var file=File.OpenRead(inputFile);await file.CopyToAsync(process.StandardInput.BaseStream,ct);}}finally{process.StandardInput.Close();}},ct);
        try{await Task.WhenAll(output,input,process.WaitForExitAsync(ct)).WaitAsync(TimeSpan.FromMinutes(30),ct);}
        catch{if(!process.HasExited)process.Kill(true);throw;}
        await error;
        // Do not return subprocess stderr: it may contain host paths or connection details.
        if(process.ExitCode!=0)throw new IOException($"{tool} failed; source data has not been modified.");
    }
}
