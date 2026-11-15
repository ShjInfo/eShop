using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Yarp.ReverseProxy.Configuration;

namespace eShop.PlatformGateway;

public static class GatewayExtensions
{
    public static IServiceCollection AddPlatformGateway(this IServiceCollection services, IConfiguration configuration)
    {
        var publicUrl = configuration["Gateway:PublicUrl"]?.TrimEnd('/');
        if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var origin) || origin.Scheme != "https"
            || origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0 || origin.UserInfo.Length != 0)
            throw new InvalidOperationException("Gateway:PublicUrl 必须是无路径的 HTTPS 对外地址。");
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            // The tunnel connects locally. Never trust forwarded headers from arbitrary network peers.
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
        });
        var routes = new[]
        {
            new RouteConfig { RouteId = "identity", ClusterId = "identity", Match = new() { Path = "/identity/{**rest}" } },
            new RouteConfig { RouteId = "group-buying-pages", ClusterId = "platform", Match = new() { Path = "/group-buying/{**rest}" } },
            new RouteConfig { RouteId = "quota-admin-pages", ClusterId = "platform", Match = new() { Path = "/admin/quotas/{**rest}" } },
            new RouteConfig { RouteId = "platform", ClusterId = "platform", Match = new() { Path = "/api/{**rest}" } },
            new RouteConfig { RouteId = "platform-alias", ClusterId = "platform", Match = new() { Path = "/platform-admin-api/{**rest}" },
                Transforms = [new Dictionary<string, string> { ["PathRemovePrefix"] = "/platform-admin-api" }] }
        };
        ClusterConfig Cluster(string id, string key) => new()
        {
            ClusterId = id,
            HttpRequest = new() { ActivityTimeout = TimeSpan.FromMinutes(5) },
            Destinations = new Dictionary<string, DestinationConfig>
            {
                ["local"] = new() { Address = configuration[key] ?? throw new InvalidOperationException($"Missing {key}") }
            }
        };
        services.AddReverseProxy().LoadFromMemory(routes, [Cluster("identity", "Gateway:IdentityUpstream"), Cluster("platform", "Gateway:PlatformUpstream")]);
        return services;
    }

    public static WebApplication UsePlatformGateway(this WebApplication app)
    {
        app.UseForwardedHeaders();
        var origin = new Uri(app.Configuration["Gateway:PublicUrl"]!);
        app.Use(async (context, next) =>
        {
            // Public HTTP must not carry credentials. Loopback access by its local host remains useful for diagnostics.
            if (!context.Request.IsHttps && string.Equals(context.Request.Host.Host, origin.Host, StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status308PermanentRedirect;
                context.Response.Headers.Location = $"{origin.GetLeftPart(UriPartial.Authority)}{context.Request.PathBase}{context.Request.Path}{context.Request.QueryString}";
                return;
            }
            await next(context);
        });
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapGet("/gateway/health", () => Results.Ok(new { service = "platform-gateway", identityPath = "/identity", platformPath = "/api" }));
        app.MapReverseProxy();
        return app;
    }
}
