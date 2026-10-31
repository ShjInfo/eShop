namespace eShop.Identity.API.Models;

public sealed class ClientLog
{
    public long Id { get; set; }
    public int LogLevelId { get; set; }
    public string ShortMessage { get; set; }
    public string FullMessage { get; set; }
    public string PersonId { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
}
