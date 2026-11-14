using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Authorization;

namespace eShop.ServiceDefaults;

public static class SystemAdministrator
{
    public const string UserName = "admin";
    public const string Role = "PlatformAdministrators";
    // Reserved identity for the built-in platform account, distinct from customer/shop-owner seed identities.
    public static readonly Guid DefaultPersonGuid = new("d5a32d50-8f74-4ce5-a9e4-82d9340d54aa");

    public static void ConfigurePolicy(AuthorizationPolicyBuilder policy) =>
        policy.RequireAuthenticatedUser().RequireClaim("scope", "platform-admin").RequireRole(Role)
            .RequireAssertion(context=>context.User.IsInRole("Registered")&&!context.User.IsInRole("Guests"));

    public static Guid GetPersonGuid(IConfiguration configuration)
    {
        var configured = configuration["SystemAdministrator:PersonGuid"];
        if (string.IsNullOrWhiteSpace(configured)) return DefaultPersonGuid;
        return Guid.TryParse(configured, out var id) && id != Guid.Empty ? id
            : throw new InvalidOperationException("SystemAdministrator:PersonGuid 必须是有效的非空人员标识，身份服务与平台服务必须一致。");
    }
}
