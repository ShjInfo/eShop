namespace eShop.Identity.API.Models;

public sealed class UsernameHistory
{
    public long Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public DateTime ChangedAt { get; set; }
}
