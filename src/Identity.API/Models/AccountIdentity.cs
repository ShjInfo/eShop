namespace eShop.Identity.API.Models;

public sealed class AccountPersonBinding
{
    public string UserId { get; set; }
    public Guid PersonGuid { get; set; }
}

public sealed class AccountRolePermission
{
    public string RoleId { get; set; }
    public string Scope { get; set; }
}

public sealed class AccountSession
{
    public string ServerSessionKey { get; set; }
    public Guid Id { get; set; }
    public string UserId { get; set; }
    public string MachineId { get; set; }
    public string SecurityStamp { get; set; }
    public DateTime CreatedOnUtc { get; set; }
    public DateTime ExpiresOnUtc { get; set; }
    public DateTime? RevokedOnUtc { get; set; }
}

public sealed class ApiValidationCredential
{
    public string Name { get; set; }
    public string SecretHash { get; set; }
    public bool Active { get; set; }
}

public sealed class AccountRefreshCredential
{
    public string Hash { get; set; }
    public Guid SessionId { get; set; }
    public DateTime? ConsumedOnUtc { get; set; }
}

public sealed class AccountSecurityEvent
{
    public Guid Id { get; set; }=Guid.NewGuid();
    public DateTime OccurredOnUtc { get; set; }=DateTime.UtcNow;
    public string UserId { get; set; }
    public string ActorUserId { get; set; }
    public Guid? SessionId { get; set; }
    public Guid? PersonGuid { get; set; }
    public string Kind { get; set; }
    public bool Allowed { get; set; }
    public string Details { get; set; }
    public string ObservedDevice { get; set; }
}
