namespace eShop.Identity.API.Models;

public sealed class CustomerPasswordReset
{
    public string UserId { get; set; }
    public string CodeHash { get; set; }
    public DateTime CreatedOnUtc { get; set; }
    public DateTime ExpiresOnUtc { get; set; }
    public DateTime? ConsumedOnUtc { get; set; }
    public int FailedAttempts { get; set; }
}
