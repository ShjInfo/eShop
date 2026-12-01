using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.WebApp.Services.Workspace;

public sealed class WebShopSelection(IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector("eShop.WebApp.ShopSelection.v1");
    private static string Name(ShopContextKind kind) => $"eshop.shop.{kind.ToString().ToLowerInvariant()}";
    private static CookieOptions Options(HttpContext context) => new()
    {
        HttpOnly = true, Secure = context.Request.IsHttps, SameSite = SameSiteMode.Lax,
        IsEssential = true, Path = "/"
        // Session cookies: no account/shop selection is saved in localStorage or the URL.
    };

    public int? Read(HttpContext context, ShopContextKind kind, string subject)
    {
        if (string.IsNullOrEmpty(subject) || !context.Request.Cookies.TryGetValue(Name(kind), out var value)) return null;
        try
        {
            var parts = protector.Unprotect(value).Split('\n');
            return parts.Length == 3 && parts[0] == subject && parts[1] == kind.ToString()
                && int.TryParse(parts[2], out var id) && id > 0 ? id : null;
        }
        catch (CryptographicException) { return null; }
    }

    public void Write(HttpContext context, ShopContextKind kind, string subject, int id) =>
        context.Response.Cookies.Append(Name(kind), protector.Protect($"{subject}\n{kind}\n{id}"), Options(context));

    public void Clear(HttpContext context, ShopContextKind kind) => context.Response.Cookies.Delete(Name(kind), Options(context));
    public void ClearAll(HttpContext context)
    {
        Clear(context, ShopContextKind.Browse);
        Clear(context, ShopContextKind.Operations);
    }
}
