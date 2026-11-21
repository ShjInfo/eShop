using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.Backups;

public sealed record BackupSnapshot(int ShopId,Guid ShopKey,Guid OwnerId,long Products,long Orders,long InventoryRows,long FundsRows,decimal Stock,decimal Funds);
public sealed record BackupManifest(Guid Id,DateTimeOffset CreatedAtUtc,BackupSnapshot Snapshot,Dictionary<string,string> Attachments);

public sealed partial class ShopBackupEngine(BackupStore store,BackupTools tools,ShopBackupOptions options)
{
    private readonly ConcurrentDictionary<Guid,SemaphoreSlim> _locks=new();
    private SemaphoreSlim Gate(BackupTarget target)=>_locks.GetOrAdd(target.ShopKey,_=>new(1,1));
    public ShopBackupStatus Status(BackupTarget target,bool administrator=false)
    {
        var state=store.Read(target);var destinations=store.Destinations(target);
        return new(target.ShopId,target.Name,state.Policy,tools.Ready,state.Policy.ExternalTargetId is not null,
            destinations.Any(d=>d.Id==state.Policy.ExternalTargetId&&d.Available),state.LastAttemptUtc,state.LastSuccessUtc,state.LastVerifiedUtc,state.KeySavedAtUtc,state.Error,
            destinations,(state.Records??[]).OrderByDescending(r=>r.CreatedAtUtc).ToArray(),state.Cases??[],administrator,
            StorageServices:options.StorageServices.Where(ValidRecommendation).ToArray(),FormalSwitchEnabled:options.AllowRecoverySwitch,
            PlatformStorageService:options.PlatformStorageService is {} disclosure&&ValidRecommendation(disclosure)?disclosure:null);
    }
    internal static bool ValidRecommendation(StorageServiceRecommendation item)=>
        !string.IsNullOrWhiteSpace(item.Id)&&!string.IsNullOrWhiteSpace(item.Name)&&
        Uri.TryCreate(item.ServiceUrl,UriKind.Absolute,out var link)&&link.Scheme=="https"&&string.IsNullOrEmpty(link.UserInfo)&&
        !string.IsNullOrWhiteSpace(item.RegionDescription)&&!string.IsNullOrWhiteSpace(item.CostDescription)&&
        !string.IsNullOrWhiteSpace(item.PrivacyDescription)&&!string.IsNullOrWhiteSpace(item.SetupInstructions);
    public async Task<ShopBackupStatus> ConfigureAsync(BackupTarget target,BackupPolicy policy,CancellationToken ct)
    {
        if(policy.IntervalMinutes is <15 or >1440||policy.HourlyRetentionDays is <1 or >90||policy.DailyRetentionDays is <7 or >365
            ||policy.DailyRetentionDays<policy.HourlyRetentionDays)throw new ArgumentException("请检查备份间隔及保留期限。");
        await Gate(target).WaitAsync(ct);
        try
        {
            var state=store.Read(target);
            if(policy.ExternalTargetId is not null&&policy.ExternalTargetId!=state.Policy.ExternalTargetId&&
                !store.Destinations(target).Any(d=>d.Id==policy.ExternalTargetId&&d.Available))
                throw new ArgumentException("外部备份设备不可用，请连接店铺数据库主机上的设备后重试。");
            await store.WriteAsync(target,state with {Policy=policy,Records=state.Policy.ExternalTargetId==policy.ExternalTargetId?state.Records
                :(state.Records??[]).Select(r=>r with {ExternalCopiedAtUtc=null}).ToArray()},ct);
            return Status(target);
        }
        finally{Gate(target).Release();}
    }
    public async Task TickAsync(BackupTarget target,CancellationToken ct)
    {
        var state=store.Read(target);
        if(!state.Policy.Enabled)return;
        if((state.Cases??[]).Any(c=>c.State=="Switching"))return;
        if(state.LastSuccessUtc is null||DateTimeOffset.UtcNow-state.LastSuccessUtc>=TimeSpan.FromMinutes(state.Policy.IntervalMinutes))
        {
            // Failed operations retry at most every five minutes, without stopping the shop runtime.
            if(state.LastAttemptUtc is null||DateTimeOffset.UtcNow-state.LastAttemptUtc>=TimeSpan.FromMinutes(5))await BackupAsync(target,ct);
        }
        else await SynchronizeExternalAsync(target,ct);
    }
    public async Task<ShopBackupStatus> BackupAsync(BackupTarget target,CancellationToken ct)
    {
        await Gate(target).WaitAsync(ct);
        string? work=null;var id=Guid.NewGuid();string? protectedFile=null;
        try
        {
            work=store.NewWorkDirectory(target);
            var storageRoot=Path.GetFullPath(target.StorageDirectory).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            if((Path.GetFullPath(options.Root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar).StartsWith(storageRoot,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("备份目录不能位于待备份附件目录内。");
            var state=store.Read(target);
            await store.WriteAsync(target,state with {LastAttemptUtc=DateTimeOffset.UtcNow},ct);
            await using var db=new NpgsqlConnection(target.ConnectionString);await db.OpenAsync(ct);
            await using var transaction=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
            var snapshot=await ReadSnapshotAsync(db,target,transaction,ct);
            var pgSnapshot=await db.ExecuteScalarAsync<string>(new CommandDefinition("SELECT pg_export_snapshot()",transaction:transaction,cancellationToken:ct));
            var dump=Path.Combine(work,"database.dump");
            await tools.RunAsync(target,"pg_dump",["-Fc","--no-owner","--no-privileges","--snapshot="+pgSnapshot],null,dump,ct);
            var attachments=new Dictionary<string,string>(StringComparer.Ordinal);
            var zip=Path.Combine(work,"payload.zip");
            using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(dump,"database.dump",CompressionLevel.NoCompression);
                if(Directory.Exists(target.StorageDirectory))
                    foreach(var file in SafeFiles(target.StorageDirectory))
                    {
                        ct.ThrowIfCancellationRequested();
                        var relative=Path.GetRelativePath(target.StorageDirectory,file).Replace('\\','/');
                        var before=await BackupArchive.HashAsync(file,ct);
                        var entry=archive.CreateEntry("storage/"+relative,CompressionLevel.Fastest);
                        await using(var input=File.OpenRead(file))await using(var output=entry.Open())await input.CopyToAsync(output,ct);
                        if(before!=await BackupArchive.HashAsync(file,ct))throw new IOException("Attachment changed during backup; retry required.");
                        attachments[relative]=before;
                    }
                await using var manifest=archive.CreateEntry("manifest.json").Open();
                await JsonSerializer.SerializeAsync(manifest,new BackupManifest(id,DateTimeOffset.UtcNow,snapshot,attachments),cancellationToken:ct);
            }
            await transaction.CommitAsync(ct);
            protectedFile=store.Archive(target,id);
            await BackupArchive.ProtectAsync(zip,protectedFile,await store.KeyAsync(target,ct),ct);
            var now=DateTimeOffset.UtcNow;
            var records=(state.Records??[]).Append(new BackupRecord(id,now,new FileInfo(protectedFile).Length,await BackupArchive.HashAsync(protectedFile,ct),
                !(state.Records??[]).Any(r=>r.Daily&&r.CreatedAtUtc.UtcDateTime.Date==now.UtcDateTime.Date))).ToArray();
            await store.WriteAsync(target,state with {Records=records,LastAttemptUtc=now,LastSuccessUtc=now,Error=null},ct);
            protectedFile=null;
            if(state.LastVerifiedUtc is null||now-state.LastVerifiedUtc>=TimeSpan.FromDays(1))await VerifyLockedAsync(target,id,ct);
            await SynchronizeExternalLockedAsync(target,ct);
            await PruneAsync(target,ct);
            return Status(target);
        }
        catch
        {
            var state=store.Read(target);
            await store.WriteAsync(target,state with {Error="备份或验证未完成，请检查数据库、工具、磁盘空间和外部设备。已有成功备份保留。"},CancellationToken.None);
            if(protectedFile is not null&&File.Exists(protectedFile))File.Delete(protectedFile);
            throw;
        }
        finally{try{if(work is not null)store.RemoveWorkDirectory(target,work);}finally{Gate(target).Release();}}
    }
    public async Task<ShopBackupStatus> VerifyAsync(BackupTarget target,Guid id,CancellationToken ct)
    {
        await Gate(target).WaitAsync(ct);
        try{await VerifyLockedAsync(target,id,ct);return Status(target);}
        finally{Gate(target).Release();}
    }
    private async Task<string?> VerifyLockedAsync(BackupTarget target,Guid id,CancellationToken ct,Guid? retainForCase=null)
    {
        var state=store.Read(target);var record=(state.Records??[]).SingleOrDefault(r=>r.Id==id)??throw new ArgumentException("备份不存在。");
        var work=store.NewWorkDirectory(target);var scratch="eshop_restore_"+(retainForCase??Guid.NewGuid()).ToString("N");
        var admin=MaintenanceConnection(target);
        var role="eshop_verify_"+Guid.NewGuid().ToString("N");var rolePassword=Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        await using var control=new NpgsqlConnection(admin.ConnectionString);var created=false;var roleCreated=false;
        try
        {
            var archive=store.Archive(target,id);
            if(await BackupArchive.HashAsync(archive,ct)!=record.Sha256)throw new InvalidDataException("Backup hash mismatch.");
            var zip=Path.Combine(work,"payload.zip");await BackupArchive.UnprotectAsync(archive,zip,await store.KeyAsync(target,ct),ct);
            var payload=Path.Combine(work,"payload");ZipFile.ExtractToDirectory(zip,payload);
            var manifest=JsonSerializer.Deserialize<BackupManifest>(await File.ReadAllTextAsync(Path.Combine(payload,"manifest.json"),ct))??throw new InvalidDataException();
            if(manifest.Id!=id||manifest.Snapshot.ShopId!=target.ShopId||manifest.Snapshot.ShopKey!=target.ShopKey||manifest.Snapshot.OwnerId!=target.OwnerId)throw new InvalidDataException("Backup belongs to another shop or owner.");
            foreach(var attachment in manifest.Attachments)
            {
                var path=Path.GetFullPath(Path.Combine(payload,"storage",attachment.Key));
                if(!path.StartsWith(Path.GetFullPath(Path.Combine(payload,"storage"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                    ||await BackupArchive.HashAsync(path,ct)!=attachment.Value)throw new InvalidDataException("Attachment validation failed.");
            }
            await control.OpenAsync(ct);
            await control.ExecuteAsync(new CommandDefinition($"CREATE ROLE {Quote(role)} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{rolePassword}'",cancellationToken:ct));roleCreated=true;
            await control.ExecuteAsync(new CommandDefinition($"CREATE DATABASE \"{scratch}\" OWNER {Quote(role)} TEMPLATE template0",cancellationToken:ct));created=true;
            var restoreTarget=target with {ConnectionString=new NpgsqlConnectionStringBuilder(target.ConnectionString){Database=scratch,Username=role,Password=rolePassword,Pooling=false}.ConnectionString};
            await tools.RunAsync(restoreTarget,"pg_restore",["--exit-on-error","--no-owner","--no-privileges"],Path.Combine(payload,"database.dump"),null,ct);
            await using(var restored=new NpgsqlConnection(restoreTarget.ConnectionString))
            {
                await restored.OpenAsync(ct);var actual=await ReadSnapshotAsync(restored,target,null,ct);
                if(actual!=manifest.Snapshot)throw new InvalidDataException("Restored database does not match the backup snapshot.");
            }
            var now=DateTimeOffset.UtcNow;
            await store.WriteAsync(target,state with {LastVerifiedUtc=now,Error=null,Records=(state.Records??[]).Select(r=>r.Id==id?r with {VerifiedAtUtc=now,VerificationError=null}:r).ToArray()},ct);
            if(retainForCase is {} caseId)
            {
                var storage=Path.Combine(payload,"storage");Directory.CreateDirectory(storage);
                var candidate=Path.Combine(store.ShopDirectory(target),"candidate-"+caseId.ToString("N"));
                if(Directory.Exists(candidate))throw new InvalidOperationException("已有候选恢复目录，需平台核查后重试。");
                Directory.Move(storage,candidate);
                // Transfer only after a restore and queries under a non-superuser sandbox role have passed.
                await using(var promoted=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(admin.ConnectionString){Database=scratch}.ConnectionString))
                {
                    await promoted.OpenAsync(ct);
                    await promoted.ExecuteAsync(new CommandDefinition($"REASSIGN OWNED BY {Quote(role)} TO {Quote(new NpgsqlConnectionStringBuilder(target.ConnectionString).Username!)}",cancellationToken:ct));
                }
                await control.ExecuteAsync(new CommandDefinition($"ALTER DATABASE {Quote(scratch)} OWNER TO {Quote(new NpgsqlConnectionStringBuilder(target.ConnectionString).Username!)}",cancellationToken:ct));
                await control.ExecuteAsync(new CommandDefinition($"DROP ROLE {Quote(role)}",cancellationToken:ct));roleCreated=false;
                // No business client may connect to the candidate before the reviewed switch.
                await control.ExecuteAsync(new CommandDefinition($"ALTER DATABASE \"{scratch}\" ALLOW_CONNECTIONS false",cancellationToken:ct));
                created=false;return scratch;
            }
            return null;
        }
        catch
        {
            await store.WriteAsync(target,state with {Error="隔离恢复验证失败，未修改正在营业的数据库。",Records=(state.Records??[]).Select(r=>r.Id==id?r with {VerificationError="未通过隔离恢复验证"}:r).ToArray()},CancellationToken.None);throw;
        }
        finally
        {
            if(created)
            {
                if(!scratch.StartsWith("eshop_restore_",StringComparison.Ordinal)||scratch.Length!=46)throw new InvalidOperationException();
                await control.ExecuteAsync(new CommandDefinition($"DROP DATABASE \"{scratch}\" WITH (FORCE)",commandTimeout:120,cancellationToken:CancellationToken.None));
            }
            if(roleCreated)await control.ExecuteAsync(new CommandDefinition($"DROP ROLE {Quote(role)}",cancellationToken:CancellationToken.None));
            store.RemoveWorkDirectory(target,work);
        }
    }
    private NpgsqlConnectionStringBuilder MaintenanceConnection(BackupTarget target)
    {
        var source=new NpgsqlConnectionStringBuilder(target.ConnectionString);
        var admin=new NpgsqlConnectionStringBuilder(options.MaintenanceConnectionString??target.ConnectionString){Database="postgres",Pooling=false};
        if(admin.Host!=source.Host||admin.Port!=source.Port)throw new InvalidOperationException("恢复管理连接必须属于当前店铺的数据库实例。");
        return admin;
    }
    private static async Task<BackupSnapshot> ReadSnapshotAsync(NpgsqlConnection db,BackupTarget target,NpgsqlTransaction? tx,CancellationToken ct)
    {
        var result=await db.QuerySingleAsync<BackupSnapshot>(new CommandDefinition("""
            SELECT GlobalShopId AS ShopId,ShopInstanceKey AS ShopKey,OwnerGlobalPersonId AS OwnerId,
                (SELECT count(*) FROM dbo.Product) AS Products,(SELECT count(*) FROM dbo.ShopOrder) AS Orders,
                (SELECT count(*) FROM dbo.InventoryLedger) AS InventoryRows,(SELECT count(*) FROM dbo.FundTransaction) AS FundsRows,
                (SELECT COALESCE(sum(StockQuantity),0) FROM dbo.Product) AS Stock,
                (SELECT COALESCE(sum(CASE Direction WHEN 1 THEN Amount ELSE -Amount END),0) FROM dbo.FundTransaction) AS Funds
            FROM dbo.ShopInstance WHERE Id=1
            """,transaction:tx,cancellationToken:ct));
        if(result.ShopId!=target.ShopId||result.ShopKey!=target.ShopKey||result.OwnerId!=target.OwnerId)throw new InvalidDataException("Shop identity mismatch.");
        return result;
    }
    private static IEnumerable<string> SafeFiles(string root)
    {
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked storage directories are not supported.");
        foreach(var item in Directory.EnumerateFileSystemEntries(root))
        {
            var attributes=File.GetAttributes(item);
            if((attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked storage entries are not supported.");
            if((attributes&FileAttributes.Directory)!=0){foreach(var child in SafeFiles(item))yield return child;}else yield return item;
        }
    }
    public async Task SynchronizeExternalAsync(BackupTarget target,CancellationToken ct)
    {await Gate(target).WaitAsync(ct);try{await SynchronizeExternalLockedAsync(target,ct);}finally{Gate(target).Release();}}
    private async Task SynchronizeExternalLockedAsync(BackupTarget target,CancellationToken ct)
    {
        var state=store.Read(target);
        var cloud=await CloudAsync(target,state.Policy.ExternalTargetId,ct);
        if(cloud is not null)
        {
            var client=new S3BackupClient();
            foreach(var record in (state.Records??[]).Where(r=>r.ExternalCopiedAtUtc is null).OrderByDescending(r=>r.CreatedAtUtc))
            {
                var work=store.NewWorkDirectory(target);
                try
                {
                    var name=record.Id.ToString("N")+".esbk";var received=Path.Combine(work,"cloud-copy.esbk");
                    await client.SendAsync(cloud,target.ShopKey,name,HttpMethod.Put,store.Archive(target,record.Id),null,ct);
                    await client.SendAsync(cloud,target.ShopKey,name,HttpMethod.Get,null,received,ct);
                    if(await BackupArchive.HashAsync(received,ct)!=record.Sha256)throw new IOException("Cloud backup verification failed.");
                    state=state with {Records=(state.Records??[]).Select(r=>r.Id==record.Id?r with {ExternalCopiedAtUtc=DateTimeOffset.UtcNow}:r).ToArray()};
                    await store.WriteAsync(target,state,ct);
                }
                finally{store.RemoveWorkDirectory(target,work);}
            }
            return;
        }
        var directory=store.ExternalDirectory(target,state.Policy.ExternalTargetId);if(directory is null)return;
        Directory.CreateDirectory(directory);
        foreach(var record in (state.Records??[]).OrderByDescending(r=>r.CreatedAtUtc))
        {
            var targetFile=Path.Combine(directory,record.Id.ToString("N")+".esbk");
            if(record.ExternalCopiedAtUtc is not null&&File.Exists(targetFile)&&await BackupArchive.HashAsync(targetFile,ct)==record.Sha256)continue;
            var temp=targetFile+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.Copy(store.Archive(target,record.Id),temp,false);
                if(await BackupArchive.HashAsync(temp,ct)!=record.Sha256)throw new IOException("External copy verification failed.");
                File.Move(temp,targetFile,true);
                state=state with {Records=(state.Records??[]).Select(r=>r.Id==record.Id?r with {ExternalCopiedAtUtc=DateTimeOffset.UtcNow}:r).ToArray()};
                await store.WriteAsync(target,state,ct);
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
    }
    private async Task PruneAsync(BackupTarget target,CancellationToken ct)
    {
        var state=store.Read(target);var records=state.Records??[];
        var keep=records.Where(r=>r.CreatedAtUtc>=DateTimeOffset.UtcNow.AddDays(-(r.Daily?state.Policy.DailyRetentionDays:state.Policy.HourlyRetentionDays))||r.Id==records.OrderByDescending(x=>x.CreatedAtUtc).First().Id
            ||(state.Cases??[]).Any(c=>c.BackupId==r.Id&&c.State is not ("Completed" or "Rejected" or "Cancelled"))).ToArray();
        foreach(var record in records.Except(keep))File.Delete(store.Archive(target,record.Id));
        await store.WriteAsync(target,state with {Records=keep},ct);
        // External copies are not automatically deleted; removable media may be the owner's last surviving copy.
    }
    public async Task<RecoveryKeyExport> ExportKeyAsync(BackupTarget target,CancellationToken ct)
    {
        await Gate(target).WaitAsync(ct);
        try{return new(Convert.ToBase64String(await store.KeyAsync(target,ct)),"这是本店备份恢复密钥。请另存到与店铺主机、备份U盘分开的安全位置；平台运行备份服务也持有此密钥，不属于平台不可解密的零知识备份。");}
        finally{Gate(target).Release();}
    }
    public async Task RecordFailureAsync(BackupTarget target,CancellationToken ct)
    {
        await Gate(target).WaitAsync(ct);
        try{await store.WriteAsync(target,store.Read(target) with {Error="后台备份／恢复任务未完成，请刷新状态并联系平台核查。已有归档保留，不能据此认定已恢复营业。"},ct);}
        finally{Gate(target).Release();}
    }
    public async Task MarkKeySavedAsync(BackupTarget target,CancellationToken ct)
    {await Gate(target).WaitAsync(ct);try{await store.WriteAsync(target,store.Read(target) with {KeySavedAtUtc=DateTimeOffset.UtcNow},ct);}finally{Gate(target).Release();}}
}
