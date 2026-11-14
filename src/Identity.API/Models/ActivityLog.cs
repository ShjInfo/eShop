namespace eShop.Identity.API.Models;

public sealed class ActivityLog
{
    public int Id { get; set; }
    public int ActivityLogTypeId { get; set; }
    // Legacy PersonId identifies the operator; PostgreSQL Identity uses a string account key.
    public string PersonId { get; set; }
    public string Comment { get; set; }
    public DateTime CreatedOnUtc { get; set; }
    public Guid OperationId { get; set; }
    public string UserId { get; set; }
    public string UserName { get; set; }
    public Guid? PersonGuid { get; set; }
    public string ActorName { get; set; }
    public bool? OldActive { get; set; }
    public bool? NewActive { get; set; }
    public string Reason { get; set; }
}

public sealed class ActivityLogType
{
    public const string CustomerStatusKeyword="Customer.StatusChanged";
    public const string CustomerPasswordResetKeyword="Customer.PasswordReset";
    public int Id { get; set; }
    public string SystemKeyword { get; set; }
    public string Name { get; set; }
    public bool Enabled { get; set; }
}
