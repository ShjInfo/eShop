namespace eShop.Identity.API.Configuration;

public static class PublicIdentityEndpoint
{
    public static string GetIssuer(IConfiguration configuration) =>
        string.IsNullOrWhiteSpace(configuration["Identity:PublicUrl"])
            ? configuration["Identity:Url"] ?? "https://localhost:5243"
            : Validate(configuration["Identity:PublicUrl"]!).AbsoluteUri.TrimEnd('/');

    private static Uri Validate(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || uri.AbsolutePath != "/identity" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
            throw new InvalidOperationException("Identity:PublicUrl 必须是以 /identity 结尾的 HTTPS 对外地址。");
        return uri;
    }

    public static IApplicationBuilder UsePublicIdentityEndpoint(this IApplicationBuilder app, IConfiguration configuration)
    {
        // Keep direct local clients working; only the gateway path uses the public origin.
        app.UsePathBase("/identity");
        var publicUrl = configuration["Identity:PublicUrl"];
        if (!string.IsNullOrWhiteSpace(publicUrl))
        {
            var uri = Validate(publicUrl);
            app.Use(async (context, next) =>
            {
                if (context.Request.PathBase == "/identity")
                {
                    context.Request.Scheme = uri.Scheme;
                    context.Request.Host = uri.IsDefaultPort ? new HostString(uri.Host) : new HostString(uri.Host, uri.Port);
                }
                await next(context);
            });
        }
        return app;
    }
}
