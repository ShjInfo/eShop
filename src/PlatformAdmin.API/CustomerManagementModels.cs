namespace eShop.PlatformAdmin.API;

public sealed record CustomerDeleteCheck(int Id, Guid PersonGuid, bool IsSystemAccount, bool HasEntities);

public sealed record CustomerDeleteResult(bool Deleted, bool HasEntities, string Message);
