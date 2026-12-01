using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace eShop.WebApp.Services;

public class LogOutService(WebShopSelection selection)
{
    public async Task LogOutAsync(HttpContext httpContext)
    {
        selection.ClearAll(httpContext);
        await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await httpContext.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = "/profile" });
    }
}
