using eShop.Identity.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account/platform-member")]
[Authorize(AuthenticationSchemes="Bearer")]
public sealed class PlatformMemberCodeController(AccountSessionAuthority authority):ControllerBase
{
    [HttpPost("code")]
    public Task<IActionResult> Code(CancellationToken ct)=>Read(true,ct);
    [HttpGet("inbox")]
    public Task<IActionResult> Inbox(CancellationToken ct)=>Read(false,ct);
    private async Task<IActionResult> Read(bool issue,CancellationToken ct)
    {
        Response.Headers.CacheControl="no-store";
        var state=await authority.GetAsync(User,ct);
        if(state is null||state.Roles.Contains("Guests")||!AccountPermissions.IsRegistered(state.Roles))return Forbid();
        return Ok(issue?PlatformMemberTickets.Issue(state.PersonGuid,User,DateTimeOffset.UtcNow):PlatformMemberTickets.Read(state.PersonGuid,DateTimeOffset.UtcNow));
    }
}
