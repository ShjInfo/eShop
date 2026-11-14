using Duende.IdentityServer.Extensions;
using Microsoft.AspNetCore.Authentication;

namespace eShop.Identity.API.Services;

public sealed class PersistentAccountSessions(ApplicationDbContext db, IServerSideTicketStore tickets,
    IServerSideSessionStore store, ISessionManagementService management,UserManager<ApplicationUser> users,IHttpContextAccessor http)
{
    public Task MigrateAsync(CancellationToken ct) => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(751028902)",ct);
        var rows=await db.AccountSessions.Where(s=>s.ServerSessionKey==null&&s.RevokedOnUtc==null&&s.ExpiresOnUtc>DateTime.UtcNow).ToListAsync(ct);
        foreach(var session in rows)
        {
            var user=await users.FindByIdAsync(session.UserId);
            if(user is null||user.SecurityStamp!=session.SecurityStamp||user.LockoutEnd>DateTimeOffset.UtcNow||user.GuestExpiresAt<DateTime.UtcNow)continue;
            await AttachAsync(session,ct);
            db.AccountSecurityEvents.Add(new(){UserId=session.UserId,SessionId=session.Id,Kind="server_session_migrated",Allowed=true});
        }
        await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);
    });

    public async Task<bool> IsProtocolSessionActiveAsync(string subject,string sessionId,CancellationToken ct)
        => (await store.GetSessionsAsync(new SessionFilter{SubjectId=subject,SessionId=sessionId},ct))
            .Any(s=>!s.Expires.HasValue||s.Expires>DateTime.UtcNow);

    public async Task AttachAsync(AccountSession session, CancellationToken ct)
    {
        if (session.ServerSessionKey is not null) return;
        var identity = new ClaimsIdentity(new[] { new Claim("sub", session.UserId), new Claim("sid", session.Id.ToString("D")) }, "database");
        var properties = new AuthenticationProperties { IssuedUtc = session.CreatedOnUtc, ExpiresUtc = session.ExpiresOnUtc };
        properties.SetSessionId(session.Id.ToString("D"));
        properties.SetClientList(new[] { "maui" });
        session.ServerSessionKey = await tickets.StoreAsync(new AuthenticationTicket(new ClaimsPrincipal(identity), properties, IdentityConstants.ApplicationScheme));
    }

    public async Task<bool> IsActiveAsync(AccountSession session, CancellationToken ct)
    {
        if (session.ServerSessionKey is null) return false;
        var stored = await store.GetSessionAsync(session.ServerSessionKey, ct);
        return stored is not null && stored.SubjectId == session.UserId && stored.SessionId == session.Id.ToString("D")
            && (!stored.Expires.HasValue || stored.Expires > DateTime.UtcNow);
    }

    public Task RevokeAsync(string subject, Guid? sessionId, string reason, CancellationToken ct)
        => RevokeProtocolAsync(subject,sessionId?.ToString("D"),reason,ct);

    public async Task RevokeProtocolAsync(string subject,string protocolSessionId,string reason,CancellationToken ct)
    {
        var all=string.IsNullOrEmpty(protocolSessionId);
        var native=Guid.TryParse(protocolSessionId,out var nativeId);
        if(all)
        {
            var user=await users.FindByIdAsync(subject);
            if(user is not null && !(await users.UpdateSecurityStampAsync(user)).Succeeded)throw new InvalidOperationException("无法撤销历史令牌。");
        }
        // Mark compatibility sessions first: any partial failure remains closed to access/refresh.
        await db.AccountSessions.Where(x => x.UserId == subject && (all || native && x.Id == nativeId))
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.RevokedOnUtc, DateTime.UtcNow), ct);
        await management.RemoveSessionsAsync(new RemoveSessionsContext { SubjectId = subject, SessionId = all?null:protocolSessionId,
            RemoveServerSideSession = true, RevokeTokens = true, RevokeConsents = false, SendBackchannelLogoutNotification = true }, ct);
        db.AccountSecurityEvents.Add(new() { UserId = subject, ActorUserId=http.HttpContext?.User.FindFirst("sub")?.Value,
            SessionId = native?nativeId:null, Kind = "server_session_revoked", Allowed = true, Details = $"{reason}; session={protocolSessionId}" });
        await db.SaveChangesAsync(ct);
    }
}
