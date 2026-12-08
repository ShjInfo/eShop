namespace eShop.Shop.Backups;

public sealed record BackupPolicy(bool Enabled=true,int IntervalMinutes=60,int HourlyRetentionDays=7,int DailyRetentionDays=30,string? ExternalTargetId=null);
public sealed record BackupDestination(string Id,string Name,bool Available,long? FreeBytes);
public sealed record BackupRecord(Guid Id,DateTimeOffset CreatedAtUtc,long Bytes,string Sha256,bool Daily,
    DateTimeOffset? VerifiedAtUtc=null,DateTimeOffset? ExternalCopiedAtUtc=null,string? VerificationError=null);
public sealed record ShopBackupStatus(int ShopId,string ShopName,BackupPolicy Policy,bool ToolsReady,
    bool ExternalConfigured,bool ExternalAvailable,DateTimeOffset? LastAttemptUtc,DateTimeOffset? LastSuccessUtc,
    DateTimeOffset? LastVerifiedUtc,DateTimeOffset? KeySavedAtUtc,string? Error,
    IReadOnlyList<BackupDestination> Destinations,IReadOnlyList<BackupRecord> Backups,IReadOnlyList<RecoveryCase> Cases,bool IsPlatformAdministrator=false,bool IsBusy=false,string? ActiveOperation=null,
    IReadOnlyList<StorageServiceRecommendation>? StorageServices=null,bool FormalSwitchEnabled=false,StorageServiceRecommendation? PlatformStorageService=null);
public sealed record RecoveryCase(Guid Id,int ShopId,Guid ShopKey,Guid OwnerId,string Kind,Guid? BackupId,
    string Reason,string State,long Revision,DateTimeOffset CreatedAtUtc,DateTimeOffset UpdatedAtUtc,
    string? PlatformNote=null,Guid? ReviewerId=null,DateTimeOffset? OwnerConfirmedAtUtc=null,string? ResultReference=null);
public sealed record RecoverySubmission(Guid RequestId,string Kind,Guid? BackupId,string Reason);
public sealed record RecoveryDecision(long Revision,string Action,string Note);
public sealed record RecoveryKeyExport(string Key,string Instructions);
public sealed record CloudStorageInput(string ServiceName,string Endpoint,string Region,string Bucket,string Prefix,string AccessKey,string SecretKey,string? SessionToken=null);
// Public catalog entries contain guidance only. Credentials never belong in this catalog.
public sealed record StorageServiceRecommendation(string Id,string Name,string ServiceUrl,string RegionDescription,
    string CostDescription,string PrivacyDescription,string SetupInstructions,string? Endpoint=null,string? Region=null);
