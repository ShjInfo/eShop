namespace eShop.Identity.API.Services;

public sealed class AccountSessionAuthority(ApplicationDbContext db, UserManager<ApplicationUser> users,
    AccountIdentityDirectory directory,IAccountPermissionStore permissions,PersistentAccountSessions serverSessions)
{
    public async Task<AccountAuthorityState> GetAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        var subject = principal.FindFirst("sub")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(subject)) return null;
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==subject,ct);
        if (user is null || user.PasswordResetRequired || user.LockoutEnd>DateTimeOffset.UtcNow || user.GuestExpiresAt<DateTime.UtcNow
            || principal.FindFirst("security_stamp")?.Value != user.SecurityStamp) return null;
        var roles = (await users.GetRolesAsync(user)).ToArray();
        if (!roles.Contains("Guests") && !AccountPermissions.IsRegistered(roles)) return null;
        Guid? sessionId = null;
        if (principal.FindFirst(AccountPermissions.SessionClaim) is { } sid)
        {
            if (!Guid.TryParse(sid.Value,out var id)) return null;
            var session = await db.AccountSessions.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==id,ct);
            if (session is null || session.UserId!=subject || session.RevokedOnUtc.HasValue || session.ExpiresOnUtc<=DateTime.UtcNow
                || session.SecurityStamp!=user.SecurityStamp || !await serverSessions.IsActiveAsync(session,ct)) return null;
            sessionId=id;
        }
        else if(principal.FindFirst("sid") is {} protocolSession
            && !await serverSessions.IsProtocolSessionActiveAsync(subject,protocolSession.Value,ct))return null;
        var person = await directory.EnsureAsync(user,ct:ct);
        return new(user,person,roles,sessionId,(await permissions.GetScopesAsync(roles,ct)).ToArray());
    }

    public async Task<ClaimsPrincipal> ProjectAsync(ClaimsPrincipal original,CancellationToken ct)
    {
        var state=await GetAsync(original,ct);
        if(state is null)return null;
        var claims=original.Claims.Where(x=>x.Type is not ("role" or "global_person_id" or "scope") && x.Type!=ClaimTypes.Role).ToList();
        claims.AddRange(AccountPermissions.FilterScopes(original.FindAll("scope").Select(x=>x.Value),state.Roles)
            .Where(scope=>state.AllowedScopes.Contains(scope)).Select(scope=>new Claim("scope",scope)));
        claims.AddRange(state.Roles.Select(role=>new Claim(ClaimTypes.Role,role)));
        claims.Add(new("global_person_id",state.PersonGuid.ToString("D")));
        return new(new ClaimsIdentity(claims,"Bearer",ClaimTypes.Name,ClaimTypes.Role));
    }
}

public sealed record AccountAuthorityState(ApplicationUser User,Guid PersonGuid,string[] Roles,Guid? SessionId,string[] AllowedScopes);
