namespace eShop.WebApp.Services.Workspace;

public static class WebWorkspaceHosting
{
    public static void UseWebWorkspaceSession(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var callback = context.Request.Path.Equals("/user/login/complete", StringComparison.OrdinalIgnoreCase);
            bool Obsolete(string name) => IsObsoleteWebCookie(name) || !callback &&
                (name.StartsWith("eshop.web.oidc.correlation.", StringComparison.Ordinal) || name.StartsWith("eshop.web.oidc.nonce.", StringComparison.Ordinal));
            var obsolete = context.Request.Cookies.Keys.Where(Obsolete).ToArray();
            if (obsolete.Length > 0)
            {
                foreach (var name in obsolete)
                    foreach (var path in new[] { "/", "/signin-oidc", "/user/login" })
                        context.Response.Cookies.Delete(name, new CookieOptions { Path = path, Secure = context.Request.IsHttps, HttpOnly = true, SameSite = SameSiteMode.Lax });
                // Do not pass obsolete credentials to authentication or downstream requests.
                context.Request.Headers.Cookie = string.Join("; ", context.Request.Headers.Cookie.ToString().Split(';')
                    .Where(part => !Obsolete(part.Split('=', 2)[0].Trim())).Select(part => part.Trim()));
                app.Logger.LogInformation("Expired {Count} obsolete WebApp authentication cookies", obsolete.Length);
            }
            var size = context.Request.Headers.Sum(header => System.Text.Encoding.UTF8.GetByteCount(header.Key) + System.Text.Encoding.UTF8.GetByteCount(header.Value.ToString()) + 4);
            if (size > 32 * 1024 || context.Request.Headers.Count > 100)
            {
                app.Logger.LogWarning("Request header budget exceeded: {Bytes} bytes; session {SessionBytes}; identity {IdentityBytes}; other cookies {OtherBytes}", size,
                    context.Request.Cookies.Where(c=>c.Key.StartsWith("eshop.web.session",StringComparison.Ordinal)).Sum(c=>c.Key.Length+c.Value.Length),
                    context.Request.Cookies.Where(c=>c.Key.StartsWith(".AspNetCore.Identity",StringComparison.Ordinal)).Sum(c=>c.Key.Length+c.Value.Length),
                    context.Request.Cookies.Where(c=>!c.Key.StartsWith("eshop.web.session",StringComparison.Ordinal)&&!c.Key.StartsWith(".AspNetCore.Identity",StringComparison.Ordinal)).Sum(c=>c.Key.Length+c.Value.Length));
                context.Response.StatusCode = StatusCodes.Status431RequestHeaderFieldsTooLarge;
                return;
            }
            await next(context);
        });
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (context.Items.ContainsKey(WebSessionEvents.UnavailableKey))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "10";
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync("身份服务暂不可用，请稍后刷新。已保留登录信息。", context.RequestAborted);
                return;
            }
            await next(context);
        });
        app.UseAuthorization();
        app.UseAntiforgery();
    }

    internal static bool IsObsoleteWebCookie(string name) =>
        name.StartsWith(".AspNetCore.OpenIdConnect.Nonce.", StringComparison.Ordinal) ||
        name.StartsWith(".AspNetCore.Correlation.", StringComparison.Ordinal) ||
        name == ".AspNetCore.Cookies" ||
        name.StartsWith(".AspNetCore.CookiesC", StringComparison.Ordinal) &&
            name.Length > ".AspNetCore.CookiesC".Length && name[".AspNetCore.CookiesC".Length..].All(char.IsAsciiDigit);
}
