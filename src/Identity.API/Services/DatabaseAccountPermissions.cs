namespace eShop.Identity.API.Services;

public interface IAccountPermissionStore
{
    Task<IReadOnlyList<string>> GetScopesAsync(IReadOnlyCollection<string> roles,CancellationToken ct=default);
}

public sealed class DatabaseAccountPermissions(ApplicationDbContext db):IAccountPermissionStore
{
    public static readonly string[] KnownScopes=["orders","basket","shops","platform-admin","webhooks"];
    public async Task<IReadOnlyList<string>> GetScopesAsync(IReadOnlyCollection<string> roles,CancellationToken ct=default)
    {
        var values=await (from grant in db.AccountRolePermissions.AsNoTracking() join role in db.Roles on grant.RoleId equals role.Id
            where roles.Contains(role.Name) select grant.Scope).Distinct().ToArrayAsync(ct);
        return new[]{"openid","profile","roles"}.Concat(AccountPermissions.FilterScopes(values,roles)).Distinct().ToArray();
    }
    public async Task InitializeNewRoleAsync(IdentityRole role)
    {
        var scopes=role.Name switch
        {
            "Registered"=>new[]{"orders","basket","shops","webhooks"},
            "Guests"=>new[]{"orders","basket"},
            "PlatformAdministrators"=>new[]{"platform-admin"},
            _=>Array.Empty<string>()
        };
        foreach(var scope in scopes)db.AccountRolePermissions.Add(new(){RoleId=role.Id,Scope=scope});
        if(scopes.Length>0)await db.SaveChangesAsync();
    }
}
