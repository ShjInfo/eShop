namespace eShop.Accounts;

public sealed record AccountDeviceSession(string SessionId,string DeviceName,string Platform,
    DateTimeOffset CreatedAt,DateTimeOffset LastSeenAt,DateTimeOffset? ExpiresAt,bool IsCurrent);
public sealed record AccountDeviceMetadata(string DeviceName,string Platform);
public sealed record AccountRevokeDeviceRequest(string SessionId);
