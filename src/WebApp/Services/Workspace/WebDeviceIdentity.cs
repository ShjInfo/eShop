using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.WebApp.Services.Workspace;

// A random browser identifier for the existing Identity machine_id contract, not a hardware fingerprint.
public sealed class WebDeviceIdentity(IDataProtectionProvider protection)
{
    private const string CookieName = "eshop.web.device";
    private readonly IDataProtector protector = protection.CreateProtector("eShop.WebApp.BrowserDevice.v1");

    public string GetOrCreate(HttpContext http)
    {
        if (http.Request.Cookies.TryGetValue(CookieName, out var cookie))
        {
            try
            {
                if (Guid.TryParseExact(protector.Unprotect(cookie), "N", out var existing)) return "web-" + existing.ToString("N");
            }
            catch (CryptographicException) { }
        }
        var id = Guid.NewGuid().ToString("N");
        http.Response.Cookies.Append(CookieName, protector.Protect(id), new CookieOptions
        {
            HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax,
            IsEssential = true, Path = "/", MaxAge = TimeSpan.FromDays(365)
        });
        return "web-" + id;
    }
}
