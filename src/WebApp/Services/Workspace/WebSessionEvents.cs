using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace eShop.WebApp.Services.Workspace;

// Revalidate the cookie against the same live account authority used by MAUI/API requests.
// Request-scoped results only; roles and revocation are never cached across accounts/requests.
public sealed class WebSessionEvents(WebWorkspaceClient client, WebShopSelection selection,
    ILogger<WebSessionEvents> logger) : CookieAuthenticationEvents
{
    public static readonly object AccountKey = new();
    public static readonly object UnavailableKey = new();

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var token = context.Properties.GetTokenValue("access_token");
        var expires = context.Properties.GetTokenValue("expires_at");
        if (string.IsNullOrWhiteSpace(token) || (DateTimeOffset.TryParse(expires, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var expiry) && expiry <= DateTimeOffset.UtcNow))
        {
            await RejectAsync(context);
            return;
        }
        try
        {
            var account = await client.AccountAsync(token, context.HttpContext.RequestAborted);
            if (!account.Active || account.Subject != WebLocalUrl.Subject(context.Principal!) || account.PersonGuid == Guid.Empty)
            {
                await RejectAsync(context);
                return;
            }
            var claims = context.Principal!.Claims.Where(c => c.Type is not ("role" or "scope" or "global_person_id")
                && c.Type != ClaimTypes.Role).ToList();
            claims.AddRange(account.Roles.Select(role => new Claim("role", role)));
            claims.AddRange(account.Scopes.Select(scope => new Claim("scope", scope)));
            claims.Add(new Claim("global_person_id", account.PersonGuid.ToString("D")));
            context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity(claims, context.Scheme.Name, "name", "role")));
            context.HttpContext.Items[AccountKey] = account;
        }
        catch (WebWorkspaceException error) when (error.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            await RejectAsync(context);
        }
        catch (Exception error) when (error is WebWorkspaceException or HttpRequestException or JsonException
            || error is OperationCanceledException && !context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning("网页登录状态核验暂不可用：{ErrorType}", error.GetType().Name);
            // Preserve the login cookie during an outage, but block this request instead of using stale roles.
            context.RejectPrincipal();
            context.HttpContext.Items[UnavailableKey] = true;
        }
    }

    private async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        selection.ClearAll(context.HttpContext);
        await context.HttpContext.SignOutAsync(context.Scheme.Name);
    }
}
