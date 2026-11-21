using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace eShop.Shop.Backups;

public sealed record BackupState(BackupPolicy Policy,DateTimeOffset? LastAttemptUtc=null,DateTimeOffset? LastSuccessUtc=null,
    DateTimeOffset? LastVerifiedUtc=null,DateTimeOffset? KeySavedAtUtc=null,string? Error=null,
    IReadOnlyList<BackupRecord>? Records=null,IReadOnlyList<RecoveryCase>? Cases=null);

public sealed class BackupStore(ShopBackupOptions options)
{
    public bool HasRecoveryGate()
    {
        if(!Directory.Exists(options.Root))return false;
        foreach(var directory in Directory.EnumerateDirectories(options.Root))
        {
            if(!Guid.TryParseExact(Path.GetFileName(directory),"N",out _))continue;
            var path=Path.Combine(directory,"state.json");if(!File.Exists(path))continue;
            try
            {
                if((JsonSerializer.Deserialize<BackupState>(File.ReadAllText(path))?.Cases??[]).Any(c=>c.State is "Switching" or "RestoredPendingReconciliation" or "ResultReview"))return true;
            }
            catch(JsonException){return true;}
        }
        return false;
    }
    public string ShopDirectory(BackupTarget target)
    {
        var path=Path.Combine(Path.GetFullPath(options.Root),target.ShopKey.ToString("N"));
        PrivateDirectory(path);return path;
    }
    public string Archive(BackupTarget target,Guid id)=>Path.Combine(ShopDirectory(target),id.ToString("N")+".esbk");
    public string NewWorkDirectory(BackupTarget target)
    {var path=Path.Combine(ShopDirectory(target),"work-"+Guid.NewGuid().ToString("N"));PrivateDirectory(path);return path;}
    public void RemoveWorkDirectory(BackupTarget target,string path)
    {
        var root=Path.GetFullPath(ShopDirectory(target))+Path.DirectorySeparatorChar;
        var resolved=Path.GetFullPath(path);
        if(!resolved.StartsWith(root,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(path).StartsWith("work-",StringComparison.Ordinal))throw new InvalidOperationException();
        if(Directory.Exists(path))Directory.Delete(path,true);
    }
    public BackupState Read(BackupTarget target)
    {
        var path=Path.Combine(ShopDirectory(target),"state.json");
        // Never silently replace damaged control metadata with an empty successful state.
        return File.Exists(path)?JsonSerializer.Deserialize<BackupState>(File.ReadAllText(path))??throw new InvalidDataException("Backup control metadata is invalid."):new(new());
    }
    public async Task WriteAsync(BackupTarget target,BackupState state,CancellationToken ct)
    {
        var path=Path.Combine(ShopDirectory(target),"state.json");var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(state),ct);File.Move(temp,path,true);
    }
    public async Task<byte[]> KeyAsync(BackupTarget target,CancellationToken ct)
    {
        var path=Path.Combine(ShopDirectory(target),"recovery.key");
        if(File.Exists(path)){var saved=await File.ReadAllBytesAsync(path,ct);if(saved.Length!=32)throw new CryptographicException();return saved;}
        if(Read(target).Records?.Count>0)throw new CryptographicException("Existing backup key is missing; it will not be replaced.");
        var key=RandomNumberGenerator.GetBytes(32);
        try{await using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);await file.WriteAsync(key,ct);}
        catch(IOException)when(File.Exists(path)){return await File.ReadAllBytesAsync(path,ct);}
        if(!OperatingSystem.IsWindows())File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserWrite);
        return key;
    }
    public IReadOnlyList<BackupDestination> Destinations(BackupTarget? target=null)=>DestinationPaths().Select(pair=>
    {
        bool ready;long? free=null;
        try{ready=Directory.Exists(pair.Value.Path);if(ready)free=new DriveInfo(Path.GetPathRoot(pair.Value.Path)!).AvailableFreeSpace;}catch(IOException){ready=false;}catch(UnauthorizedAccessException){ready=false;}catch(ArgumentException){ready=false;}
        return new BackupDestination(pair.Key,pair.Value.Name,ready,free);
    }).Concat(options.PlatformCloud is null||options.PlatformStorageService is not {} disclosure||!ShopBackupEngine.ValidRecommendation(disclosure)
        ?[]:new[]{new BackupDestination("cloud:platform",disclosure.Name+"（请先核对下方服务条款与费用）",true,null)})
      .Concat(target is not null&&File.Exists(Path.Combine(ShopDirectory(target),"cloud.esbk"))
        ?new[]{new BackupDestination("cloud:own","店主已有的S3兼容存储（已通过接入测试）",true,null)}:[]).ToArray();
    public string? ExternalDirectory(BackupTarget target,string? id)
    {
        if(id is null||!DestinationPaths().TryGetValue(id,out var destination)||!Directory.Exists(destination.Path))return null;
        var root=Path.GetFullPath(destination.Path);
        if(root.StartsWith(Path.GetFullPath(options.Root),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("External target must be separate from primary backup storage.");
        return Path.Combine(root,"JieshanghuiBackups",target.ShopKey.ToString("N"));
    }
    private Dictionary<string,(string Path,string Name)> DestinationPaths()
    {
        var result=options.ExternalDirectories.ToDictionary(p=>"approved:"+p.Key,p=>(Path.GetFullPath(p.Value),p.Key),StringComparer.Ordinal);
        if(OperatingSystem.IsWindows())
            foreach(var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if(!drive.IsReady||drive.DriveType!=DriveType.Removable)continue;
                    var name=new StringBuilder(260);
                    if(!GetVolumeNameForVolumeMountPoint(drive.RootDirectory.FullName,name,name.Capacity))continue;
                    var id="usb:"+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToString())));
                    result[id]=(drive.RootDirectory.FullName,$"U盘 {drive.VolumeLabel}（{drive.Name}）");
                }
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        return result;
    }
    [DllImport("kernel32.dll",EntryPoint="GetVolumeNameForVolumeMountPointW",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string path,StringBuilder name,int length);
    private static void PrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if(OperatingSystem.IsWindows())
        {
            var security=new DirectorySecurity();security.SetAccessRuleProtection(true,false);
            foreach(var sid in new[]{WindowsIdentity.GetCurrent().User!,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
                security.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            new DirectoryInfo(path).SetAccessControl(security);
        }
        else File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
    }
}
