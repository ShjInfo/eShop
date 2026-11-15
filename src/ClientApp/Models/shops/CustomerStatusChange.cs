namespace eShop.ClientApp.Models.Shops;

public sealed record CustomerStatusChange(bool Active,string Reason,bool ExpectedActive,Guid OperationId);
public sealed record CustomerStatusResult(string UserId,bool Active,bool LockoutEnabled,DateTimeOffset? LockoutEnd,
    int AccessFailedCount,int? ActivityLogId,string Message);
