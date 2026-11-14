using System.Security.Cryptography;
using System.Text;

namespace eShop.Identity.API.Services;

public sealed class AccountSessionService(ApplicationDbContext db, UserManager<ApplicationUser> users,
    AccountIdentityDirectory directory, SessionTokenIssuer issuer,PersistentAccountSessions serverSessions)
{
    public const string RefreshPrefix="eshop.rt.";
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static string NewSecret()=>RefreshPrefix+Convert.ToHexString(RandomNumberGenerator.GetBytes(48)).ToLowerInvariant();
    public static string Machine(string value)
    {
        var machine=string.IsNullOrWhiteSpace(value)?"unidentified":value.Trim();
        return machine.Length<=200?machine:throw new ArgumentException("设备标识过长。");
    }

    public async Task<AccountTokenResponse> CreateAsync(ApplicationUser user,string machine,CancellationToken ct)
    {
        await directory.EnsureAsync(user,ct:ct);
        var session=new AccountSession{Id=Guid.NewGuid(),UserId=user.Id,MachineId=Machine(machine),SecurityStamp=user.SecurityStamp,
            CreatedOnUtc=DateTime.UtcNow,ExpiresOnUtc=DateTime.UtcNow.AddDays(30)};
        var secret=NewSecret();
        await serverSessions.AttachAsync(session,ct);
        db.AccountSessions.Add(session);
        db.AccountRefreshCredentials.Add(new(){Hash=Hash(secret),SessionId=session.Id});
        var response=await IssueAsync(user,session,secret,ct);
        db.AccountSecurityEvents.Add(new(){UserId=user.Id,SessionId=session.Id,Kind="session_issued",Allowed=true,ObservedDevice=session.MachineId});
        await db.SaveChangesAsync(ct);
        return response;
    }

    public async Task<AccountTokenResponse> CreateGuestAsync(ApplicationUser user,string machine,CancellationToken ct)
    {
        if(!await users.IsInRoleAsync(user,"Guests"))throw new UnauthorizedAccessException();
        await directory.EnsureAsync(user,ct:ct);
        var session=new AccountSession{Id=Guid.NewGuid(),UserId=user.Id,MachineId=Machine(machine),SecurityStamp=user.SecurityStamp,
            CreatedOnUtc=DateTime.UtcNow,ExpiresOnUtc=user.GuestExpiresAt??DateTime.UtcNow.AddDays(3)};
        db.AccountSessions.Add(session);
        var response=await IssueAsync(user,session,null,ct);
        await serverSessions.AttachAsync(session,ct);
        db.AccountSecurityEvents.Add(new(){UserId=user.Id,SessionId=session.Id,Kind="guest_session_issued",Allowed=true,ObservedDevice=session.MachineId});
        await db.SaveChangesAsync(ct);return response;
    }

    public async Task<AccountTokenResponse> IssueAsync(ApplicationUser user,AccountSession session,string refresh,CancellationToken ct)
    {
        if(user.PasswordResetRequired||user.LockoutEnd>DateTimeOffset.UtcNow||user.GuestExpiresAt<DateTime.UtcNow)throw new UnauthorizedAccessException();
        var roles=(await users.GetRolesAsync(user)).ToArray();
        if(!AccountPermissions.IsRegistered(roles)&&!roles.Contains("Guests"))throw new UnauthorizedAccessException();
        var principal=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("sub",user.Id),new Claim("client_id","maui"),
            new Claim("security_stamp",user.SecurityStamp),new Claim("machine_id",session.MachineId),new Claim(AccountPermissions.SessionClaim,session.Id.ToString("D")),
            new Claim("session_expires_at",new DateTimeOffset(session.ExpiresOnUtc).ToUnixTimeSeconds().ToString())},"verified"));
        var access=await issuer.IssueAsync(principal,user.Id,roles);
        return new(access.AccessToken,refresh,access.ExpiresIn,access.ExpiresAt,session.Id);
    }

    public Task<AccountTokenResponse> RefreshAsync(string secret,string machine,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(secret)||!secret.StartsWith(RefreshPrefix,StringComparison.Ordinal)||secret.Length>256)
            return Task.FromResult<AccountTokenResponse>(null);
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
        {
            db.ChangeTracker.Clear();
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var hash=Hash(secret);
            var credential=await db.AccountRefreshCredentials.SingleOrDefaultAsync(x=>x.Hash==hash,ct);
            if(credential is null)return null;
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({credential.SessionId.ToString("D")},0))",ct);
            await db.Entry(credential).ReloadAsync(ct);
            var session=await db.AccountSessions.SingleAsync(x=>x.Id==credential.SessionId,ct);
            var user=await users.FindByIdAsync(session.UserId);
            if(credential.ConsumedOnUtc.HasValue)
            {
                session.RevokedOnUtc??=DateTime.UtcNow;
                await serverSessions.RevokeAsync(session.UserId,session.Id,"refresh_replay",ct);
                db.AccountSecurityEvents.Add(new(){UserId=session.UserId,SessionId=session.Id,Kind="refresh_replay_revoked",Allowed=false});
                await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return null;
            }
            if(session.RevokedOnUtc.HasValue||session.ExpiresOnUtc<=DateTime.UtcNow
                ||user is null||user.PasswordResetRequired||user.SecurityStamp!=session.SecurityStamp||user.LockoutEnd>DateTimeOffset.UtcNow
                ||!AccountPermissions.IsRegistered(await users.GetRolesAsync(user))||!await serverSessions.IsActiveAsync(session,ct))
            {
                db.AccountSecurityEvents.Add(new(){UserId=session.UserId,SessionId=session.Id,Kind="refresh_denied",Allowed=false});
                await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return null;
            }
            var next=NewSecret();
            // Device names are observations only. The database session and credential determine identity.
            session.MachineId=Machine(machine);
            credential.ConsumedOnUtc=DateTime.UtcNow;
            db.AccountRefreshCredentials.Add(new(){Hash=Hash(next),SessionId=session.Id});
            db.AccountSecurityEvents.Add(new(){UserId=user.Id,SessionId=session.Id,Kind="refresh_rotated",Allowed=true,ObservedDevice=session.MachineId});
            var result=await IssueAsync(user,session,next,ct);
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return result;
        });
    }

    public async Task RevokeAsync(ClaimsPrincipal principal,CancellationToken ct)
    {
        if(Guid.TryParse(principal.FindFirst(AccountPermissions.SessionClaim)?.Value,out var id))
        {
            var subject=principal.FindFirst("sub")?.Value??principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            await serverSessions.RevokeAsync(subject,id,"logout",ct);
            db.AccountSecurityEvents.Add(new(){UserId=subject,SessionId=id,Kind="logout_revoked",Allowed=true});
        }
        else
        {
            var user=await users.FindByIdAsync(principal.FindFirst("sub")?.Value??principal.FindFirst(ClaimTypes.NameIdentifier)?.Value);
            if(user is not null)
            {
                await users.UpdateSecurityStampAsync(user);
                await serverSessions.RevokeAsync(user.Id,null,"legacy_logout",ct);
            }
            db.AccountSecurityEvents.Add(new(){UserId=user?.Id,Kind="legacy_logout_revoked",Allowed=true});
        }
        await db.SaveChangesAsync(ct);
    }
}

public sealed record AccountTokenResponse(
    [property:System.Text.Json.Serialization.JsonPropertyName("access_token")] string AccessToken,
    [property:System.Text.Json.Serialization.JsonPropertyName("refresh_token")] string RefreshToken,
    [property:System.Text.Json.Serialization.JsonPropertyName("expires_in")] int ExpiresIn,
    [property:System.Text.Json.Serialization.JsonPropertyName("expires_at")] DateTimeOffset ExpiresAt,
    [property:System.Text.Json.Serialization.JsonPropertyName("session_id")] Guid SessionId)
{
    [System.Text.Json.Serialization.JsonPropertyName("token_type")] public string TokenType=>"Bearer";
}
