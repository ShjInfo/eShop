using System.Security.Claims;

namespace eShop.ServiceDefaults;

public static class AccountPermissions
{
    public const string SessionClaim="eshop_session_id";
    public static bool IsRegistered(IEnumerable<string> roles) => roles.Contains("Registered") && !roles.Contains("Guests");
    public static bool IsPlatformAdministrator(IEnumerable<string> roles) => IsRegistered(roles) && roles.Contains(SystemAdministrator.Role);
    public static bool CanManageShop(ClaimsPrincipal user)=>user.IsInRole("Registered")&&!user.IsInRole("Guests")
        &&user.IsInRole("ShopAdministrator")&&user.HasClaim("scope","shops");
    public static IEnumerable<string> FilterScopes(IEnumerable<string> scopes,IReadOnlyCollection<string> roles) => scopes
        .SelectMany(scope=>scope.Split(' ',StringSplitOptions.RemoveEmptyEntries)).Distinct()
        .Where(scope=>scope!="platform-admin"||IsPlatformAdministrator(roles))
        .Where(scope=>scope!="shops"||IsRegistered(roles));
    public static IReadOnlyList<string> Scopes(IReadOnlyCollection<string> roles)
    {
        var scopes = new List<string> { "openid", "profile", "roles", "basket", "orders" };
        if (IsRegistered(roles)) scopes.Add("shops");
        if (IsPlatformAdministrator(roles)) scopes.Add("platform-admin");
        return scopes;
    }
}
