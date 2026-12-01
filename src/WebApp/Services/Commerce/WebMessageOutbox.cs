using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.WebApp.Services.Commerce;

// Only recent thread IDs; the backend supplies and authorizes all displayed message content.
public sealed class WebMessageOutbox(IDataProtectionProvider protection, IHttpContextAccessor accessor, WebStoreContext context)
{
    private const string Cookie = "eshop.messages.sent";
    private readonly IDataProtector protector = protection.CreateProtector("eShop.WebApp.MessageOutbox.v1");
    private sealed record Index(string Owner, Guid[] Threads);
    public Guid[] Read()
    {
        var owner = context.Account().Subject;
        try
        {
            var value = accessor.HttpContext!.Request.Cookies[Cookie];
            if (value is null || value.Length > 6000) return [];
            var index = JsonSerializer.Deserialize<Index>(protector.Unprotect(value));
            return index?.Owner == owner ? index.Threads.Take(20).ToArray() : [];
        }
        catch (Exception error) when (error is CryptographicException or JsonException) { return []; }
    }
    public void Add(Guid thread)
    {
        var http = accessor.HttpContext!;
        var rows = new[] { thread }.Concat(Read()).Distinct().Take(20).ToArray();
        http.Response.Cookies.Append(Cookie, protector.Protect(JsonSerializer.Serialize(new Index(context.Account().Subject, rows))),
            new CookieOptions { HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/messages", IsEssential = true });
    }
}
