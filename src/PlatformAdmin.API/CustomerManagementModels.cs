namespace eShop.PlatformAdmin.API;

public sealed record PlatformCustomerSummary(
    int Id,
    Guid PersonGuid,
    string? Username,
    string? Email,
    bool Active,
    bool Deleted,
    bool HasEntities);

public sealed record CustomerDeleteCheck(int Id, Guid PersonGuid, bool IsSystemAccount, bool HasEntities);

public sealed record CustomerDeleteResult(bool Deleted, bool HasEntities, string Message);
