using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account")]
public sealed class AccountSessionController(eShop.Identity.API.Data.ApplicationDbContext db,
    eShop.Identity.API.Services.AccessTokenValidator validator, eShop.Identity.API.Services.SessionTokenIssuer issuer,
    AccountSessionService sessions,GuestAccountService guests) : ControllerBase
{
    [HttpPost("session")]
    [AllowAnonymous]
    public async Task<IActionResult> Synchronize([FromBody] SessionSyncRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl="no-store";
        var machine = request?.MachineId?.Trim();
        // Device history is not an identity proof. Registration state comes from the verified account below.
        var registeredForMachine = false;
        var bearer = Request.Headers.Authorization.ToString();
        if (bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var accessToken = bearer[7..].Trim();
            try
            {
                var jwt = new JwtSecurityTokenHandler().ReadJwtToken(accessToken);
                var principal = await validator.ValidateAsync(accessToken, cancellationToken);
                var subject = principal?.FindFirst("sub")?.Value ?? principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                if (principal is not null && !string.IsNullOrWhiteSpace(subject) && jwt.ValidTo > DateTime.UtcNow)
                {
                    var existing = await db.Users.FindAsync(new object[] { subject }, cancellationToken);
                    if (existing is null || existing.LockoutEnd > DateTimeOffset.UtcNow
                        || existing.GuestExpiresAt < DateTime.UtcNow)
                        return Unauthorized(new { message = "会话已失效，请刷新登录。" });
                    var machineId = request?.MachineId?.Trim();
                    if (existing is not null)
                    {
                        if (!string.IsNullOrWhiteSpace(machineId)) existing.MachineId = machineId;
                        existing.FirstActivedTime ??= DateTime.UtcNow;
                        existing.LastActivityAt = DateTime.UtcNow;
                        await db.SaveChangesAsync(cancellationToken);
                    }
                    var roles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                        where ur.UserId == existing.Id select r.Name).ToArrayAsync(cancellationToken);
                    if(!roles.Contains("Guests") && !principal.HasClaim(claim=>claim.Type==AccountPermissions.SessionClaim))
                    {
                        var migrated=await sessions.CreateAsync(existing,machineId,cancellationToken);
                        return await SessionResult(migrated.AccessToken,migrated.ExpiresIn,existing,registeredForMachine,cancellationToken,migrated.ExpiresAt,migrated.RefreshToken);
                    }
                    var renewed = await issuer.IssueAsync(principal, existing.Id, roles);
                    return await SessionResult(renewed.AccessToken, renewed.ExpiresIn, existing, registeredForMachine, cancellationToken, renewed.ExpiresAt);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or UnauthorizedAccessException)
            {
                return Unauthorized(new { message = "会话已失效，请刷新登录。" });
            }
            // Never silently use a MachineId to renew an expired or invalid account token.
            return Unauthorized(new { message = "令牌已过期或无效，请使用刷新令牌续期。" });
        }

        try
        {
            var guest=await guests.GetAsync(machine,request?.RequestId);
            var issued=await sessions.CreateGuestAsync(guest,machine,cancellationToken);
            return await SessionResult(issued.AccessToken,issued.ExpiresIn,guest,registeredForMachine,cancellationToken,issued.ExpiresAt);
        }
        catch(UnauthorizedAccessException){return Unauthorized(new{message="游客会话已失效。"});}
    }

    private async Task<IActionResult> SessionResult(string token, int expires, eShop.Identity.API.Models.ApplicationUser user, bool registered,
        CancellationToken ct, DateTimeOffset? expiresAt = null,string refreshToken=null)
    {
        var roles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where ur.UserId == user.Id select r.Name).ToArrayAsync(ct);
        var guest = roles.Contains("Guests");
        expiresAt ??= new DateTimeOffset(DateTime.SpecifyKind(new JwtSecurityTokenHandler().ReadJwtToken(token).ValidTo, DateTimeKind.Utc));
        return Ok(new { access_token = token, refresh_token=refreshToken, expires_in = expires, expires_at = expiresAt, subject = user.Id, is_guest = guest, is_authenticated = !guest, registered_for_machine = registered || !guest,
            customer = new { sub = user.Id, preferred_username = guest ? "" : user.UserName, name = user.Name, last_name = user.LastName, roles, isGuest = guest, email = user.Email, phone_number = user.PhoneNumber, email_verified = user.EmailConfirmed, phone_number_verified = user.PhoneNumberConfirmed } });
    }
}

public sealed record SessionSyncRequest(string MachineId, string RequestId = null);
