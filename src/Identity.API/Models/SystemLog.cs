namespace eShop.Identity.API.Models;

// Legacy Log shape; PersonId uses the current Identity account key.
public sealed class SystemLog
{
    public int Id{get;set;}
    public int LogLevelId{get;set;}
    public string ShortMessage{get;set;}
    public string FullMessage{get;set;}
    public string IpAddress{get;set;}
    public string PersonId{get;set;}
    public string PageUrl{get;set;}
    public string ReferrerUrl{get;set;}
    public DateTime CreatedOnUtc{get;set;}
}
