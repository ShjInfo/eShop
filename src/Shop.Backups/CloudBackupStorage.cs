using System.Security.Cryptography;
using System.Text.Json;

namespace eShop.Shop.Backups;

public sealed partial class ShopBackupEngine
{
    public async Task<ShopBackupStatus> ConfigureCloudAsync(BackupTarget target,CloudStorageInput input,CancellationToken ct)
    {
        S3BackupClient.Validate(input);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));ct=timeout.Token;
        await Gate(target).WaitAsync(ct);string? work=null;
        try
        {
            work=store.NewWorkDirectory(target);
            // Probe uses random bytes, never shop data, and only the selected shop's generated object prefix.
            var probe=Path.Combine(work,"probe");await File.WriteAllBytesAsync(probe,RandomNumberGenerator.GetBytes(128),ct);
            var received=Path.Combine(work,"received");var name=".connection-test-"+Guid.NewGuid().ToString("N");var cloud=new S3BackupClient();
            try
            {
                await cloud.SendAsync(input,target.ShopKey,name,HttpMethod.Put,probe,null,ct);
                await cloud.SendAsync(input,target.ShopKey,name,HttpMethod.Get,null,received,ct);
                if(await BackupArchive.HashAsync(probe,ct)!=await BackupArchive.HashAsync(received,ct))throw new IOException("Cloud connection test hash mismatch.");
            }
            finally
            {
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try{await cloud.SendAsync(input,target.ShopKey,name,HttpMethod.Delete,null,null,cleanup.Token);}
                catch(Exception error)when(error is IOException or OperationCanceledException or HttpRequestException){}
            }
            var plaintext=Path.Combine(work,"cloud.json");await File.WriteAllTextAsync(plaintext,JsonSerializer.Serialize(input),ct);
            var protectedConfig=Path.Combine(work,"cloud.esbk");await BackupArchive.ProtectAsync(plaintext,protectedConfig,await store.KeyAsync(target,ct),ct);
            File.Move(protectedConfig,Path.Combine(store.ShopDirectory(target),"cloud.esbk"),true);
            await File.WriteAllTextAsync(Path.Combine(store.ShopDirectory(target),"cloud-label.json"),JsonSerializer.Serialize(input.ServiceName),ct);
            var state=store.Read(target);await store.WriteAsync(target,state with {Policy=state.Policy with {ExternalTargetId="cloud:own"},
                Records=(state.Records??[]).Select(r=>r with {ExternalCopiedAtUtc=null}).ToArray()},ct);
            return Status(target);
        }
        finally{try{if(work is not null)store.RemoveWorkDirectory(target,work);}finally{Gate(target).Release();}}
    }
    private async Task<CloudStorageInput?> CloudAsync(BackupTarget target,string? id,CancellationToken ct)
    {
        if(id=="cloud:platform")return options.PlatformStorageService is {} disclosure&&ValidRecommendation(disclosure)?options.PlatformCloud:null;
        if(id!="cloud:own")return null;
        var config=Path.Combine(store.ShopDirectory(target),"cloud.esbk");if(!File.Exists(config))return null;
        var work=store.NewWorkDirectory(target);
        try
        {
            var plaintext=Path.Combine(work,"cloud.json");await BackupArchive.UnprotectAsync(config,plaintext,await store.KeyAsync(target,ct),ct);
            return JsonSerializer.Deserialize<CloudStorageInput>(await File.ReadAllTextAsync(plaintext,ct))??throw new InvalidDataException();
        }
        finally{store.RemoveWorkDirectory(target,work);}
    }
}
