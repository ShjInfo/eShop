#nullable enable
using System.Security.Claims;
using System.Security.Cryptography;

namespace eShop.Identity.API.Services;

// Ephemeral identity presentation, not a payment token. Restart invalidates codes, never financial records.
public static class PlatformMemberTickets
{
    public sealed record Notice(int ShopId,Guid CheckoutKey,DateTimeOffset ExpiresOnUtc);
    public sealed record State(string Code,DateTimeOffset ExpiresOnUtc,Notice[] Checkouts);
    public sealed record Ticket(string Code,Guid Person,ClaimsPrincipal Principal,DateTimeOffset ExpiresOnUtc);
    private static readonly object Gate=new();
    private static readonly Dictionary<Guid,Ticket> Tickets=[];
    private static readonly Dictionary<Guid,List<Notice>> Notices=[];
    public static State Issue(Guid person,ClaimsPrincipal principal,DateTimeOffset now)
    {
        lock(Gate)
        {
            Prune(now);
            if(!Tickets.TryGetValue(person,out var existing)||existing.ExpiresOnUtc<=now||
                new[]{"security_stamp",AccountPermissions.SessionClaim,"sid"}.Any(key=>existing.Principal.FindFirst(key)?.Value!=principal.FindFirst(key)?.Value))
                Tickets[person]=new("P-"+Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),person,new ClaimsPrincipal(principal.Identities.Select(x=>new ClaimsIdentity(x))),now.AddMinutes(5));
            return Read(person,now);
        }
    }
    public static State Read(Guid person,DateTimeOffset now)
    {
        lock(Gate)
        {
            Prune(now);
            Tickets.TryGetValue(person,out var ticket);
            return new(ticket?.Code??"",ticket?.ExpiresOnUtc??now,Notices.GetValueOrDefault(person)?.ToArray()??[]);
        }
    }
    public static Ticket? Resolve(string code,DateTimeOffset now)
    {
        if(code is null||code.Length!=34||!code.StartsWith("P-",StringComparison.Ordinal)||code.AsSpan(2).IndexOfAnyExcept("0123456789ABCDEF")>=0)return null;
        lock(Gate){Prune(now);return Tickets.Values.FirstOrDefault(x=>x.Code==code&&x.ExpiresOnUtc>now);}
    }
    public static bool Notify(string code,int shop,Guid checkout,DateTimeOffset expires,DateTimeOffset now)
    {
        if(shop<=0||checkout==Guid.Empty||expires<=now||expires>now.AddMinutes(11))return false;
        lock(Gate)
        {
            var ticket=Resolve(code,now);if(ticket is null)return false;
            if(!Notices.TryGetValue(ticket.Person,out var rows))Notices[ticket.Person]=rows=[];
            rows.RemoveAll(x=>x.CheckoutKey==checkout&&x.ShopId==shop);rows.Insert(0,new(shop,checkout,expires));
            if(rows.Count>10)rows.RemoveRange(10,rows.Count-10);return true;
        }
    }
    private static void Prune(DateTimeOffset now)
    {
        foreach(var key in Tickets.Where(x=>x.Value.ExpiresOnUtc<=now).Select(x=>x.Key).ToArray())Tickets.Remove(key);
        foreach(var key in Notices.Keys.ToArray()){Notices[key].RemoveAll(x=>x.ExpiresOnUtc<=now);if(Notices[key].Count==0)Notices.Remove(key);}
    }
}
