#nullable enable
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account/messaging-access")]
[Authorize(AuthenticationSchemes = "Bearer")]
public sealed class AccountMessagingController(UserManager<ApplicationUser> users) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Check()
    {
        Response.Headers.CacheControl = "no-store";
        var subject = User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var user = string.IsNullOrWhiteSpace(subject) ? null : await users.FindByIdAsync(subject);
        if (user is null) return Unauthorized();
        if (user.LockoutEnd > DateTimeOffset.UtcNow || !await users.IsInRoleAsync(user, "Registered")
            || await users.IsInRoleAsync(user, "Guests"))
            return StatusCode(StatusCodes.Status403Forbidden);
        var stamp = User.FindFirst("security_stamp")?.Value;
        if (stamp is not null && stamp != await users.GetSecurityStampAsync(user)) return Unauthorized();
        return NoContent();
    }

    [HttpPost("recipient")]
    public async Task<IActionResult> ResolveRecipient([FromBody] MessagingRecipientRequest request)
    {
        var access = await Check();
        if (access is not NoContentResult) return access;
        var name = request.UserName?.Trim();
        var subject=request.Subject?.Trim();
        if(string.IsNullOrWhiteSpace(subject)&&string.IsNullOrWhiteSpace(name)||
            !string.IsNullOrWhiteSpace(subject)&&!string.IsNullOrWhiteSpace(name)||name?.Length>256||subject?.Length>256)return BadRequest();
        var recipient = !string.IsNullOrWhiteSpace(subject) ? await users.FindByIdAsync(subject) : await users.FindByNameAsync(name!);
        if (recipient is null || recipient.LockoutEnd > DateTimeOffset.UtcNow
            || !await users.IsInRoleAsync(recipient, "Registered") || await users.IsInRoleAsync(recipient, "Guests"))
            return NotFound();
        return Ok(new { Subject = recipient.Id, UserName = recipient.UserName });
    }

    [HttpGet("procurement-finance")]
    public async Task<IActionResult> ProcurementFinanceRecipients()
    {
        var access = await Check();
        if (access is not NoContentResult) return access;
        var subject = User.FindFirst("sub")?.Value ??
            User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var actor = await users.FindByIdAsync(subject!);
        const string role = "PlatformProcurementFinance";
        if (actor is null || !await users.IsInRoleAsync(actor, role)) return Forbid("Bearer");

        var recipients = new List<string>();
        foreach (var user in await users.GetUsersInRoleAsync(role))
            if (user.LockoutEnd <= DateTimeOffset.UtcNow || user.LockoutEnd is null)
                if (await users.IsInRoleAsync(user, "Registered") && !await users.IsInRoleAsync(user, "Guests"))
                    recipients.Add(user.Id);
        return Ok(recipients);
    }

    [HttpGet("contacts")]
    public async Task<IActionResult> Contacts()
    {
        var access=await Check();
        if(access is not NoContentResult)return access;
        var actorId=User.FindFirst("sub")?.Value??User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var actor=await users.FindByIdAsync(actorId!);
        if(actor is null)return Unauthorized();
        var canSeePlatform=await users.IsInRoleAsync(actor!,"PlatformAdministrators");
        async Task<string[]> ActiveNames(string role)
        {
            var result=new List<string>();
            foreach(var user in await users.GetUsersInRoleAsync(role))
                if(!string.IsNullOrWhiteSpace(user.UserName)&&!(user.LockoutEnd>DateTimeOffset.UtcNow)
                    &&await users.IsInRoleAsync(user,"Registered")&&!await users.IsInRoleAsync(user,"Guests"))result.Add(user.UserName);
            return result.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        return Ok(new MessagingContacts(canSeePlatform,canSeePlatform?await ActiveNames("PlatformAdministrators"):[],await ActiveNames("AfterSale")));
    }
}

public sealed record MessagingRecipientRequest(string? UserName,string? Subject=null);
public sealed record MessagingContacts(bool CanSeePlatformUsers,string[] PlatformUsers,string[] SupportUsers);
