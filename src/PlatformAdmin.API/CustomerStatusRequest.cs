namespace eShop.PlatformAdmin.API;

public sealed record CustomerStatusRequest(bool Active,string? Reason=null,bool? ExpectedActive=null,Guid? OperationId=null);
