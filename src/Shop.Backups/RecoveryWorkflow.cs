using Dapper;
using Npgsql;

namespace eShop.Shop.Backups;

public sealed partial class ShopBackupEngine
{
    public bool RecoveryReadOnly(BackupTarget target)=>(store.Read(target).Cases??[]).Any(c=>c.State is "Switching" or "RestoredPendingReconciliation" or "ResultReview");
    public async Task<RecoveryCase> SubmitAsync(BackupTarget target,Guid actor,RecoverySubmission input,CancellationToken ct)
    {
        if(actor!=target.OwnerId)throw new UnauthorizedAccessException();
        if(input.RequestId==Guid.Empty||input.Kind is not ("Restore" or "Adjustment")||string.IsNullOrWhiteSpace(input.Reason)||input.Reason.Length>1000)throw new ArgumentException("请选择恢复或调整并填写原因，最多1000字。");
        if(input.Kind=="Adjustment")input=input with {BackupId=null};
        await Gate(target).WaitAsync(ct);
        try
        {
            var state=store.Read(target);var cases=state.Cases??[];
            if(cases.SingleOrDefault(c=>c.Id==input.RequestId) is {} existing)
                return existing.OwnerId==actor&&existing.Kind==input.Kind&&existing.BackupId==input.BackupId&&existing.Reason==input.Reason.Trim()?existing:throw new InvalidOperationException("申请编号已用于其他内容。");
            if(cases.Any(c=>c.State is not ("Completed" or "Rejected" or "Cancelled")))throw new InvalidOperationException("本店已有未结束的恢复或调整申请，请先处理。");
            if(input.Kind=="Restore"&&!(state.Records??[]).Any(r=>r.Id==input.BackupId&&r.VerifiedAtUtc is not null&&r.VerificationError is null))throw new InvalidOperationException("恢复申请须选择已通过隔离验证的备份。");
            var now=DateTimeOffset.UtcNow;
            var result=new RecoveryCase(input.RequestId,target.ShopId,target.ShopKey,actor,input.Kind,input.Kind=="Restore"?input.BackupId:null,input.Reason.Trim(),"Submitted",1,now,now);
            await store.WriteAsync(target,state with {Cases=cases.Append(result).ToArray()},ct);return result;
        }
        finally{Gate(target).Release();}
    }
    public async Task<RecoveryCase> DecideAsync(BackupTarget target,Guid actor,bool platform,Guid id,RecoveryDecision decision,CancellationToken ct)
    {
        await Gate(target).WaitAsync(ct);
        try
        {
            var state=store.Read(target);var item=(state.Cases??[]).SingleOrDefault(c=>c.Id==id)??throw new ArgumentException("申请不存在。");
            if(item.ShopKey!=target.ShopKey||item.OwnerId!=target.OwnerId)throw new InvalidOperationException("店铺或店主已变更，原申请不可继续。");
            if(decision.Revision!=item.Revision)throw new InvalidOperationException("申请状态已变更，请刷新。");
            if(platform&&actor==item.OwnerId&&decision.Action is "approve" or "reject" or "complete")
                throw new UnauthorizedAccessException("店主不能审核自己的申请。");
            if(string.IsNullOrWhiteSpace(decision.Note)||decision.Note.Length>1000)throw new ArgumentException("请填写本次处理依据，最多1000字。");
            var owner=actor==target.OwnerId;string next;
            switch(decision.Action)
            {
                case "approve" when platform&&item.State=="Submitted":next="Approved";break;
                case "reject" when platform&&item.State=="Submitted":next="Rejected";break;
                case "cancel" when owner&&item.State is "Submitted" or "Approved":next="Cancelled";break;
                case "confirm" when owner&&item.State=="Approved":
                    next=item.Kind=="Restore"?"OwnerConfirmed":"AdjustmentInProgress";break;
                case "submit-result" when owner&&item.State is "RestoredPendingReconciliation" or "AdjustmentInProgress":
                    next="ResultReview";break;
                case "complete" when platform&&item.State=="ResultReview":
                    // Only the reviewed recovery workflow can reopen a restored database for writes.
                    if(item.Kind=="Restore")
                    {
                        await using var db=new NpgsqlConnection(target.ConnectionString);await db.OpenAsync(ct);
                        await ReadSnapshotAsync(db,target,null,ct);
                        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.ShopInstance SET WriteMode=0 WHERE Id=1",cancellationToken:ct));
                    }
                    next="Completed";break;
                default:throw new UnauthorizedAccessException("当前角色或状态不允许此操作。");
            }
            var changed=item with {State=next,Revision=item.Revision+1,UpdatedAtUtc=DateTimeOffset.UtcNow,
                PlatformNote=platform?decision.Note.Trim():item.PlatformNote,ReviewerId=platform?actor:item.ReviewerId,
                OwnerConfirmedAtUtc=decision.Action=="confirm"?DateTimeOffset.UtcNow:item.OwnerConfirmedAtUtc,
                ResultReference=decision.Action=="submit-result"?decision.Note.Trim():item.ResultReference};
            await store.WriteAsync(target,state with {Cases=(state.Cases??[]).Select(c=>c.Id==id?changed:c).ToArray()},ct);
            await AuditAsync(target,actor,id,decision.Action,changed.Revision,decision.Note,ct);return changed;
        }
        finally{Gate(target).Release();}
    }
    public async Task<RecoveryCase> PrepareRecoveryAsync(BackupTarget target,Guid actor,bool platform,Guid id,long revision,CancellationToken ct)
    {
        if(!platform)throw new UnauthorizedAccessException();
        await Gate(target).WaitAsync(ct);
        try
        {
            var state=store.Read(target);var item=(state.Cases??[]).Single(c=>c.Id==id);
            if(item.Revision!=revision||item.State!="OwnerConfirmed"||item.Kind!="Restore"||item.OwnerId!=target.OwnerId)throw new InvalidOperationException("需要平台同意及当前店主确认后才能准备恢复。");
            await VerifyLockedAsync(target,item.BackupId!.Value,ct,id);
            state=store.Read(target);
            var changed=item with {State="ReadyForSwitch",Revision=item.Revision+1,UpdatedAtUtc=DateTimeOffset.UtcNow};
            await store.WriteAsync(target,state with {Cases=(state.Cases??[]).Select(c=>c.Id==id?changed:c).ToArray()},ct);
            await AuditAsync(target,actor,id,"PrepareCandidate",changed.Revision,"隔离候选恢复已验证，尚未切换营业库。",ct);
            return changed;
        }
        finally{Gate(target).Release();}
    }
    public async Task<RecoveryCase> ExecuteRecoveryAsync(BackupTarget target,Guid actor,bool platform,Guid id,long revision,CancellationToken ct)
    {
        if(!platform)throw new UnauthorizedAccessException();
        if(!options.AllowRecoverySwitch)throw new InvalidOperationException("此环境未开放正式恢复切换。备份、验证和申请仍可使用。");
        // Validate trusted control configuration before taking the shop semaphore.
        var maintenance=MaintenanceConnection(target);
        await Gate(target).WaitAsync(ct);
        BackupState? state=null;RecoveryCase? item=null;var started=false;
        var source=new NpgsqlConnectionStringBuilder(target.ConnectionString);var database=source.Database!;
        var candidate="eshop_restore_"+id.ToString("N");var quarantine="eshop_quarantine_"+id.ToString("N");
        var candidateStorage=Path.Combine(store.ShopDirectory(target),"candidate-"+id.ToString("N"));
        var oldStorage=target.StorageDirectory+".quarantine-"+id.ToString("N");
        bool originalRenamed=false,candidateRenamed=false,storageRenamed=false,newStorage=false;
        await using var admin=new NpgsqlConnection(maintenance.ConnectionString);
        try
        {
            state=store.Read(target);item=(state.Cases??[]).Single(c=>c.Id==id);
            if(item.State!="ReadyForSwitch"||item.Kind!="Restore"||item.Revision!=revision||item.OwnerId!=target.OwnerId||item.ShopKey!=target.ShopKey||item.OwnerConfirmedAtUtc is null)throw new InvalidOperationException("恢复申请或店主确认已失效。");
            if(!Directory.Exists(candidateStorage)||Directory.Exists(oldStorage))throw new InvalidOperationException("候选或隔离目录状态不匹配。");
            await store.WriteAsync(target,state with {Cases=(state.Cases??[]).Select(c=>c.Id==id?c with {State="Switching"}:c).ToArray()},ct);
            started=true;
            await admin.OpenAsync(ct);
            var exists=await admin.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM pg_database WHERE datname=@name)",new{name=quarantine},cancellationToken:ct));
            if(exists)throw new InvalidOperationException("隔离数据库已存在，请平台核查。");
            await admin.ExecuteAsync(new CommandDefinition($"ALTER DATABASE {Quote(database)} ALLOW_CONNECTIONS false",cancellationToken:ct));
            await admin.ExecuteAsync(new CommandDefinition("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname=@database AND pid<>pg_backend_pid()",new{database},cancellationToken:ct));
            await admin.ExecuteAsync(new CommandDefinition($"ALTER DATABASE {Quote(database)} RENAME TO {Quote(quarantine)}",cancellationToken:ct));originalRenamed=true;
            await admin.ExecuteAsync(new CommandDefinition($"ALTER DATABASE {Quote(candidate)} RENAME TO {Quote(database)}",cancellationToken:ct));candidateRenamed=true;
            if(Directory.Exists(target.StorageDirectory)){Directory.Move(target.StorageDirectory,oldStorage);storageRenamed=true;}
            Directory.Move(candidateStorage,target.StorageDirectory);newStorage=true;
            await admin.ExecuteAsync(new CommandDefinition($"ALTER DATABASE {Quote(database)} ALLOW_CONNECTIONS true",cancellationToken:ct));
            await using(var db=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(source.ConnectionString){Pooling=false}.ConnectionString))
            {
                await db.OpenAsync(ct);await ReadSnapshotAsync(db,target,null,ct);
                await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.ShopInstance SET WriteMode=2 WHERE Id=1",cancellationToken:ct));
            }
            var changed=item with {State="RestoredPendingReconciliation",Revision=item.Revision+1,UpdatedAtUtc=DateTimeOffset.UtcNow};
            await store.WriteAsync(target,state with {Cases=(state.Cases??[]).Select(c=>c.Id==id?changed:c).ToArray()},ct);
            await AuditAsync(target,actor,id,"SwitchRecovery",changed.Revision,"原数据库及附件已隔离保留；恢复库待店主核对及平台复核后恢复营业。",ct);return changed;
        }
        catch
        {
            if(!started||state is null)throw;
            try
            {
                if(admin.State!=System.Data.ConnectionState.Open)await admin.OpenAsync(CancellationToken.None);
                if(candidateRenamed)
                {
                    await admin.ExecuteAsync($"ALTER DATABASE {Quote(database)} ALLOW_CONNECTIONS false");
                    await admin.ExecuteAsync("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname=@database AND pid<>pg_backend_pid()",new{database});
                    await admin.ExecuteAsync($"ALTER DATABASE {Quote(database)} RENAME TO {Quote(candidate)}");
                }
                if(originalRenamed)await admin.ExecuteAsync($"ALTER DATABASE {Quote(quarantine)} RENAME TO {Quote(database)}");
                await admin.ExecuteAsync($"ALTER DATABASE {Quote(database)} ALLOW_CONNECTIONS true");
                if(newStorage)Directory.Move(target.StorageDirectory,candidateStorage);
                if(storageRenamed)Directory.Move(oldStorage,target.StorageDirectory);
                await store.WriteAsync(target,state with {Error="恢复切换失败，已尝试回退到原库；请平台核查后重试。"},CancellationToken.None);
            }
            catch
            {
                // Keep the persistent Switching gate closed when rollback cannot be proven complete.
                await store.WriteAsync(target,store.Read(target) with {Error="恢复切换及回退未完成，营业写入保持关闭，请平台立即检查。"},CancellationToken.None);
            }
            throw;
        }
        finally{Gate(target).Release();}
    }
    private static string Quote(string name)=>"\""+name.Replace("\"","\"\"")+"\"";
    private Task AuditAsync(BackupTarget target,Guid actor,Guid id,string action,long revision,string note,CancellationToken ct)=>
        File.AppendAllTextAsync(Path.Combine(store.ShopDirectory(target),"recovery-audit.jsonl"),
            System.Text.Json.JsonSerializer.Serialize(new{AtUtc=DateTimeOffset.UtcNow,target.ShopId,target.ShopKey,Actor=actor,Case=id,Action=action,Revision=revision,Note=note})+Environment.NewLine,ct);
}
