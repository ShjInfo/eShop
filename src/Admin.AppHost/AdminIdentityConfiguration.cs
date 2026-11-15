using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Microsoft.Extensions.Configuration;

namespace eShop.Admin.AppHost;

public sealed class AdminIdentityConfiguration
{
    private readonly string _url;
    private readonly bool _legacyContext;
    private readonly IResourceBuilder<ParameterResource>? _secret;

    private AdminIdentityConfiguration(string url, bool legacyContext, IResourceBuilder<ParameterResource>? secret)
        => (_url, _legacyContext, _secret) = (url, legacyContext, secret);

    public static AdminIdentityConfiguration Create(IDistributedApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        var legacyContext = configuration.GetValue<bool>("Identity:UseLegacyAccountContext");
        var configuredSecret = configuration["Parameters:identity-introspection-secret"]
            ?? configuration["Identity:IntrospectionSecret"];
        if (!legacyContext && string.IsNullOrWhiteSpace(configuredSecret))
            throw new InvalidOperationException(
                "独立后台必须配置 Identity:IntrospectionSecret（或 Parameters:identity-introspection-secret），与身份服务的令牌检查凭据一致。外部分店可显式设置 Identity:UseLegacyAccountContext=true。");

        var secret = legacyContext ? null : builder.AddParameter("identity-introspection-secret", () => configuredSecret!, secret: true);
        return new(configuration["AdminHosting:IdentityUrl"] ?? "https://localhost:5243", legacyContext, secret);
    }

    public IResourceBuilder<DotnetProjectResource> Apply(IResourceBuilder<DotnetProjectResource> resource, string audience)
    {
        resource.WithEnvironment("Identity__Url", _url)
            .WithEnvironment("Identity__Audience", audience)
            .WithEnvironment("Identity__UseLegacyAccountContext", _legacyContext ? "true" : "false");
        if (_secret is not null) resource.WithEnvironment("Identity__IntrospectionSecret", _secret);
        return resource;
    }
}
