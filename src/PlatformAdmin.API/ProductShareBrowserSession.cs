using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.PlatformAdmin.API;

internal static class ProductShareBrowserSession
{
    private const string Cookie = "eshop-product-cart-session";
    private const string Purpose = "eshop.product-cart.browser.v1";
    internal static bool IsSameOriginCommand(HttpRequest request) => request.Headers["X-Product-Cart"] == "1" &&
        (!request.Headers.ContainsKey("Sec-Fetch-Site") || request.Headers["Sec-Fetch-Site"] == "same-origin") &&
        request.HasJsonContentType();

    internal static Task ReadBrowserSession(MessageReceivedContext context)
    {
        var request = context.Request;
        if (HttpMethods.IsPost(request.Method) && request.Path.StartsWithSegments("/share") &&
            IsSameOriginCommand(request) && !request.Headers.ContainsKey("Authorization") && request.Cookies.TryGetValue(Cookie, out var cookie))
        {
            try
            {
                var protection = context.HttpContext.RequestServices.GetRequiredService<IDataProtectionProvider>();
                context.Token = protection.CreateProtector(Purpose).Unprotect(cookie);
                request.Headers.Authorization = "Bearer " + context.Token;
            }
            catch (System.Security.Cryptography.CryptographicException) { }
        }
        return Task.CompletedTask;
    }

    internal static IResult Start(HttpContext context, IDataProtectionProvider protection, IWebHostEnvironment environment)
    {
        if (!IsSameOriginCommand(context.Request)) return Results.BadRequest();
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Results.Unauthorized();
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Cookies.Append(Cookie, protection.CreateProtector(Purpose).Protect(header[7..].Trim()), new CookieOptions
        {
            HttpOnly = true, Secure = context.Request.IsHttps || !environment.IsDevelopment(), SameSite = SameSiteMode.Strict,
            Path = "/", MaxAge = TimeSpan.FromMinutes(20), IsEssential = true
        });
        return Results.NoContent();
    }

    internal static void Clear(HttpContext context) => context.Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/" });
}
