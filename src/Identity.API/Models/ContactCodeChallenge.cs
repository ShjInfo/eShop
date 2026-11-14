namespace eShop.Identity.API.Models;

public sealed class ContactCodeChallenge
{
    public Guid Id { get; set; }
    public string UserId { get; set; }
    public string SecurityStamp { get; set; }
    public string Purpose { get; set; }
    public string Channel { get; set; }
    public string Destination { get; set; }
    public string CodeHash { get; set; }
    public string VerificationTokenHash { get; set; }
    public DateTime CreatedOnUtc { get; set; }
    public DateTime ExpiresOnUtc { get; set; }
    public DateTime? VerifiedOnUtc { get; set; }
    public DateTime? ConsumedOnUtc { get; set; }
    public bool Delivered { get; set; }
    public int FailedAttempts { get; set; }
}
